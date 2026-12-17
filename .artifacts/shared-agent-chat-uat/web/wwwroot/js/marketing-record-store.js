const databaseName = "virtual-company-recordings";
export const takeLimitMs = 8 * 60 * 60 * 1000;
const allowedKinds = new Set(["screen", "webcam", "appAudio", "microphone", "music", "voiceover"]);
const allowedModes = new Set(["browser", "windows", "monitor", "obs"]);
const shape = /^(video\/(webm|mp4|x-matroska)|audio\/(webm|mp4|wav|x-wav|mpeg|ogg|flac|aac|x-m4a))(;[\w\s=".,-]+)?$/i;
const safeName = name => typeof name === "string" && name.length > 0 && name.length <= 180 &&
    !/[<>:"/\\|?*\x00-\x1f]/.test(name) && !/[. ]$/.test(name);
const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function recordError(code) {
    return Object.assign(new Error(code), { recordCode: code });
}

export function validateManifest(value) {
    const invalid = () => { throw recordError("InvalidManifest"); };
    const isTime = value => Number.isSafeInteger(value) && value >= 0 && value <= takeLimitMs;
    if (!value || value.schemaVersion !== 1 || typeof value.id !== "string" || value.id.length !== 36 || !guid.test(value.id) ||
        typeof value.title !== "string" || !value.title.trim() || value.title.length > 200 ||
        !allowedModes.has(value.captureMode) || !["completed", "partial"].includes(value.state) ||
        typeof value.startedUtc !== "string" || !Number.isFinite(Date.parse(value.startedUtc)) ||
        !isTime(value.durationMs) || !value.durationMs || !Array.isArray(value.tracks) || value.tracks.length > 16 ||
        !Array.isArray(value.markers) || value.markers.length > 1000) invalid();

    const ids = new Set();
    const names = new Set();
    const tracks = value.tracks.map(track => {
        if (!track || typeof track.id !== "string" || !track.id.length || track.id.length > 70 || /[^\w-]/.test(track.id) || ids.has(track.id) ||
            !allowedKinds.has(track.kind) || typeof track.name !== "string" || track.name.length > 240 ||
            !safeName(track.fileName) || names.has(track.fileName.toLowerCase()) ||
            typeof track.contentType !== "string" || !shape.test(track.contentType) ||
            !isTime(track.offsetMs) || track.offsetMs >= value.durationMs || !isTime(track.durationMs) ||
            !track.durationMs) invalid();
        const video = track.kind === "screen" || track.kind === "webcam";
        if (video !== track.contentType.startsWith("video/")) invalid();
        ids.add(track.id);
        names.add(track.fileName.toLowerCase());
        const { id, kind, name, fileName, contentType, offsetMs, durationMs } = track;
        return { id, kind, name, fileName, contentType, offsetMs, durationMs };
    });
    if (!tracks.some(track => track.kind === "screen")) invalid();

    const markers = value.markers.map(marker => {
        if (!marker || !isTime(marker.atMs) || marker.atMs > value.durationMs ||
            (marker.label != null && (typeof marker.label !== "string" || marker.label.length > 200))) invalid();
        return { atMs: marker.atMs, label: marker.label ?? null };
    }).sort((left, right) => left.atMs - right.atMs);
    const { id, title, captureMode, startedUtc, durationMs, state } = value;
    return { schemaVersion: 1, id: id.toLowerCase(), title: title.trim(), captureMode, startedUtc, durationMs, state, tracks, markers };
}

function requestResult(request) {
    return new Promise((resolve, reject) => {
        request.onsuccess = () => resolve(request.result);
        request.onerror = () => reject(request.error);
    });
}

export async function openRecordStore(scope) {
    if (!globalThis.indexedDB) throw recordError("StorageUnavailable");
    const request = indexedDB.open(databaseName, 2);
    request.onupgradeneeded = event => {
        if (event.oldVersion < 1) {
            const projects = request.result.createObjectStore("projects", { keyPath: ["scope", "id"] });
            projects.createIndex("scope", "scope");
            const chunks = request.result.createObjectStore("chunks", { keyPath: ["scope", "id", "track", "sequence"] });
            chunks.createIndex("take", ["scope", "id"]);
        }
        if (event.oldVersion < 2)
            request.result.createObjectStore("processing", { keyPath: ["scope", "id", "operation"] });
    };
    const db = await requestResult(request);
    db.onversionchange = () => db.close();

    function transaction(names, mode, action) {
        return new Promise((resolve, reject) => {
            const tx = db.transaction(names, mode);
            let result;
            tx.oncomplete = () => resolve(result);
            tx.onabort = () => reject(tx.error ?? recordError("StorageFailed"));
            const complete = value => { result = value; };
            const stores = Object.fromEntries(names.map(name => [name, tx.objectStore(name)]));
            action(stores, complete);
        });
    }

    const row = project => ({ scope, id: project.manifest.id, project });
    return {
        close: () => db.close(),
        list() {
            return transaction(["projects"], "readonly", ({ projects }, complete) => {
                projects.index("scope").getAll(scope).onsuccess = event =>
                    complete(event.target.result.map(item => item.project));
            });
        },
        get(id) {
            return transaction(["projects"], "readonly", ({ projects }, complete) => {
                projects.get([scope, id]).onsuccess = event => complete(event.target.result?.project);
            });
        },
        getProcessing(id) {
            return transaction(["processing"], "readonly", ({ processing }, complete) => {
                processing.getAll(IDBKeyRange.bound([scope, id, ""], [scope, id, "\uffff"])).onsuccess =
                    event => complete(event.target.result.map(item => item.entry));
            });
        },
        putProcessing(entry, expectedRequestId) {
            return transaction(["processing"], "readwrite", ({ processing }, complete) => {
                const { manifest, operation } = entry.request;
                processing.get([scope, manifest.id, operation]).onsuccess = event => {
                    if ((event.target.result?.entry.request.requestId ?? null) !== expectedRequestId) {
                        complete(false);
                        return;
                    }
                    processing.put({ scope, id: manifest.id, operation, entry });
                    complete(true);
                };
            }).then(saved => {
                if (!saved) throw recordError("TakeChanged");
            });
        },
        write(project, expectedRevision = null, media = []) {
            return transaction(["projects", "chunks"], "readwrite", ({ projects, chunks }, complete) => {
                const item = row(project);
                projects.get([scope, item.id]).onsuccess = event => {
                    if ((event.target.result?.project.revision ?? null) !== expectedRevision) {
                        complete(false);
                        return;
                    }
                    projects.put(item);
                    for (const { track, blob } of media)
                        chunks.put({ scope, id: item.id, track, sequence: 0, blob });
                    complete(true);
                };
            }).then(saved => {
                if (!saved) throw recordError("TakeChanged");
            });
        },
        append(id, track, sequence, blob, elapsedMs, markers) {
            return transaction(["projects", "chunks"], "readwrite", ({ projects, chunks }, complete) => {
                projects.get([scope, id]).onsuccess = event => {
                    const item = event.target.result;
                    if (item?.project.manifest.state !== "recording") {
                        complete(false);
                        return;
                    }
                    const manifest = item.project.manifest;
                    manifest.durationMs = Math.max(manifest.durationMs, elapsedMs);
                    manifest.markers = markers;
                    const source = manifest.tracks.find(source => source.id === track.id);
                    source.offsetMs = track.offsetMs;
                    source.durationMs = Math.max(source.durationMs, elapsedMs - source.offsetMs);
                    chunks.put({ scope, id, track: track.id, sequence, blob });
                    projects.put(item);
                    complete(true);
                };
            }).then(saved => {
                if (!saved) throw recordError("TakeChanged");
            });
        },
        async media(id) {
            const rows = await transaction(["chunks"], "readonly", ({ chunks }, complete) => {
                chunks.index("take").getAll([scope, id]).onsuccess = event => complete(event.target.result);
            });
            const result = new Map();
            for (const segment of rows) {
                if (!result.has(segment.track)) result.set(segment.track, []);
                result.get(segment.track).push(segment);
            }
            return result;
        },
        remove(id, expectedRevision) {
            return transaction(["projects", "chunks", "processing"], "readwrite", ({ projects, chunks, processing }, complete) => {
                projects.get([scope, id]).onsuccess = event => {
                    if (event.target.result?.project.revision !== expectedRevision) {
                        complete(false);
                        return;
                    }
                    projects.delete([scope, id]);
                    chunks.delete(IDBKeyRange.bound([scope, id, ""], [scope, id, "\uffff"]));
                    processing.delete(IDBKeyRange.bound([scope, id, ""], [scope, id, "\uffff"]));
                    complete(true);
                };
            }).then(removed => {
                if (!removed) throw recordError("TakeChanged");
            });
        }
    };
}

export function createRecordEdit(durationMs) {
    return {
        format: "landscape", inMs: 0, outMs: durationMs, cropX: 50, webcam: "bottom-right",
        duck: true, tracks: {}, captions: [], cuts: []
    };
}

export async function importRecording(files, store) {
    const selected = [...files];
    const manifests = selected.filter(file => file.name.toLowerCase() === "manifest.json");
    if (manifests.length !== 1 || manifests[0].size > 256 * 1024) throw recordError("NoManifest");
    let data;
    try { data = JSON.parse(await manifests[0].text()); }
    catch { throw recordError("InvalidManifest"); }
    const manifest = validateManifest(data);
    const directory = manifests[0].webkitRelativePath?.split("/").slice(0, -1).join("/");
    const media = manifest.tracks.map(track => {
        const matches = selected.filter(file => file.name.toLowerCase() === track.fileName.toLowerCase() &&
            (!directory || file.webkitRelativePath?.split("/").slice(0, -1).join("/") === directory));
        if (matches.length !== 1 || !matches[0].size) throw recordError("MissingMedia");
        const blob = matches[0].slice(0, matches[0].size, track.contentType.split(";")[0]);
        return { track: track.id, blob };
    });
    const exists = await store.get(manifest.id);
    if (exists) return exists;
    const project = { manifest, edit: createRecordEdit(manifest.durationMs), revision: 1 };
    await store.write(project, null, media);
    return project;
}
