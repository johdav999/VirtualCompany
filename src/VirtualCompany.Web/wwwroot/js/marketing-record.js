import { BrowserTake, beginVoiceover, mediaExtension, recoverRecordings } from "./marketing-record-capture.js";
import { createMediaElement, cutSegments, moveTimeline, RecordPlayer } from "./marketing-record-playback.js";
import { importRecording, openRecordStore, recordError } from "./marketing-record-store.js";
import { projectTranscript, RecordProcessing } from "./marketing-record-processing.js";
import { WindowsLivePreview } from "./marketing-record-live.js";

const seconds = ms => ms / 1000;
const millis = value => Math.round(Number(value) * 1000);
const clock = ms => {
    const total = Math.floor(ms / 1000);
    return [Math.floor(total / 3600), Math.floor(total / 60) % 60, total % 60]
        .map(part => String(part).padStart(2, "0")).join(":");
};
const supportedAudio = /^audio\/(mpeg|mp4|wav|x-wav|ogg|webm|flac|aac|x-m4a)$/;

function download(blob, fileName) {
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement("a");
    anchor.href = url;
    anchor.download = fileName;
    anchor.click();
    setTimeout(() => URL.revokeObjectURL(url), 30_000);
}

function errorCode(error) {
    return error.recordCode ?? ({
        NotAllowedError: "PermissionDenied", NotFoundError: "DeviceMissing", NotReadableError: "DeviceBusy",
        AbortError: "PermissionDenied", QuotaExceededError: "StorageFull", SecurityError: "StorageUnavailable"
    }[error.name] ?? "OperationFailed");
}

class Workspace {
    constructor(root, receiver, scope, labels, canProcess) {
        this.root = root;
        this.receiver = receiver;
        this.scope = scope;
        this.labels = labels;
        this.canProcess = canProcess;
        this.takeDate = new Intl.DateTimeFormat(document.documentElement.lang || undefined, {
            dateStyle: "medium", timeStyle: "short"
        });
        this.abort = new AbortController();
        this.phase = "Loading";
        this.projects = [];
        this.page = 0;
        this.segmentsChanged = 0;
        this.updateNumber = 0;
        this.liveVideo = root.querySelector("[data-record-live-video]");
        this.windowsPreview = new WindowsLivePreview(root.querySelector("[data-record-windows-picture]"), () => {
            if (this.windowsPreview.live && this.playing) this.stopPlayback();
            this.notify();
        });
        this.createPlayer();
        const signal = this.abort.signal;
        root.addEventListener("click", event => this.handleClick(event), { signal });
        root.addEventListener("change", event => this.handleChange(event), { signal });
        root.addEventListener("input", event => this.handleInput(event), { signal });
        root.addEventListener("keydown", event => {
            if (event.key.toLowerCase() !== "m" || event.repeat || !this.capture || event.target.closest("input,textarea,select,button")) return;
            event.preventDefault();
            this.capture.marker();
        }, { signal });
        window.addEventListener("beforeunload", event => {
            if (!this.capture && !this.voiceover && !this.rendering) return;
            event.preventDefault();
            event.returnValue = "";
        }, { signal });
        document.addEventListener("visibilitychange", () => {
            if (document.hidden && this.rendering) {
                this.renderAborted = true;
                this.renderer?.pause();
            }
        }, { signal });
        this.initialize();
    }

    createPlayer() {
        this.player = new RecordPlayer(this.root.querySelector("canvas[data-record-monitor]"), (atMs, outputMs) => {
            const seek = this.root.querySelector("[data-record-seek]");
            if (seek) {
                seek.value = seconds(atMs);
                seek.setAttribute("aria-valuetext", clock(atMs));
            }
            const playhead = this.root.querySelector("[data-record-playhead]");
            if (playhead && this.project) {
                const fraction = Math.max(0, Math.min(1, atMs / this.project.manifest.durationMs));
                playhead.style.left = `calc(${fraction * 100}% + var(--record-label-width) * ${1 - fraction})`;
            }
            const elapsed = this.root.querySelector("[data-record-elapsed]");
            if (elapsed) elapsed.textContent = clock(outputMs);
        });
    }

    async initialize() {
        try {
            this.store = await openRecordStore(this.scope);
            if (this.disposed) { this.store.close(); return; }
            if (this.canProcess) {
                this.processing = new RecordProcessing(this.scope.split("/")[0], this.scope, this.store, () => this.notify());
                this.processing.initialize();
            }
            await recoverRecordings(this.scope, this.store);
            await this.refresh();
            const latest = this.projects[0];
            if (latest) await this.select(latest.id);
        } catch (error) {
            this.issue = errorCode(error);
            if (!this.store) this.issue = "StorageUnavailable";
        } finally {
            this.phase = this.store ? "Ready" : "Unavailable";
            this.notify();
        }
    }

    async refresh() {
        this.projects = (await this.store.list()).filter(project => project.manifest.state !== "recording")
            .sort((a, b) => Date.parse(b.manifest.startedUtc) - Date.parse(a.manifest.startedUtc))
            .map(({ manifest }) => {
                const { id, title, startedUtc, durationMs, state, captureMode } = manifest;
                return { id, title, startedUtc, createdLocal: this.takeDate.format(new Date(startedUtc)), durationMs, state, captureMode };
            });
        this.page = Math.min(this.page, Math.max(0, Math.ceil(this.projects.length / 20) - 1));
    }

    async select(id) {
        const project = await this.store.get(id);
        if (!project || project.manifest.state === "recording") throw recordError("MissingMedia");
        this.project = project;
        this.processing?.select(project.manifest.id);
        this.rendered = null;
        this.hasPlayback = false;
        this.player.clear();
        try {
            await this.player.setProject(project, await this.store.media(project.manifest.id));
            this.hasPlayback = true;
        } catch (error) {
            this.player.clear();
            throw error;
        }
    }

    notify() {
        if (this.disposed) return;
        const project = this.project;
        const take = project?.manifest;
        const draft = project?.edit;
        const state = {
            phase: this.phase, issue: this.issue ?? null, note: this.note ?? null, updateNumber: ++this.updateNumber,
            capturing: Boolean(this.capture), elapsedMs: this.capture?.elapsed() ?? 0,
            browserPreviewUnavailable: Boolean(this.browserPreviewUnavailable),
            windowsLive: this.windowsPreview.live, windowsPreviewConnected: this.windowsPreview.connected,
            windowsPreviewStatus: this.windowsPreview.status ?? null,
            markerCount: this.capture?.session.markers.length ?? 0,
            noAudio: this.capture?.noAudio ?? project?.noAudio ?? false,
            voiceover: Boolean(this.voiceover), playing: Boolean(this.playing),
            hasPlayback: Boolean(this.hasPlayback), rendered: Boolean(this.rendered),
            progress: this.progress ?? 0, projects: this.projects.slice(this.page * 20, (this.page + 1) * 20),
            moreProjects: this.projects.length > (this.page + 1) * 20, showingOlder: this.page > 0,
            segmentsChanged: this.segmentsChanged,
            selectedId: take?.id, title: take?.title, durationMs: take?.durationMs ?? 0, partial: take?.state === "partial",
            tracks: take?.tracks.map(track => ({ ...track, ...draft.tracks[track.id] })) ?? [],
            markers: take?.markers.slice(-30) ?? [],
            draft: draft ? { ...draft, transcript: undefined } : null,
            savedTranscript: draft?.transcript ?? null, processing: this.processing?.getView() ?? null, revision: project?.revision ?? 0
        };
        const payload = new Blob([JSON.stringify(state)], { type: "application/json" });
        if (payload.size > 18_000) {
            const stream = DotNet.createJSStreamReference(payload);
            this.receiver.invokeMethodAsync("RecordChangedStream", stream).catch(() => this.dispose());
        } else this.receiver.invokeMethodAsync("RecordChanged", state).catch(() => this.dispose());
    }

    async action(work, phase = "Working") {
        if (this.phase !== "Ready" || !this.store) return false;
        this.phase = phase;
        this.issue = this.note = null;
        this.notify();
        try { await work(); return true; }
        catch (error) { this.issue = errorCode(error); return false; }
        finally {
            this.phase = "Ready";
            this.notify();
        }
    }

    handleClick(event) {
        const button = event.target.closest("[data-record-action]");
        if (!button || button.disabled || !this.root.contains(button)) return;
        const action = button.dataset.recordAction, value = button.dataset.value;
        switch (action) {
            case "capture": this.start(); break;
            case "windows": this.requestWindows(value); break;
            case "windows-preview":
                if (this.windowsPreview.connected) this.windowsPreview.hide();
                else {
                    const code = this.windowsCode();
                    if (code) this.windowsPreview.show(code);
                }
                break;
            case "stop": this.stop(); break;
            case "mark":
                if (this.capture) this.addCaptureMarker();
                else this.action(() => this.addMarker());
                break;
            case "take": this.action(() => this.select(value)); break;
            case "more-takes": this.page++; this.notify(); break;
            case "newest-takes": this.page = 0; this.notify(); break;
            case "seek": this.seek(Number(value)); break;
            case "play": this.togglePlay(); break;
            case "voiceover": this.voiceover ? this.voiceover.stop() : this.startVoiceover(); break;
            case "format": this.action(() => this.save(next => { next.edit.format = value; })); break;
            case "toggle-track": this.action(() => this.setTrack(value, "muted", !this.project.edit.tracks[value]?.muted)); break;
            case "track-file": this.action(() => this.downloadTrack(value)); break;
            case "save-trim": this.action(() => this.saveTrim()); break;
            case "save-mix": this.action(() => this.saveMix()); break;
            case "save-cut": this.action(() => this.saveCuts()); break;
            case "remove-cut": this.action(() => this.saveCuts(Number(value))); break;
            case "clear-cut": this.action(async () => {
                await this.save(next => { next.edit.cuts = []; next.edit.captions = []; });
                this.segmentsChanged++;
            }); break;
            case "save-caption": this.action(() => this.saveCaption()); break;
            case "remove-caption": this.action(() => this.save(next => { next.edit.captions.splice(Number(value), 1); })); break;
            case "render": this.action(() => this.render(), "Rendering"); break;
            case "download": if (this.rendered) download(this.rendered.blob, this.rendered.fileName); break;
            case "manifest": this.downloadManifest(); break;
            case "remove": this.action(() => this.remove()); break;
            case "process-render": this.process("render"); break;
            case "process-transcribe": this.process("transcribe"); break;
            case "process-resume": this.resumeProcessing(value); break;
            case "process-cancel": this.processing?.cancel(value); break;
            case "process-refresh": this.processing?.initialize(); break;
            case "transcript-captions": this.action(() => this.applyTranscriptCaptions()); break;
            case "save-transcript": this.action(() => this.saveTranscript()); break;
            case "use-transcript": this.useTranscript(); break;
            default: break;
        }
    }

    handleChange(event) {
        const input = event.target;
        if (input.matches("[data-record-import]") && input.files.length) {
            const files = Array.from(input.files);
            input.value = "";
            this.action(async () => {
                const project = await importRecording(files, this.store);
                this.page = 0;
                await this.refresh();
                await this.select(project.manifest.id);
                this.note = "ImportComplete";
            }, "Importing");
        } else if (input.matches("[data-record-music]") && input.files.length) {
            const file = input.files[0];
            input.value = "";
            this.action(async () => {
                const mimetype = file.type || ({
                    mp3: "audio/mpeg", m4a: "audio/mp4", wav: "audio/wav", ogg: "audio/ogg", flac: "audio/flac", webm: "audio/webm"
                }[file.name.split(".").at(-1).toLowerCase()]);
                if (!mimetype || !supportedAudio.test(mimetype) || file.size > 200 * 1024 * 1024) throw recordError("InvalidAudioFile");
                const blob = file.slice(0, file.size, mimetype);
                const { url, element } = await createMediaElement(blob, false);
                try {
                    if (!Number.isFinite(element.duration) || element.duration <= 0) throw recordError("InvalidAudioFile");
                    await this.addAudio("music", file.name.slice(0, 240), blob, Math.round(element.duration * 1000), this.player.position);
                } finally {
                    element.removeAttribute("src");
                    element.load();
                    URL.revokeObjectURL(url);
                }
            });
        } else if (input.matches("[data-record-level]")) {
            this.action(() => this.setTrack(input.dataset.value, "gain", input.valueAsNumber / 100));
        } else if (input.matches("[data-record-delay]")) {
            this.action(() => this.setTrack(input.dataset.value, "delayMs", millis(input.valueAsNumber)));
        }
    }

    handleInput(event) {
        const input = event.target;
        if (input.matches("[data-record-seek]")) this.seek(millis(input.value));
        if (input.matches("[data-record-pairing]")) {
            input.setCustomValidity("");
            if (this.windowsPreview.connected) this.windowsPreview.hide();
        }
    }

    requestWindows(action) {
        if (!["start", "stop", "test", "mark"].includes(action)) return;
        const code = this.windowsCode();
        if (code) window.location.assign("virtualcompany-recorder:request?action=" + action + "&code=" + code.toLowerCase());
    }

    windowsCode() {
        const input = this.root.querySelector("[data-record-pairing]");
        const code = input?.value.trim();
        if (!/^[\da-f]{32}$/i.test(code ?? "")) {
            input?.setCustomValidity(this.labels.pairingInvalid);
            input?.reportValidity();
            return;
        }
        return code;
    }

    async start() {
        if (this.capture || this.voiceover || this.phase !== "Ready") return;
        // action invokes work synchronously before its first await to preserve user activation.
        await this.action(async () => {
            this.stopPlayback();
            const inputs = this.root.querySelectorAll("[data-record-option]");
            const values = Object.fromEntries([...inputs].map(input =>
                [input.dataset.recordOption, input.type === "checkbox" ? input.checked : input.value]));
            const title = values.title.trim().slice(0, 200) || this.labels.defaultTitle;
            this.capture = await BrowserTake.start(this.scope, this.store, { ...values, title, labels: this.labels }, signal => {
                if (signal === "ended") this.stop();
                else this.notify();
            });
            if (this.disposed) await this.stop();
            else this.showBrowserPreview(this.capture);
        }, "SelectingSource");
    }

    showBrowserPreview(take) {
        const video = this.liveVideo;
        const track = take.pictureTrack;
        if (!video || !track) return;
        const unavailable = () => {
            if (this.disposed || this.capture !== take || this.phase === "SavingTake") return;
            this.browserPreviewUnavailable = true;
            this.notify();
        };
        try {
            video.muted = true;
            video.srcObject = new MediaStream([track]);
            video.play().catch(unavailable);
        } catch { unavailable(); }
    }

    async stop() {
        if (!this.capture || this.phase === "SavingTake") return;
        const take = this.capture;
        this.phase = "SavingTake";
        this.issue = this.note = null;
        this.notify();
        let project;
        try {
            project = await take.stop();
        } catch (error) { this.issue = errorCode(error); }
        finally {
            this.capture = null;
            this.browserPreviewUnavailable = false;
            this.clearBrowserPreview();
            this.phase = project ? "LoadingPreview" : "Ready";
            if (project) this.note = project.manifest.state === "partial" ? "PartialSaved" : "TakeSaved";
            this.notify();
        }
        if (!project || this.disposed) return;
        try {
            this.page = 0;
            await this.refresh();
            await this.select(project.manifest.id);
        } catch (error) { this.issue = errorCode(error); }
        finally {
            this.phase = "Ready";
            this.notify();
        }
    }

    clearBrowserPreview() {
        // A preview cleanup failure must leave the capture controls usable.
        try { if (this.liveVideo?.srcObject) this.liveVideo.srcObject = null; }
        catch {}
    }

    addCaptureMarker() {
        const input = this.root.querySelector("[data-record-marker-label]");
        this.capture.marker(input?.value);
        if (input) input.value = "";
    }

    async addMarker() {
        const input = this.root.querySelector("[data-record-marker-label]");
        const atMs = Math.round(this.player.position), label = input?.value.trim().slice(0, 200) || null;
        await this.save(next => {
            if (next.manifest.markers.length >= 1000) throw recordError("MarkerLimit");
            next.manifest.markers.push({ atMs, label });
            next.manifest.markers.sort((a, b) => a.atMs - b.atMs);
        });
        if (input) input.value = "";
    }

    stopPlayback() {
        this.playing = false;
        this.player.pause();
    }

    async seek(atMs) {
        if (!this.hasPlayback || this.phase !== "Ready" || this.capture || this.rendering) return;
        this.stopPlayback();
        this.seekPending = atMs;
        if (this.seeking) return;
        this.seeking = true;
        try {
            while (this.seekPending != null) {
                const next = this.seekPending;
                this.seekPending = null;
                await this.player.seekSource(next);
            }
        } catch (error) { this.issue = errorCode(error); }
        finally { this.seeking = false; this.notify(); }
    }

    async togglePlay() {
        if (!this.hasPlayback || this.phase !== "Ready" || this.capture || this.voiceover || this.seeking) return;
        if (this.playing) { this.stopPlayback(); this.notify(); return; }
        this.issue = null;
        this.playing = true;
        this.notify();
        const run = Symbol();
        this.playRun = run;
        try { await this.player.play(); }
        catch (error) { this.issue = errorCode(error); }
        finally {
            if (this.playRun === run) {
                this.playing = false;
                this.notify();
            }
        }
    }

    async save(mutate, media = []) {
        if (!this.project) throw recordError("MissingMedia");
        this.stopPlayback();
        const previous = this.project;
        const project = structuredClone(previous);
        mutate(project);
        project.revision++;
        await this.store.write(project, previous.revision, media);
        this.project = project;
        this.rendered = null;
        if (media.length) await this.select(project.manifest.id);
        else if (this.hasPlayback) this.player.update(project);
    }

    async setTrack(id, name, value) {
        if (!Number.isFinite(value) && typeof value !== "boolean") throw recordError("InvalidMix");
        if ((name === "gain" && (value < 0 || value > 1)) || (name === "delayMs" && Math.abs(value) > 30_000))
            throw recordError("InvalidMix");
        await this.save(next => { (next.edit.tracks[id] ??= {})[name] = value; });
        await this.player.seekSource(this.player.position);
    }

    async saveTrim() {
        const start = millis(this.root.querySelector("[data-record-in]").value);
        const finish = millis(this.root.querySelector("[data-record-out]").value);
        if (!Number.isFinite(start) || !Number.isFinite(finish) || start < 0 || finish - start < 100 || finish > this.project.manifest.durationMs)
            throw recordError("InvalidTrim");
        await this.save(next => {
            if (start !== next.edit.inMs || finish !== next.edit.outMs) {
                next.edit.captions = [];
                next.edit.cuts = next.edit.cuts.filter(cut => cut.startMs < finish && cut.endMs > start);
                this.segmentsChanged++;
            }
            next.edit.inMs = start;
            next.edit.outMs = finish;
        });
        if (this.hasPlayback) await this.player.seekSource(start);
    }

    async saveMix() {
        const crop = Number(this.root.querySelector("[data-record-crop]").value);
        const webcam = this.root.querySelector("[data-record-camera]").value;
        const duck = this.root.querySelector("[data-record-duck]").checked;
        if (crop < 0 || crop > 100 || !Number.isFinite(crop) || !["top-left", "top-right", "bottom-left", "bottom-right", "hidden"].includes(webcam))
            throw recordError("InvalidMix");
        await this.save(next => { Object.assign(next.edit, { cropX: crop, webcam, duck }); });
    }

    async saveCuts(skip = -1) {
        const cuts = [...this.root.querySelectorAll("[data-record-cut]")].filter((_, index) => index !== skip).map(row => ({
            startMs: millis(row.querySelector("[data-record-cut-start]").value),
            endMs: millis(row.querySelector("[data-record-cut-end]").value)
        }));
        this.validateCuts(cuts);
        await this.save(next => {
            next.edit.cuts = cuts;
            next.edit.captions = [];
            if (cuts.length) {
                next.edit.inMs = 0;
                next.edit.outMs = next.manifest.durationMs;
            }
        });
        this.segmentsChanged++;
    }

    validateCuts(cuts) {
        let last = 0;
        for (const cut of [...cuts].sort((left, right) => left.startMs - right.startMs)) {
            if (!Number.isSafeInteger(cut.startMs) || !Number.isSafeInteger(cut.endMs) || cut.startMs < last ||
                cut.endMs <= cut.startMs || cut.endMs > this.project.manifest.durationMs) throw recordError("InvalidTrim");
            last = cut.endMs;
        }
    }

    async saveCaption() {
        const text = this.root.querySelector("[data-record-caption-text]").value.trim();
        const start = millis(this.root.querySelector("[data-record-caption-start]").value);
        const finish = millis(this.root.querySelector("[data-record-caption-end]").value);
        const { total } = moveTimeline(cutSegments(this.project.edit), 0);
        if (!text || text.length > 200 || !Number.isSafeInteger(start) || !Number.isSafeInteger(finish) || start < 0 ||
            finish <= start || finish > total || this.project.edit.captions.length >= 30 ||
            this.project.edit.captions.some(caption => start < caption.endMs && finish > caption.startMs))
            throw recordError("InvalidCaption");
        await this.save(next => {
            next.edit.captions.push({ startMs: start, endMs: finish, text });
            next.edit.captions.sort((a, b) => a.startMs - b.startMs);
        });
        this.root.querySelector("[data-record-caption-text]").value = "";
    }

    async startVoiceover() {
        if (this.capture || !this.project || !this.hasPlayback) return;
        await this.action(async () => {
            await this.acquireVoiceover();
        }, "SelectingSource");
    }

    async acquireVoiceover() {
        this.stopPlayback();
        const offsetMs = this.player.position;
        const takeId = this.project.manifest.id;
        this.voiceover = await beginVoiceover();
        if (this.disposed) this.voiceover.stop();
        this.voiceover.result.then(result => this.finishVoiceover(takeId, offsetMs, result),
            error => this.finishVoiceover(takeId, offsetMs, null, error));
    }

    async finishVoiceover(takeId, offsetMs, result, failure) {
        this.voiceover = null;
        if (this.disposed || takeId !== this.project?.manifest.id) return;
        this.phase = "Working";
        try {
            if (failure) throw failure;
            await this.addAudio("voiceover", this.labels.voiceover, result.blob, result.durationMs, offsetMs);
            this.note = "VoiceoverSaved";
        } catch (error) { this.issue = errorCode(error); }
        finally { this.phase = "Ready"; this.notify(); }
    }

    async addAudio(kind, name, blob, durationMs, offset, timeBase = "source") {
        if (this.project.manifest.tracks.length >= 16) throw recordError("TrackLimit");
        const id = kind + "-" + crypto.randomUUID();
        const track = { id, kind, name, contentType: blob.type, fileName: id + "." + mediaExtension(blob.type),
            offsetMs: Math.max(0, Math.min(this.project.manifest.durationMs - 1, Math.round(offset))),
            durationMs };
        await this.save(next => {
            next.manifest.tracks.push(track);
            if (timeBase === "cut") next.edit.tracks[id] = { timeBase };
        }, [{ track: id, blob }]);
        await this.player.seekSource(track.offsetMs);
    }

    async downloadTrack(id) {
        const track = this.project.manifest.tracks.find(track => track.id === id);
        if (!track) throw recordError("MissingMedia");
        const segments = (await this.store.media(this.project.manifest.id)).get(track.id);
        if (!segments?.length) throw recordError("MissingMedia");
        download(new Blob(segments.map(segment => segment.blob), { type: track.contentType }), track.fileName);
    }

    downloadManifest() {
        if (!this.project) return;
        download(new Blob([JSON.stringify(this.project.manifest, null, 2)], { type: "application/json" }), "manifest.json");
    }

    async remove() {
        const project = this.project;
        if (this.processing && await this.processing.hasStoredWork(project.manifest.id))
            throw recordError("ProcessingBeforeRemove");
        await this.store.remove(project.manifest.id, project.revision);
        this.hasPlayback = false;
        this.project = this.rendered = null;
        this.processing?.select(null);
        this.player.clear();
        await this.refresh();
        if (this.projects[0]) await this.select(this.projects[0].id);
        this.note = "TakeRemoved";
    }

    process(operation) {
        if (!this.project || !this.processing || this.phase !== "Ready" || this.capture || this.voiceover) return;
        const consent = this.root.querySelector(`[data-record-process-consent="${operation}"]`);
        if (!consent?.checked) return;
        const options = operation === "transcribe" ? {
            audioTrackId: this.root.querySelector("[data-record-transcribe-source]")?.value,
            language: this.root.querySelector("[data-record-transcribe-language]")?.value
        } : {};
        this.processing.start(operation, this.project, options);
    }

    resumeProcessing(operation) {
        if (this.phase !== "Ready" || this.capture || this.voiceover) return;
        this.processing?.resume(operation);
    }

    async applyTranscriptCaptions() {
        const entry = this.processing?.entries.get("transcribe");
        const result = entry?.job?.transcript;
        const track = this.project?.manifest.tracks.find(track => track.id === entry?.request.audioTrackId);
        if (!result || !track) throw recordError("TranscriptNoCaptions");
        const captions = projectTranscript(result.segments, this.project.edit, track);
        if (!captions.length) throw recordError("TranscriptNoCaptions");
        if (captions.length > 200) throw recordError("TranscriptTooManyCaptions");
        if (this.project.edit.captions.length && !this.root.querySelector("[data-record-caption-replace]")?.checked)
            throw recordError("TranscriptCaptionConfirmation");
        await this.save(next => { next.edit.captions = captions; });
        this.note = "TranscriptCaptionsAdded";
    }

    async saveTranscript() {
        const transcript = this.root.querySelector("[data-record-transcript]")?.value.slice(0, 16000) ?? "";
        if (this.project.edit.transcript !== transcript) {
            const previous = this.project;
            const next = { ...previous, edit: { ...previous.edit, transcript }, revision: previous.revision + 1 };
            await this.store.write(next, previous.revision);
            this.project = next;
        }
        this.note = "TranscriptSaved";
    }

    useTranscript() {
        const source = this.processing?.entries.get("transcribe")?.job?.transcript?.text;
        const area = this.root.querySelector("[data-record-transcript]");
        if (area && source) area.value = source.slice(0, 16000);
    }

    async render() {
        if (!this.hasPlayback || !this.project) return;
        const project = this.project;
        this.stopPlayback();
        this.rendering = true;
        this.renderAborted = false;
        this.progress = 0;
        const renderer = new RecordPlayer(document.createElement("canvas"));
        this.renderer = renderer;
        try {
            await renderer.setProject(project, await this.store.media(project.manifest.id));
            const report = value => {
                if (value >= this.progress + 3 || value === 100) {
                    this.progress = value;
                    this.notify();
                }
            };
            const output = await renderer.export(project.edit.format, report);
            if (this.renderAborted) throw recordError("KeepEditorVisible");
            this.rendered = { blob: output.blob, fileName: (project.manifest.title.replace(/[<>:"/\\|?*\x00-\x1f]/g, "_") || "recording") +
                "-" + (project.edit.format === "portrait" ? "9x16" : "16x9") + "." + output.ext };
            this.note = "RenderReady";
        } finally {
            renderer.dispose();
            this.renderer = null;
            this.rendering = false;
        }
    }

    async analysisFrames(recordingId) {
        if (!this.project || this.project.manifest.id !== recordingId || !this.hasPlayback || this.phase !== "Ready")
            throw recordError("MissingMedia");
        const manifest = this.project.manifest;
        const canvas = document.createElement("canvas");
        const renderer = new RecordPlayer(canvas);
        const project = { ...this.project, edit: { ...this.project.edit, format: "landscape", captions: [] } };
        const primary = manifest.tracks.find(track => track.kind === "screen");
        const usableAt = ms => Math.max(primary.offsetMs, Math.min(
            primary.offsetMs + primary.durationMs - 80, manifest.durationMs - 1, Math.round(ms)));
        const stamps = [...new Set([0.1, 0.3, 0.5, 0.7, 0.9].map(ratio => usableAt(manifest.durationMs * ratio)))];
        if (manifest.markers.length && stamps.length < 6)
            stamps.push(usableAt(manifest.markers.at(-1).atMs));
        const frames = [];
        try {
            // Samples are composed at 640×360. The originals remain in browser storage.
            await renderer.setProject(project, await this.store.media(project.manifest.id));
            for (const atMs of [...new Set(stamps)].sort((a, b) => a - b))
                frames.push({ atMs, jpegBase64: await renderer.sample(atMs) });
            const transcript = this.root.querySelector("[data-record-transcript]")?.value.trim().slice(0, 4500) || null;
            const payload = JSON.stringify({ transcript, frames, markers: manifest.markers.slice(-64)
                .map(marker => ({ ...marker, label: marker.label?.slice(0, 100) ?? null })) });
            return DotNet.createJSStreamReference(new Blob([payload], { type: "application/json" }));
        } finally { renderer.dispose(); }
    }

    async applyCut(recordingId, cut) {
        if (this.project?.manifest.id !== recordingId) throw recordError("TakeChanged");
        const applied = await this.action(async () => {
            const cuts = cut.segments.map(segment => ({ startMs: segment.startMs, endMs: segment.endMs }));
            this.validateCuts(cuts);
            await this.save(next => {
                next.edit.inMs = 0;
                next.edit.outMs = next.manifest.durationMs;
                next.edit.cuts = cuts;
                next.edit.format = cut.format;
                next.edit.captions = cut.captions.slice(0, 30)
                    .map(caption => ({ startMs: caption.startMs, endMs: caption.endMs, text: caption.text.slice(0, 200) }));
            });
            this.segmentsChanged++;
            await this.player.seekSource(cuts[0]?.startMs ?? 0);
        });
        if (!applied) throw recordError(this.issue ?? "TakeChanged");
    }

    async addNarration(recordingId, source) {
        if (this.project?.manifest.id !== recordingId) throw recordError("TakeChanged");
        const added = await this.action(async () => {
            const bytes = await source.arrayBuffer();
            const blob = new Blob([bytes], { type: "audio/wav" });
            const { url, element } = await createMediaElement(blob, false);
            try {
                if (!Number.isFinite(element.duration) || element.duration <= 0) throw recordError("InvalidAudioFile");
                const start = cutSegments(this.project.edit)[0].startMs;
                await this.addAudio("voiceover", this.labels.voiceover, blob, Math.round(element.duration * 1000), start, "cut");
                this.note = "VoiceoverSaved";
            } finally {
                element.removeAttribute("src");
                element.load();
                URL.revokeObjectURL(url);
            }
        });
        if (!added) throw recordError(this.issue ?? "TakeChanged");
    }

    dispose() {
        if (this.disposed) return;
        this.disposed = true;
        this.abort.abort();
        this.clearBrowserPreview();
        this.windowsPreview.hide();
        this.player.dispose();
        this.renderer?.dispose();
        this.processing?.dispose();
        this.voiceover?.stop();
        if (this.capture) this.capture.stop().catch(() => {}).finally(() => this.store?.close());
        else this.store?.close();
    }
}

export function mountRecordWorkspace(root, receiver, scope, labels, canProcess) {
    const controller = new Workspace(root, receiver, scope, labels, canProcess);
    return {
        analysisFrames: recordingId => controller.analysisFrames(recordingId),
        applyCut: (recordingId, cut) => controller.applyCut(recordingId, cut),
        addNarration: (recordingId, source) => controller.addNarration(recordingId, source),
        dispose: () => controller.dispose()
    };
}
