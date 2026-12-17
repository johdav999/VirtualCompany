import test from "node:test";
import assert from "node:assert/strict";
import { projectTranscript, RecordProcessing } from "../../../src/VirtualCompany.Web/wwwroot/js/marketing-record-processing.js";
import { createRecordEdit } from "../../../src/VirtualCompany.Web/wwwroot/js/marketing-record-store.js";

test("timed speech remaps across source cuts in edit order with track delay", () => {
    const edit = createRecordEdit(10000);
    edit.cuts = [{ startMs: 6000, endMs: 8000 }, { startMs: 1000, endMs: 2500 }];
    edit.tracks.voice = { delayMs: 200 };
    const result = projectTranscript([
        { startMs: 600, endMs: 1500, text: "Earlier" },
        { startMs: 5700, endMs: 6800, text: "Later" }
    ], edit, { id: "voice", offsetMs: 500 });
    assert.deepEqual(result, [
        { startMs: 0, endMs: 1000, text: "Later" },
        { startMs: 2000, endMs: 2700, text: "Earlier" }
    ]);
});

test("generated voice-over timing is continuous across the finished cut", () => {
    const edit = createRecordEdit(10000);
    edit.cuts = [{ startMs: 1000, endMs: 2400 }, { startMs: 6000, endMs: 8000 }];
    edit.tracks.voice = { timeBase: "cut", delayMs: 50 };
    const result = projectTranscript([
        { startMs: 1000, endMs: 1500, text: "First" },
        { startMs: 2700, endMs: 4600, text: "Second" }
    ], edit, { id: "voice", offsetMs: 1000 });
    assert.deepEqual(result, [
        { startMs: 50, endMs: 550, text: "First" },
        { startMs: 1750, endMs: 3400, text: "Second" }
    ]);
});

test("transcription uploads only the selected source and resumes at the authoritative server offset", async context => {
    const id = "39dba031-2c2d-4987-91f7-7c24abb4c66d";
    const project = { manifest: { id, tracks: [{ id: "screen", kind: "screen" }, { id: "voice", kind: "voiceover" }] },
        edit: createRecordEdit(1000), revision: 1 };
    const stored = new Map(), offsets = [];
    const fragments = new Map([
        ["screen", [{ blob: new Blob([new Uint8Array(20)]) }]],
        ["voice", [{ blob: new Blob(["abc"]) }, { blob: new Blob(["defg"]) }]]
    ]);
    const store = {
        getProcessing: async () => [...stored.values()].map(item => structuredClone(item)),
        putProcessing: async (entry, expected) => {
            assert.equal(stored.get(entry.request.operation)?.request.requestId ?? null, expected);
            stored.set(entry.request.operation, structuredClone(entry));
        },
        media: async () => fragments
    };
    let remote, accepted, serverBytes = 0, interrupted = false;
    function response(job) {
        return Response.json({ ...job, uploaded: [{ id: "voice", bytes: serverBytes }] });
    }
    context.mock.method(globalThis, "fetch", async (url, options) => {
        if (url.endsWith("/configuration"))
            return Response.json({ chunkBytes: 4, maxTrackBytes: 20, maxJobBytes: 100, transcriptionEnabled: true },
                { headers: { "X-Recording-CSRF": "token" } });
        if (options.method !== "GET") assert.equal(options.headers.RequestVerificationToken, "token");
        if (options.method === "GET") return remote ? response(remote) : new Response(null, { status: 404 });
        if (url.endsWith("/jobs")) {
            accepted = JSON.parse(options.body);
            remote = { id: accepted.requestId, recordingId: id, operation: "transcribe", state: "uploading",
                expiresUtc: "2026-12-04T00:00:00Z" };
            return response(remote);
        }
        if (url.endsWith("/start")) {
            remote.state = "queued";
            return response(remote);
        }
        assert.match(url, /\/tracks\/voice\?offset=\d+$/);
        const offset = Number(url.split("offset=")[1]);
        assert.equal(offset, serverBytes);
        offsets.push(offset);
        serverBytes += options.body.size;
        if (!interrupted) {
            interrupted = true;
            throw new TypeError("response lost after server committed chunk");
        }
        return response(remote);
    });

    const first = new RecordProcessing("company", "company/user", store, () => {});
    await first.initialize();
    await first.select(id);
    await first.start("transcribe", project, { audioTrackId: "voice", language: "en" });
    assert.deepEqual(accepted.uploads, [{ id: "voice", bytes: 7 }]);
    assert.equal(first.getView().transcribe.issue, "ProcessingRetry");
    const requestId = accepted.requestId;
    first.dispose();

    const reopened = new RecordProcessing("company", "company/user", store, () => {});
    await reopened.initialize();
    await reopened.select(id);
    await reopened.resume("transcribe");
    assert.deepEqual(offsets, [0, 4]);
    assert.equal(serverBytes, 7);
    assert.equal(reopened.getView().transcribe.id, requestId);
    assert.equal(reopened.getView().transcribe.state, "queued");
    reopened.dispose();
});
