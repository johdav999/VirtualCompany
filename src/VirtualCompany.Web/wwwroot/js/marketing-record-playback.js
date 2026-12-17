import { mediaExtension, newRecorder } from "./marketing-record-capture.js";
import { recordError } from "./marketing-record-store.js";

const isVideo = track => track.kind === "screen" || track.kind === "webcam";
const clamp = (value, min, max) => Math.min(max, Math.max(min, value));
function nextFrame(signal) {
    return new Promise(resolve => {
        if (signal.aborted) { resolve(performance.now()); return; }
        const id = requestAnimationFrame(clock => {
            signal.removeEventListener("abort", cancel);
            resolve(clock);
        });
        const cancel = () => {
            cancelAnimationFrame(id);
            resolve(performance.now());
        };
        signal.addEventListener("abort", cancel, { once: true });
    });
}

export async function mediaBlob(segments, track, patchDuration) {
    const blob = new Blob(segments.map(segment => segment.blob), { type: track.contentType.split(";")[0] });
    if (!patchDuration || !blob.type.endsWith("/webm")) return blob;
    return addWebmDuration(blob, track.durationMs);
}

function ebmlVint(bytes, at, stripMarker) {
    const first = bytes[at];
    if (!first) return null;
    let length = 1;
    while ((first & (0x80 >> (length - 1))) === 0) length++;
    if (at + length > bytes.length) return null;
    const mask = 0xff >> length;
    let value = BigInt(stripMarker ? first & mask : first);
    for (let index = 1; index < length; index++)
        value = (value << 8n) | BigInt(bytes[at + index]);
    return { length, value: Number(value), unknown: stripMarker && value === (1n << BigInt(7 * length)) - 1n };
}

function ebmlElement(bytes, at) {
    const id = ebmlVint(bytes, at, false);
    if (!id) return null;
    const sizeAt = at + id.length;
    const size = ebmlVint(bytes, sizeAt, true);
    if (!size) return null;
    return { id: id.value, sizeAt, size, dataAt: sizeAt + size.length,
        end: sizeAt + size.length + size.value };
}

function ebmlSize(value, width) {
    if (!Number.isSafeInteger(value) || BigInt(value) >= (1n << BigInt(7 * width)) - 1n) return null;
    const bytes = new Uint8Array(width);
    let remaining = (1n << BigInt(width * 7)) | BigInt(value);
    for (let index = width - 1; index >= 0; index--) {
        bytes[index] = Number(remaining & 0xffn);
        remaining >>= 8n;
    }
    return bytes;
}

// Timesliced Chromium MediaRecorder writes a streaming WebM segment without a duration.
// Add Duration to Info for ongoing local seeking, without reading the full media file.
async function addWebmDuration(blob, durationMs) {
    const bytes = new Uint8Array(await blob.slice(0, 256 * 1024).arrayBuffer());
    const header = ebmlElement(bytes, 0);
    if (header?.id !== 0x1a45dfa3) return blob;
    const segment = ebmlElement(bytes, header.end);
    if (segment?.id !== 0x18538067 || !segment.size.unknown) return blob;
    for (let at = segment.dataAt; at < bytes.length;) {
        const element = ebmlElement(bytes, at);
        if (!element || element.size.unknown || element.end > bytes.length || element.id === 0x114d9b74) return blob;
        if (element.id === 0x1549a966) {
            let scale = 1_000_000;
            for (let childAt = element.dataAt; childAt < element.end;) {
                const child = ebmlElement(bytes, childAt);
                if (!child || child.size.unknown || child.end > element.end || child.id === 0x4489) return blob;
                if (child.id === 0x2ad7b1) {
                    scale = 0;
                    for (let index = child.dataAt; index < child.end; index++) scale = scale * 256 + bytes[index];
                }
                childAt = child.end;
            }
            if (!scale || !Number.isSafeInteger(scale)) return blob;
            const duration = new Uint8Array(11);
            duration.set([0x44, 0x89, 0x88]);
            new DataView(duration.buffer).setFloat64(3, durationMs * 1_000_000 / scale);
            const size = ebmlSize(element.size.value + duration.length, element.size.length);
            if (!size) return blob;
            return new Blob([blob.slice(0, element.sizeAt), size, blob.slice(element.dataAt, element.end),
                duration, blob.slice(element.end)], { type: blob.type });
        }
        at = element.end;
    }
    return blob;
}

export function cutSegments(edit) {
    const cut = [];
    for (const segment of edit.cuts) {
        const startMs = Math.max(edit.inMs, segment.startMs);
        const endMs = Math.min(edit.outMs, segment.endMs);
        if (endMs > startMs) cut.push({ startMs, endMs });
    }
    return cut.length ? cut : [{ startMs: edit.inMs, endMs: edit.outMs }];
}

export function moveTimeline(segments, outputMs) {
    const total = segments.reduce((sum, segment) => sum + segment.endMs - segment.startMs, 0);
    let left = clamp(outputMs, 0, total);
    for (let index = 0; index < segments.length; index++) {
        const { startMs, endMs } = segments[index];
        const duration = endMs - startMs;
        if (left < duration || index === segments.length - 1)
            return { atMs: startMs + Math.min(left, duration), index, total };
        left -= duration;
    }
}

export function outputPosition(segments, sourceMs) {
    let outputMs = 0;
    let upcoming = null;
    for (const { startMs, endMs } of segments) {
        if (sourceMs >= startMs && sourceMs < endMs) return outputMs + sourceMs - startMs;
        if (sourceMs < startMs && (!upcoming || upcoming.startMs > startMs)) upcoming = { startMs, outputMs };
        outputMs += endMs - startMs;
    }
    return upcoming?.outputMs ?? outputMs;
}

function mediaReady(element, eventName, timeoutMs = 4000) {
    return new Promise((resolve, reject) => {
        const finish = error => {
            clearTimeout(timer);
            element.removeEventListener(eventName, done);
            element.removeEventListener("error", fail);
            error ? reject(error) : resolve();
        };
        const done = () => finish();
        const fail = () => finish(recordError("PlaybackFailed"));
        const timer = setTimeout(fail, timeoutMs);
        element.addEventListener(eventName, done, { once: true });
        element.addEventListener("error", fail, { once: true });
    });
}

export async function createMediaElement(blob, video) {
    const url = URL.createObjectURL(blob);
    const element = document.createElement(video ? "video" : "audio");
    element.preload = "auto";
    if (video) {
        element.playsInline = true;
        element.muted = true;
    }
    try {
        const ready = mediaReady(element, "loadedmetadata");
        element.src = url;
        await ready;
        return { element, url };
    } catch (error) {
        URL.revokeObjectURL(url);
        throw error;
    }
}

async function moveElement(element, target, requireImage) {
    const at = Math.max(0, Number.isFinite(element.duration) ? Math.min(target, Math.max(0, element.duration - 0.02)) : target);
    if (Math.abs(element.currentTime - at) > 0.025 || element.seeking) {
        const ready = mediaReady(element, "seeked");
        element.currentTime = at;
        await ready;
    }
    if (requireImage && element.readyState < 2) await mediaReady(element, "loadeddata");
}

function fillVideo(context, video, x, y, width, height, cropX) {
    const scale = Math.max(width / video.videoWidth, height / video.videoHeight);
    const areaWidth = width / scale, areaHeight = height / scale;
    const sourceX = (video.videoWidth - areaWidth) * cropX / 100;
    const sourceY = (video.videoHeight - areaHeight) / 2;
    context.drawImage(video, sourceX, sourceY, areaWidth, areaHeight, x, y, width, height);
}

function drawCaption(context, text, width, height) {
    const font = Math.round(Math.min(width, height) * 0.051);
    context.font = "600 " + font + "px system-ui, sans-serif";
    context.textAlign = "center";
    context.textBaseline = "middle";
    const lines = [];
    let line = "";
    for (const word of text.split(/\s+/)) {
        const next = line ? line + " " + word : word;
        if (line && context.measureText(next).width > width * 0.84) {
            lines.push(line);
            line = word;
        } else line = next;
    }
    if (line) lines.push(line);
    const step = font * 1.4;
    const top = height - lines.length * step - height * 0.06;
    context.fillStyle = "rgba(10,18,32,.78)";
    context.fillRect(width * .05, top, width * .9, lines.length * step);
    context.fillStyle = "#fff";
    lines.forEach((value, index) => context.fillText(value, width / 2, top + step * (index + 0.5), width * .84));
}

export class RecordPlayer {
    constructor(canvas, onClock) {
        this.canvas = canvas;
        this.context = canvas.getContext("2d", { alpha: false });
        this.onClock = onClock;
        this.items = [];
        this.position = 0;
    }

    configure(format, size = 960) {
        this.canvas.width = format === "portrait" ? Math.round(size * 9 / 16 / 2) * 2 : size;
        this.canvas.height = format === "portrait" ? size : Math.round(size * 9 / 16 / 2) * 2;
    }

    async setProject(project, media) {
        this.clear();
        this.project = project;
        this.configure(project.edit.format);
        try {
            for (const track of project.manifest.tracks) {
                const segments = media.get(track.id);
                if (!segments?.length) throw recordError("MissingMedia");
                const blob = await mediaBlob(segments, track, project.manifest.captureMode === "browser" || track.kind === "voiceover");
                const video = isVideo(track);
                const source = await createMediaElement(blob, video);
                this.items.push({ ...source, track, video, blob, active: false });
            }
            await this.seekSource(project.edit.inMs);
        } catch (error) {
            this.clear();
            throw error;
        }
    }

    clear() {
        this.pause();
        for (const item of this.items) {
            item.element.removeAttribute("src");
            item.element.load();
            URL.revokeObjectURL(item.url);
            item.input?.disconnect();
            item.gain?.disconnect();
            item.analyser?.disconnect();
        }
        this.items = [];
        this.context.fillStyle = "#0f172a";
        this.context.fillRect(0, 0, this.canvas.width, this.canvas.height);
    }

    dispose() {
        this.clear();
        this.audio?.close().catch(() => {});
    }

    update(project) {
        this.project = project;
        this.configure(project.edit.format);
        this.draw(this.position, outputPosition(cutSegments(project.edit), this.position));
    }

    async prepareAudio(exportOnly = false) {
        const tracks = this.items.filter(item => !item.video);
        if (!tracks.length) return;
        const AudioContext = globalThis.AudioContext ?? globalThis.webkitAudioContext;
        if (!AudioContext) throw recordError("BrowserAudioUnsupported");
        this.audio ??= new AudioContext();
        for (const item of tracks) {
            if (item.input) continue;
            item.input = this.audio.createMediaElementSource(item.element);
            item.gain = this.audio.createGain();
            item.input.connect(item.gain);
            if (["voiceover", "microphone"].includes(item.track.kind)) {
                item.analyser = this.audio.createAnalyser();
                item.analyser.fftSize = 512;
                item.samples = new Float32Array(512);
                item.input.connect(item.analyser);
            }
            if (exportOnly) {
                this.mix ??= this.audio.createMediaStreamDestination();
                item.gain.connect(this.mix);
            } else item.gain.connect(this.audio.destination);
        }
        await this.audio.resume();
        if (this.audio.state !== "running") throw recordError("BrowserAudioUnsupported");
    }

    trackSettings(track) {
        const mix = this.project.edit.tracks[track.id] ?? {};
        const cutTime = mix.timeBase === "cut";
        const offset = (cutTime ? 0 : track.offsetMs) + (mix.delayMs ?? 0);
        return { offset, cutTime, level: mix.gain ?? 1, muted: mix.muted === true };
    }

    async synchronize(atMs, outputMs, play, force) {
        await Promise.all(this.items.map(async item => {
            const settings = this.trackSettings(item.track);
            const localMs = (settings.cutTime ? outputMs : atMs) - settings.offset;
            const active = !settings.muted && localMs >= 0 && localMs <= item.track.durationMs;
            const main = item.track.kind === "screen";
            item.active = active;
            if (!active && !main) { item.element.pause(); return; }
            if (!play || !active) item.element.pause();
            const target = clamp(localMs, 0, item.track.durationMs) / 1000;
            if (force || (active && Math.abs(item.element.currentTime - target) > 0.22))
                await moveElement(item.element, target, item.video);
            if (play && active && item.element.paused && !item.element.ended) {
                await item.element.play();
            }
        }));
    }

    adjustAudio() {
        const speaking = this.project.edit.duck && this.items.some(item => {
            if (!item.active || !item.samples || this.trackSettings(item.track).level === 0) return false;
            item.analyser.getFloatTimeDomainData(item.samples);
            const power = item.samples.reduce((sum, value) => sum + value * value, 0) / item.samples.length;
            return power > 0.0004;
        });
        for (const item of this.items) {
            if (!item.gain) continue;
            const { muted, level } = this.trackSettings(item.track);
            const ducked = speaking && ["appAudio", "music"].includes(item.track.kind);
            item.gain.gain.setTargetAtTime(muted ? 0 : level * (ducked ? .25 : 1), this.audio.currentTime, .06);
        }
    }

    draw(atMs, outputMs) {
        const { width, height } = this.canvas;
        const ctx = this.context;
        const edit = this.project.edit;
        ctx.fillStyle = "#0f172a";
        ctx.fillRect(0, 0, width, height);
        const screen = this.items.find(item => item.track.kind === "screen" && item.active && item.element.readyState >= 2);
        if (screen) fillVideo(ctx, screen.element, 0, 0, width, height, edit.cropX);
        const camera = this.items.find(item => item.track.kind === "webcam" && item.active && item.element.readyState >= 2);
        if (camera && edit.webcam !== "hidden") {
            const insetWidth = Math.round(width * .26), insetHeight = Math.round(insetWidth * 9 / 16);
            const pad = Math.round(width * .027);
            const x = edit.webcam.endsWith("left") ? pad : width - insetWidth - pad;
            const y = edit.webcam.startsWith("top") ? pad : height - insetHeight - pad;
            ctx.fillStyle = "rgba(255,255,255,.82)";
            ctx.fillRect(x - 2, y - 2, insetWidth + 4, insetHeight + 4);
            fillVideo(ctx, camera.element, x, y, insetWidth, insetHeight, 50);
        }
        const caption = edit.captions.find(value => outputMs >= value.startMs && outputMs < value.endMs);
        if (caption) drawCaption(ctx, caption.text, width, height);
        this.position = atMs;
    }

    async seekSource(atMs) {
        this.pause();
        const source = clamp(atMs, 0, this.project.manifest.durationMs);
        const output = outputPosition(cutSegments(this.project.edit), source);
        await this.synchronize(source, output, false, true);
        this.draw(source, output);
        this.onClock?.(source, output);
    }

    async play({ fromMs, exportOnly = false, fixedFps = 0 } = {}) {
        this.pause();
        const run = new AbortController();
        this.run = run;
        const segments = cutSegments(this.project.edit);
        const { total } = moveTimeline(segments, 0);
        let outputMs = fromMs ?? outputPosition(segments, this.position);
        if (outputMs >= total - 20) outputMs = 0;
        try {
            await this.prepareAudio(exportOnly);
            let position = moveTimeline(segments, outputMs);
            await this.synchronize(position.atMs, outputMs, !run.signal.aborted, true);
            let baseline = performance.now() - outputMs, updateAt = 0, syncAt = 0;
            while (!run.signal.aborted && outputMs < total) {
                const clock = await nextFrame(run.signal);
                if (run.signal.aborted) break;
                if (exportOnly && document.hidden) throw recordError("KeepEditorVisible");
                outputMs = Math.min(total, Math.max(0, clock - baseline));
                const next = moveTimeline(segments, outputMs);
                if (next.index !== position.index || clock - syncAt > 150) {
                    await this.synchronize(next.atMs, outputMs, !run.signal.aborted, next.index !== position.index);
                    if (next.index !== position.index) baseline = performance.now() - outputMs;
                    syncAt = clock;
                }
                if (run.signal.aborted) break;
                if (!fixedFps || clock - updateAt >= 1000 / fixedFps - 2) {
                    this.adjustAudio();
                    this.draw(next.atMs, outputMs);
                    this.onClock?.(next.atMs, outputMs);
                    updateAt = clock;
                }
                position = next;
            }
        } finally {
            if (this.run === run) this.pause();
        }
    }

    pause() {
        this.run?.abort();
        for (const item of this.items) item.element.pause();
    }

    async export(format, onProgress) {
        if (!this.canvas.captureStream || !globalThis.MediaRecorder) throw recordError("RecorderUnsupported");
        this.configure(format, 1920);
        await this.prepareAudio(true);
        this.mix?.stream.getAudioTracks().forEach(track => { track.enabled = true; });
        const stream = this.canvas.captureStream(30);
        this.mix?.stream.getAudioTracks().forEach(track => stream.addTrack(track));
        const recorder = newRecorder(stream, true);
        const parts = [];
        const done = new Promise((resolve, reject) => {
            recorder.addEventListener("stop", resolve, { once: true });
            recorder.addEventListener("error", () => reject(recordError("RecorderUnsupported")), { once: true });
        });
        // The recorder can fail before the caller reaches the final await.
        done.catch(() => {});
        recorder.addEventListener("dataavailable", event => { if (event.data.size) parts.push(event.data); });
        const { total } = moveTimeline(cutSegments(this.project.edit), 0);
        const report = this.onClock;
        this.onClock = (_, at) => onProgress(Math.round(at * 100 / total));
        let failure;
        try {
            await this.seekSource(this.project.edit.inMs);
            recorder.start(1000);
            await this.play({ fromMs: 0, exportOnly: true, fixedFps: 30 });
        } catch (error) { failure = error; }
        finally {
            this.onClock = report;
            if (recorder.state !== "inactive") recorder.stop();
            else if (failure) stream.getVideoTracks().forEach(track => track.stop());
        }
        if (failure && !parts.length) throw failure;
        try {
            await done;
            if (failure) throw failure;
            if (!parts.length) throw recordError("EmptyCapture");
            const mimeType = recorder.mimeType;
            const raw = new Blob(parts, { type: mimeType.split(";")[0] });
            const blob = raw.type.endsWith("/webm") ? await addWebmDuration(raw, total) : raw;
            return { blob, ext: mediaExtension(mimeType) };
        } finally { stream.getVideoTracks().forEach(track => track.stop()); }
    }

    async sample(atMs) {
        await this.seekSource(atMs);
        const sample = document.createElement("canvas");
        sample.width = this.canvas.width > this.canvas.height ? 640 : 360;
        sample.height = this.canvas.width > this.canvas.height ? 360 : 640;
        sample.getContext("2d").drawImage(this.canvas, 0, 0, sample.width, sample.height);
        const payload = sample.toDataURL("image/jpeg", .70).split(",")[1];
        if (!payload || payload.length > 170_000) throw recordError("AnalysisMediaFailed");
        return payload;
    }
}
