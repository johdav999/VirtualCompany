import test from "node:test";
import assert from "node:assert/strict";
import { createRecordEdit, importRecording, validateManifest } from "../../../src/VirtualCompany.Web/wwwroot/js/marketing-record-store.js";
import { cutSegments, mediaBlob, moveTimeline, outputPosition } from "../../../src/VirtualCompany.Web/wwwroot/js/marketing-record-playback.js";

const manifest = {
    schemaVersion: 1, id: "17cd0261-a4bc-4ad2-a4c2-025f6e199702", title: "Product demo",
    captureMode: "windows", startedUtc: "2026-12-03T16:24:25Z", durationMs: 12000, state: "partial",
    tracks: [
        { id: "screen", kind: "screen", name: "App", fileName: "screen.mp4", contentType: "video/mp4", offsetMs: 125, durationMs: 11875 },
        { id: "appAudio", kind: "appAudio", name: "App audio", fileName: "app-audio.wav", contentType: "audio/wav", offsetMs: 40, durationMs: 11950 }
    ],
    markers: [{ atMs: 7000, label: "Ending" }, { atMs: 1200, label: "Introduction" }]
};

test("native manifests retain independent streams, offsets and sorted markers", () => {
    const parsed = validateManifest(manifest);
    assert.deepEqual(parsed.tracks, manifest.tracks);
    assert.equal(parsed.state, "partial");
    assert.deepEqual(parsed.markers.map(marker => marker.atMs), [1200, 7000]);
});

test("invalid paths and duplicate track files are rejected", () => {
    for (const invalid of ["../screen.mp4", "C:\\screen.mp4", "nested/screen.mp4", "../..", "screen.mp4\n"]) {
        const draft = structuredClone(manifest);
        draft.tracks[0].fileName = invalid;
        assert.throws(() => validateManifest(draft), { recordCode: "InvalidManifest" });
    }
    const draft = structuredClone(manifest);
    draft.tracks[1].fileName = "SCREEN.MP4";
    assert.throws(() => validateManifest(draft), { recordCode: "InvalidManifest" });
});

test("folder import requires both originals and a retry preserves prior edits", async () => {
    function file(contents, name, directory = "take") {
        const file = new File([contents], name);
        Object.defineProperty(file, "webkitRelativePath", { value: directory + "/" + name });
        return file;
    }

    const manifestFile = file(JSON.stringify(manifest), "manifest.json");
    const screen = file("video", "screen.mp4");
    const audio = file("audio", "app-audio.wav");
    let saved;
    const store = {
        get: async () => saved,
        write: async (project, revision, tracks) => {
            assert.equal(revision, null);
            assert.deepEqual(tracks.map(track => [track.track, track.blob.type]), [["screen", "video/mp4"], ["appAudio", "audio/wav"]]);
            saved = project;
        }
    };
    await assert.rejects(importRecording([manifestFile, screen, file("wrong", "app-audio.wav", "unrelated")], store),
        { recordCode: "MissingMedia" });
    assert.equal(saved, undefined);
    await importRecording([manifestFile, screen, audio], store);
    saved.edit.format = "portrait";
    assert.equal((await importRecording([manifestFile, screen, audio], store)).edit.format, "portrait");
});

test("sequential output time maps to non-contiguous source segments", () => {
    const edit = createRecordEdit(12000);
    edit.inMs = 1000;
    edit.outMs = 10000;
    edit.cuts = [{ startMs: 0, endMs: 3000 }, { startMs: 8000, endMs: 11000 }];
    const cuts = cutSegments(edit);
    assert.deepEqual(cuts, [{ startMs: 1000, endMs: 3000 }, { startMs: 8000, endMs: 10000 }]);
    assert.deepEqual(moveTimeline(cuts, 1999), { atMs: 2999, index: 0, total: 4000 });
    assert.deepEqual(moveTimeline(cuts, 2000), { atMs: 8000, index: 1, total: 4000 });
    assert.equal(outputPosition(cuts, 8500), 2500);
    assert.equal(outputPosition(cuts, 4000), 2000);
});

test("the proposed edit order can differ from recording order", () => {
    const edit = createRecordEdit(10000);
    edit.cuts = [{ startMs: 6500, endMs: 8000 }, { startMs: 500, endMs: 3000 }];
    const cuts = cutSegments(edit);
    assert.equal(moveTimeline(cuts, 1500).atMs, 500);
    assert.equal(outputPosition(cuts, 1000), 2000);
    assert.equal(outputPosition(cuts, 7000), 500);
});

test("streaming browser WebM gets a seek duration without changing media bytes", async () => {
    const header = [0x1a, 0x45, 0xdf, 0xa3, 0x80];
    const segment = [0x18, 0x53, 0x80, 0x67, 0xff];
    const info = [0x15, 0x49, 0xa9, 0x66, 0x87, 0x2a, 0xd7, 0xb1, 0x83, 0x0f, 0x42, 0x40];
    const frames = [0x1f, 0x43, 0xb6, 0x75, 0x84, 0x01, 0x02, 0x03, 0x04];
    const original = Uint8Array.from([...header, ...segment, ...info, ...frames]);
    const expectedSize = original.length + 11;
    const blob = new Blob([original], { type: "video/webm" });
    const patched = await mediaBlob([{ blob }], { contentType: "video/webm", durationMs: 1250 }, true);
    const bytes = new Uint8Array(await patched.arrayBuffer());
    assert.equal(bytes.length, expectedSize);
    assert.equal(bytes[14], 0x92);
    assert.equal(new DataView(bytes.buffer).getFloat64(25), 1250);
    assert.deepEqual([...bytes.slice(-frames.length)], frames);
    assert.equal((await mediaBlob([{ blob }], { contentType: "video/webm", durationMs: 1250 }, false)).size, original.length);
});
