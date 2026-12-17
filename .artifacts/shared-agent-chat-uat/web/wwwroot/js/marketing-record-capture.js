import { createRecordEdit, recordError, takeLimitMs } from "./marketing-record-store.js";

const candidates = {
    video: ["video/webm;codecs=vp8", "video/webm;codecs=vp9", "video/mp4", "video/webm"],
    audio: ["audio/webm;codecs=opus", "audio/mp4", "audio/webm"]
};

function stopStreams(streams) {
    for (const stream of streams) stream.getTracks().forEach(track => track.stop());
}

export function newRecorder(stream, video, preview = false) {
    const type = video ? "video" : "audio";
    const mimeType = candidates[type].find(type => MediaRecorder.isTypeSupported(type));
    if (!mimeType) throw recordError("RecorderUnsupported");
    const rates = video ? { videoBitsPerSecond: preview ? 1_000_000 : 10_000_000, audioBitsPerSecond: 128_000 }
        : { audioBitsPerSecond: 128_000 };
    return new MediaRecorder(stream, { mimeType, ...rates });
}

export function mediaExtension(contentType) {
    const type = contentType.split(";")[0];
    if (type.endsWith("/mp4") && type.startsWith("audio/")) return "m4a";
    return type.split("/")[1];
}

export async function acquireCaptureLock(scope) {
    if (!navigator.locks) return () => {};
    return new Promise((resolve, reject) => {
        navigator.locks.request("vc-record-capture:" + scope, { ifAvailable: true }, lock => {
            if (!lock) {
                reject(recordError("CaptureBusy"));
                return;
            }
            return new Promise(done => resolve(done));
        }).catch(reject);
    });
}

export async function recoverRecordings(scope, store) {
    let release;
    try { release = await acquireCaptureLock(scope); }
    catch (error) {
        if (error.recordCode === "CaptureBusy") return;
        throw error;
    }
    // Without cross-tab locking, a different tab cannot be distinguished from an interrupted take.
    if (!navigator.locks) { release(); return; }
    try {
        for (const project of await store.list()) {
            if (project.manifest.state !== "recording") continue;
            const media = await store.media(project.manifest.id);
            project.manifest.tracks = project.manifest.tracks.filter(track => track.durationMs && media.has(track.id));
            if (!project.manifest.tracks.some(track => track.kind === "screen")) {
                await store.remove(project.manifest.id, project.revision);
                continue;
            }
            project.manifest.state = "partial";
            project.edit = createRecordEdit(project.manifest.durationMs);
            const revision = project.revision++;
            await store.write(project, revision);
        }
    } finally { release(); }
}

export class BrowserTake {
    static async start(scope, store, options, report) {
        if (!navigator.mediaDevices?.getDisplayMedia || !globalThis.MediaRecorder)
            throw recordError("CaptureUnsupported");
        // Call synchronously from the click handler before awaiting a lock or Blazor round trip.
        const display = await navigator.mediaDevices.getDisplayMedia({
            video: { width: { ideal: 1920 }, height: { ideal: 1080 }, frameRate: { ideal: 60, max: 60 } },
            audio: true, selfBrowserSurface: "exclude", systemAudio: "exclude", surfaceSwitching: "include"
        });
        const streams = [display];
        let release;
        try {
            release = await acquireCaptureLock(scope);
            const screen = display.getVideoTracks()[0];
            if (!screen) throw recordError("NoScreen");
            const displayAudio = screen.getSettings().displaySurface === "browser" ? display.getAudioTracks()[0] : null;
            display.getAudioTracks().filter(track => track !== displayAudio).forEach(track => track.stop());
            const sources = [["screen", screen]];
            if (displayAudio) sources.push(["appAudio", displayAudio]);
            if (options.cam || options.mic) {
                const devices = await navigator.mediaDevices.getUserMedia({
                    video: options.cam ? { width: { ideal: 1280 }, height: { ideal: 720 } } : false,
                    audio: options.mic ? { echoCancellation: true, noiseSuppression: true } : false
                });
                streams.push(devices);
                for (const [kind, track] of [["webcam", devices.getVideoTracks()[0]], ["microphone", devices.getAudioTracks()[0]]])
                    if (track) sources.push([kind, track]);
            }
            if (sources.some(([, track]) => track.readyState !== "live")) throw recordError("SourceClosed");
            const take = new BrowserTake(store, streams, release, report, options.title, !displayAudio, options.format);
            await take.begin(sources, options.labels);
            return take;
        } catch (error) {
            stopStreams(streams);
            release?.();
            throw error;
        }
    }

    constructor(store, streams, release, report, title, noAudio, format) {
        this.store = store;
        this.streams = streams;
        this.release = release;
        this.report = report;
        this.noAudio = noAudio;
        this.format = format === "portrait" ? "portrait" : "landscape";
        this.session = {
            schemaVersion: 1, id: crypto.randomUUID(), title, captureMode: "browser",
            startedUtc: new Date().toISOString(), durationMs: 0, state: "recording", tracks: [], markers: []
        };
        this.trackRecorders = [];
        this.pending = Promise.resolve();
    }

    elapsed() {
        return Math.min(takeLimitMs, Math.max(0, Math.round(performance.now() - this.started)));
    }

    get pictureTrack() {
        return this.trackRecorders.find(({ track }) => track.kind === "screen")?.input;
    }

    marker(label) {
        if (this.stopping || this.session.markers.length >= 1000) return;
        this.session.markers.push({ atMs: this.elapsed(), label: label?.trim().slice(0, 200) || null });
        this.report("tick");
    }

    async begin(sources, labels) {
        this.started = performance.now();
        for (const [kind, input] of sources) {
            const video = kind === "screen" || kind === "webcam";
            const recorder = newRecorder(new MediaStream([input]), video);
            const track = {
                id: kind, kind, name: (input.label || labels[kind]).slice(0, 240), contentType: recorder.mimeType,
                fileName: kind + "." + mediaExtension(recorder.mimeType), offsetMs: 0, durationMs: 0
            };
            const item = { recorder, track, input, sequence: 0 };
            item.stopped = new Promise(resolve => recorder.addEventListener("stop", resolve, { once: true }));
            recorder.addEventListener("dataavailable", event => {
                if (!event.data.size) return;
                const elapsedMs = Math.max(track.offsetMs + 1, item.endedAt ?? this.stopAt ?? this.elapsed());
                track.durationMs = Math.max(track.durationMs, elapsedMs - track.offsetMs);
                const markers = this.session.markers.slice();
                const sequence = item.sequence++;
                this.pending = this.pending.then(() => this.store.append(this.session.id, track, sequence, event.data, elapsedMs, markers))
                    .catch(() => {
                        this.failure = "StorageFailed";
                        this.report("ended");
                    });
            });
            recorder.addEventListener("error", () => {
                this.failure = "SourceClosed";
                this.report("ended");
            });
            input.addEventListener("ended", () => {
                item.endedAt = this.elapsed();
                if (kind === "screen") this.report("ended");
                else {
                    if (recorder.state !== "inactive") recorder.stop();
                    this.failure = "SourceClosed";
                    this.report("tick");
                }
            }, { once: true });
            this.trackRecorders.push(item);
            this.session.tracks.push(track);
        }
        await this.store.write({
            manifest: this.session, revision: 1, edit: { ...createRecordEdit(0), format: this.format }, noAudio: this.noAudio
        });
        this.started = performance.now();
        try {
            for (const { recorder, track, input } of this.trackRecorders) {
                if (input.readyState !== "live") throw recordError("SourceClosed");
                track.offsetMs = this.elapsed();
                recorder.start(1000);
            }
        } catch (error) {
            for (const { recorder } of this.trackRecorders)
                if (recorder.state !== "inactive") recorder.stop();
            await this.store.remove(this.session.id, 1);
            throw error;
        }
        this.timer = setInterval(() => this.report(this.elapsed() >= takeLimitMs ? "ended" : "tick"), 500);
    }

    stop() {
        if (!this.stopping) this.stopping = this.finish();
        return this.stopping;
    }

    async finish() {
        clearInterval(this.timer);
        this.stopAt = this.elapsed();
        try {
            const active = this.trackRecorders.filter(item => item.sequence || item.recorder.state !== "inactive");
            for (const { recorder } of active)
                if (recorder.state !== "inactive") recorder.stop();
            stopStreams(this.streams);
            await Promise.race([
                Promise.all(active.map(item => item.stopped)),
                new Promise(resolve => setTimeout(resolve, 5000))
            ]);
            await this.pending;
            const stored = await this.store.get(this.session.id);
            const media = await this.store.media(this.session.id);
            const usable = this.trackRecorders.flatMap(({ track }) => {
                const saved = stored?.manifest.tracks.find(source => source.id === track.id);
                return media.has(track.id) && saved?.durationMs
                    ? [{ ...track, durationMs: Math.min(track.durationMs, saved.durationMs) }]
                    : [];
            });
            if (!usable.some(track => track.kind === "screen")) {
                await this.store.remove(this.session.id, 1);
                throw recordError(this.failure ?? "EmptyCapture");
            }
            this.session.durationMs = Math.max(stored.manifest.durationMs, ...usable.map(track => track.offsetMs + track.durationMs));
            this.session.markers = this.session.markers.filter(marker => marker.atMs <= this.session.durationMs);
            this.session.tracks = usable;
            this.session.state = this.failure ? "partial" : "completed";
            const project = {
                manifest: this.session, edit: { ...createRecordEdit(this.session.durationMs), format: this.format },
                revision: 2, noAudio: this.noAudio
            };
            await this.store.write(project, 1);
            return project;
        } finally {
            stopStreams(this.streams);
            this.release();
        }
    }
}

export async function beginVoiceover() {
    if (!navigator.mediaDevices?.getUserMedia || !globalThis.MediaRecorder) throw recordError("CaptureUnsupported");
    const media = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true } });
    const chunks = [];
    try {
        const input = media.getAudioTracks()[0];
        if (!input) throw recordError("SourceClosed");
        const recorder = newRecorder(media, false);
        let failed = false;
        recorder.addEventListener("dataavailable", event => { if (event.data.size) chunks.push(event.data); });
        recorder.addEventListener("error", () => { failed = true; });
        const completed = new Promise(resolve => recorder.addEventListener("stop", resolve, { once: true }));
        const started = performance.now();
        recorder.start(500);
        const timer = setTimeout(() => { if (recorder.state !== "inactive") recorder.stop(); }, 10 * 60 * 1000);
        const result = completed.then(() => {
            clearTimeout(timer);
            stopStreams([media]);
            if (failed || !chunks.length) throw recordError("EmptyCapture");
            return {
                blob: new Blob(chunks, { type: recorder.mimeType }), durationMs: Math.round(performance.now() - started)
            };
        });
        input.addEventListener("ended", () => { if (recorder.state !== "inactive") recorder.stop(); }, { once: true });
        return { result, stop: () => { if (recorder.state !== "inactive") recorder.stop(); } };
    } catch (error) {
        stopStreams([media]);
        throw error;
    }
}
