import { cutSegments } from "./marketing-record-playback.js";
import { recordError } from "./marketing-record-store.js";

const terminal = new Set(["completed", "failed", "cancelled", "expired"]);
const operations = ["transcribe", "render"];
const sum = entries => entries.reduce((total, entry) => total + entry.bytes, 0);

function requestFailure(status, detail) {
    const code = ({
        capacity: "ProcessingCapacity", too_large: "ProcessingTooLarge", unavailable: "ProcessingUnavailable",
        invalid_request: "ProcessingInvalid", invalid_chunk: "ProcessingInvalid", busy: "ProcessingBusy"
    })[detail?.code] ?? ({
        401: "ProcessingForbidden", 403: "ProcessingForbidden", 404: "ProcessingExpired",
        413: "ProcessingTooLarge", 429: "ProcessingBusy", 503: "ProcessingUnavailable"
    })[status] ?? "ProcessingRetry";
    return Object.assign(recordError(code), { httpStatus: status });
}

export function projectTranscript(segments, edit, source) {
    const settings = edit.tracks[source.id] ?? {};
    const ranges = cutSegments(edit);
    const length = ranges.reduce((total, cut) => total + cut.endMs - cut.startMs, 0);
    const delay = settings.delayMs ?? 0;
    const segmentsWithText = segments.filter(segment => segment.text?.trim() && segment.endMs > segment.startMs);
    const captions = [];
    if (settings.timeBase === "cut") {
        for (const segment of segmentsWithText) {
            const startMs = Math.max(0, segment.startMs - source.offsetMs + delay);
            const endMs = Math.min(length, segment.endMs - source.offsetMs + delay);
            if (endMs > startMs) captions.push({ startMs, endMs, text: segment.text.trim().slice(0, 200) });
        }
    } else {
        let outputMs = 0;
        for (const cut of ranges) {
            for (const segment of segmentsWithText) {
                const start = Math.max(cut.startMs, segment.startMs + delay);
                const end = Math.min(cut.endMs, segment.endMs + delay);
                if (end > start) captions.push({
                    startMs: outputMs + start - cut.startMs, endMs: outputMs + end - cut.startMs,
                    text: segment.text.trim().slice(0, 200)
                });
            }
            outputMs += cut.endMs - cut.startMs;
        }
    }
    let end = 0;
    return captions.sort((left, right) => left.startMs - right.startMs).flatMap(caption => {
        const startMs = Math.max(caption.startMs, end);
        if (caption.endMs <= startMs) return [];
        end = caption.endMs;
        return [{ ...caption, startMs }];
    });
}

function freezeEdit(edit) {
    return {
        format: edit.format, inMs: edit.inMs, outMs: edit.outMs, cuts: edit.cuts.length ? cutSegments(edit) : [],
        tracks: edit.tracks, cropX: edit.cropX, webcamPosition: edit.webcam, duck: edit.duck, captions: edit.captions
    };
}

export class RecordProcessing {
    constructor(company, scope, store, notify) {
        this.base = "/marketing/recording-processing/" + company;
        this.scope = scope;
        this.store = store;
        this.notify = notify;
        this.entries = new Map();
        this.active = new Map();
        this.issues = new Map();
    }

    async initialize() {
        try {
            const response = await fetch(this.base + "/configuration", { credentials: "same-origin", cache: "no-store" });
            if (!response.ok) throw requestFailure(response.status);
            this.csrf = response.headers.get("X-Recording-CSRF");
            if (!this.csrf) throw recordError("ProcessingUnavailable");
            this.config = await response.json();
            this.configurationError = null;
        } catch (error) {
            this.configurationError = error.recordCode ?? "ProcessingUnavailable";
        }
        if (this.config && this.selected) await this.refresh(this.selected, true);
        this.schedule();
        this.notify();
    }

    async select(id) {
        if (id === this.selected || this.disposed) return;
        this.abortSelection();
        this.selected = id;
        this.issues.clear();
        this.entries.clear();
        if (!id) { this.notify(); return; }
        try {
            const entries = await this.store.getProcessing(id);
            if (id !== this.selected || this.disposed) return;
            this.entries = new Map(entries.map(entry => [entry.request.operation, entry]));
            this.notify();
            if (this.config) await this.refresh(id, true);
        } catch (error) {
            if (id === this.selected) this.configurationError = error.recordCode ?? "StorageFailed";
        }
        if (id === this.selected) this.schedule();
    }

    abortSelection() {
        clearTimeout(this.timer);
        for (const active of this.active.values()) active.abort.abort();
        this.active.clear();
    }

    getView() {
        const jobView = operation => {
            const entry = this.entries.get(operation);
            const job = entry?.job;
            const total = entry ? sum(entry.request.uploads) : 0;
            const uploaded = job ? sum(job.uploaded) : 0;
            const busy = this.active.has(operation);
            const issue = this.issues.get(operation);
            if (!entry && !issue && !busy) return null;
            return {
                id: entry?.request.requestId ?? null, state: job?.state ?? (entry || busy ? "uploading" : ""),
                issue: issue ?? (job?.state === "failed" ? "ProcessingFailed" : null), busy, total, uploaded,
                sourceId: entry?.request.audioTrackId ?? null,
                transcript: job?.transcript?.text?.slice(0, 16_000) ?? null,
                captionCount: job?.transcript?.segments?.length ?? 0,
                videoUrl: job?.hasVideo ? this.base + "/jobs/" + job.id + "/video" : null,
                frozenRevision: entry?.revision ?? null
            };
        };
        return {
            transcriptionEnabled: this.config?.transcriptionEnabled ?? false, renderingEnabled: this.config?.renderingEnabled ?? false,
            configurationError: this.configurationError ?? null, transcribe: jobView("transcribe"), render: jobView("render")
        };
    }

    async request(path, { method = "GET", data, contentType, signal } = {}) {
        const headers = {};
        if (method !== "GET") headers.RequestVerificationToken = this.csrf;
        if (contentType) headers["Content-Type"] = contentType;
        const response = await fetch(this.base + path, { method, headers, body: data, signal, credentials: "same-origin", cache: "no-store" });
        if (!response.ok) throw requestFailure(response.status, await response.json().catch(() => null));
        return response.json();
    }

    async update(entry, job, expected = entry.request.requestId) {
        const { operation, requestId, manifest } = entry.request;
        if (job && (job.id !== requestId || job.recordingId !== manifest.id || job.operation !== operation))
            throw recordError("ProcessingInvalid");
        const updated = { ...entry, job };
        const progressOnly = expected === requestId && job?.state === "uploading" && entry.job?.state === "uploading";
        if (!progressOnly) await this.store.putProcessing(updated, expected);
        if (this.selected === manifest.id && !this.disposed) {
            this.entries.set(operation, updated);
            this.issues.delete(operation);
            if (!progressOnly || performance.now() - (this.lastProgressAt ?? 0) > 160) {
                this.lastProgressAt = performance.now();
                this.schedule();
                this.notify();
            }
        }
        return updated;
    }

    async fetchJob(entry, signal) {
        try { return await this.request("/jobs/" + entry.request.requestId, { signal }); }
        catch (error) {
            if (error.httpStatus !== 404) throw error;
            if (!entry.job?.expiresUtc) return null;
            return { ...entry.job, state: "expired", transcript: null, hasVideo: false };
        }
    }

    async refresh(id, includeTerminal = false) {
        for (const operation of operations) {
            if (id !== this.selected || this.disposed) return;
            const entry = this.entries.get(operation);
            if (!entry || this.active.has(operation) || (!includeTerminal && !["queued", "running"].includes(entry.job?.state))) continue;
            try {
                const job = await this.fetchJob(entry);
                if (id === this.selected && !this.disposed && !this.active.has(operation) && this.entries.get(operation) === entry)
                    await this.update(entry, job);
            } catch (error) {
                if (id === this.selected && !this.disposed) this.issues.set(operation, error.recordCode ?? "ProcessingRetry");
            }
        }
        this.notify();
    }

    schedule() {
        clearTimeout(this.timer);
        if (this.disposed || !this.selected || !this.config ||
            ![...this.entries.values()].some(entry => ["queued", "running"].includes(entry.job?.state))) return;
        this.timer = setTimeout(async () => {
            try { await this.refresh(this.selected); }
            finally { this.schedule(); }
        }, 2500);
    }

    execute(operation, work) {
        if (!this.selected || !this.config || this.active.has(operation)) return;
        const id = this.selected;
        const abort = new AbortController();
        const active = { abort, completed: null };
        this.active.set(operation, active);
        this.issues.delete(operation);
        this.notify();
        const perform = async () => {
            if (abort.signal.aborted) return;
            const current = (await this.store.getProcessing(id)).find(value => value.request.operation === operation);
            return work(current, abort.signal);
        };
        const lock = "vc-record-processing:" + this.scope + ":" + id + ":" + operation;
        active.completed = (navigator.locks
            ? navigator.locks.request(lock, { ifAvailable: true }, granted => {
                if (!granted) throw recordError("ProcessingBusy");
                return perform();
            }) : perform())
            .catch(error => {
                if (!abort.signal.aborted && id === this.selected)
                    this.issues.set(operation, error.recordCode ?? "ProcessingRetry");
            })
            .finally(() => {
                if (this.active.get(operation) === active) this.active.delete(operation);
                this.notify();
            });
        return active.completed;
    }

    start(operation, project, options) {
        if (project?.manifest.id !== this.selected || (operation === "render" ? !this.config?.renderingEnabled :
            operation !== "transcribe" || !this.config?.transcriptionEnabled)) return;
        return this.execute(operation, async (current, signal) => {
            if (current && !["cancelled", "expired"].includes(current.job?.state))
                throw recordError("ProcessingExisting");
            const manifest = structuredClone(project.manifest);
            const sources = await this.store.media(manifest.id);
            const wanted = operation === "render" ? manifest.tracks :
                manifest.tracks.filter(track => track.id === options.audioTrackId && ["microphone", "appAudio", "voiceover"].includes(track.kind));
            if (!wanted.length || wanted.some(track => !sources.has(track.id))) throw recordError("MissingMedia");
            const uploads = wanted.map(track => ({
                id: track.id, bytes: sources.get(track.id).reduce((total, part) => total + part.blob.size, 0)
            }));
            if (uploads.some(upload => upload.bytes <= 0 || upload.bytes > this.config.maxTrackBytes) || sum(uploads) > this.config.maxJobBytes)
                throw recordError("ProcessingTooLarge");
            signal.throwIfAborted();
            const request = {
                requestId: crypto.randomUUID(), operation, manifest, uploads,
                edit: operation === "render" ? freezeEdit(structuredClone(project.edit)) : null,
                audioTrackId: operation === "transcribe" ? options.audioTrackId : null,
                language: operation === "transcribe" ? options.language : null
            };
            const entry = await this.update({ request, revision: project.revision }, null, current?.request.requestId ?? null);
            await this.upload(entry, sources, signal);
        });
    }

    resume(operation) {
        return this.execute(operation, async (entry, signal) => {
            if (!entry || terminal.has(entry.job?.state)) return;
            await this.upload(entry, await this.store.media(entry.request.manifest.id), signal);
        });
    }

    async upload(entry, source, signal) {
        const { request } = entry;
        const url = "/jobs/" + request.requestId;
        let job = await this.fetchJob(entry, signal);
        if (!job) job = await this.request("/jobs", { method: "POST", data: JSON.stringify(request), contentType: "application/json", signal });
        entry = await this.update(entry, job);
        if (job.state !== "uploading") return;
        const chunkSize = Math.min(this.config.chunkBytes, 4 * 1024 * 1024);
        if (!Number.isSafeInteger(chunkSize) || chunkSize <= 0) throw recordError("ProcessingUnavailable");
        for (const upload of request.uploads) {
            signal.throwIfAborted();
            const blob = new Blob(source.get(upload.id)?.map(part => part.blob) ?? []);
            if (blob.size !== upload.bytes) throw recordError("MissingMedia");
            let offset = job.uploaded.find(track => track.id === upload.id)?.bytes ?? 0;
            while (offset < upload.bytes && job.state === "uploading") {
                const end = Math.min(blob.size, offset + chunkSize);
                const chunk = blob.slice(offset, end, "application/octet-stream");
                job = await this.request(url + "/tracks/" + encodeURIComponent(upload.id) + "?offset=" + offset,
                    { method: "PUT", data: chunk, contentType: chunk.type, signal });
                const written = job.uploaded.find(track => track.id === upload.id)?.bytes ?? 0;
                if (written < end || written > upload.bytes) throw recordError("ProcessingRetry");
                offset = written;
                entry = await this.update(entry, job);
            }
        }
        if (job.state === "uploading")
            await this.update(entry, await this.request(url + "/start", { method: "POST", signal }));
    }

    async cancel(operation) {
        const id = this.selected;
        const active = this.active.get(operation);
        if (active) {
            active.abort.abort();
            await active.completed;
        }
        if (id !== this.selected) return;
        return this.execute(operation, async (entry, signal) => {
            if (!entry) return;
            let job;
            try { job = await this.request("/jobs/" + entry.request.requestId, { method: "DELETE", signal }); }
            catch (error) {
                if (error.httpStatus !== 404) throw error;
                job = { id: entry.request.requestId, recordingId: id, operation, state: "expired", uploaded: [] };
            }
            await this.update(entry, job);
        });
    }

    async hasStoredWork(id) {
        return (await this.store.getProcessing(id)).some(entry => !["cancelled", "expired"].includes(entry.job?.state));
    }

    dispose() {
        this.disposed = true;
        this.abortSelection();
    }
}
