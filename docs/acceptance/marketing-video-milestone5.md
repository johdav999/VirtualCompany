# Milestone 5: local campaign video packages

Verified 18 October 2026 on native Windows. VideoAIAgent remains an independent loopback renderer; Virtual Company owns package membership, frozen briefs, approvals and export history. No Facebook Page was created, no post was made, and no Azure or paid provider was used for production or acceptance. The generated design reference is a UI planning artifact, not campaign media.

## Implemented

Marketing → Content now offers **Create three-format package**, independent format review/revision, and **Export approved formats**. Package creation atomically groups three local template families and is idempotent for the same brief version, frozen input and duration. Source brief, post text and immutable export manifests are retained.

The ZIP contains only explicitly selected current approved versions. Checks cover tenant, membership, source brief version, actual video checksum, approval evidence, format and source-bound thumbnail. The service rechecks approval identity before recording an export. Download checks current eligibility and the archive checksum again. History remains visible after supersession; already downloaded files cannot be recalled. Internal creative export does not authorize publication or safety approval.

Schema: `20261018122344_AddMarketingVideoPackages`, composite same-company foreign keys and unique package input identity; no existing media rewrite or inferred approval. Apply using the normal migration procedure before enabling the rebuilt UI/API.

## Product profile and flows

- Local renderer: `node src/api/main.mjs`, isolated port 4318 and `VIDEO_DATA_DIR` under ignored `VideoAIAgent/data/vc-m5/service`.
- Disposable composed API: existing `VIDEO_PRODUCTION_UAT=1` host on 5398, real HTTP rendering, paid AI disabled, `VIDEO_PUBLICATION_UAT=0`, no retained-media fixture.
- Web: rebuilt Development host on 5399, disposable `video-owner` account and Prosa company `71717171-7171-7171-7171-717171717171`; SQLite is the browser fixture only. SQL Server schema validation ran separately against disposable local SQL Express databases.
- Browser: Marketing → Content → create package → preview all formats → approve portrait only → export/download partial ZIP → independently approve square/landscape → export full ZIP → reload. Mobile breakpoint 390×844 stacks cards with no document overflow; viewport reset afterwards.
- One additional portrait revision was exercised in the first disposable company, retaining the other format families. Final full ZIP uses the fresh final-build company and three version-one renders.

## Evidence

Ignored evidence is retained under `C:\Users\Johan\source\repos\VideoAIAgent\data\vc-m5`:

| Artifact | Verified result |
|---|---|
| `portrait.mp4`, `square.mp4`, `landscape.mp4`, matching `.probe.json` | 720×1280 / 1080×1080 / 1280×720, 30 fps, 12 s, H.264 and AAC; browser playback without media errors |
| `portrait.jpg`, `square.jpg`, `landscape.jpg`, matching probes | Real source-bound JPEG frames; aspect preserved, longest edge ≤640 px |
| `portrait-only.zip` | Exactly one approved MP4 and thumbnail plus brief, post text and manifest; SHA-256 `30b0d8556333baac25f517102bd21b2eb281301dd36d7e0626045d8df063c83d` |
| `campaign-package.zip` | Three approved MP4/JPEG pairs plus the three metadata files; SHA-256 `8e4ba33bb2ae407b6312ca6a6cd9ed1adcebaf059f716670497b9f523b239ba1` |
| `zip-evidence.json`, `final-package-approved.json` | ZIP membership and hashes match manifest; three approvals and two exports retained |
| `package-approved-full.png`, `package-approved.png`, `package-mobile.png` | Real rebuilt browser UI, approved package/export history and mobile layout |

MP4 SHA-256: portrait `b5fe6662269d6ab345800b5037df2a741faaecf9ae6d37e0f79a1fc6232baaa1`; square `1eaadd055ecda94a0d8d09ec0e44ccfe93290f4604a30182d165ae13292ff597`; landscape `e90b08f58ddc82766d9976afdf37ba6fc971afd213b1d3c9788ba947d7cd8a4e`.

## Checks

- VideoAIAgent `npm.cmd run check`: passed; `npm.cmd test`: 40/40.
- VC API build and Web build: passed, existing repository warnings remain.
- `dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-restore --filter FullyQualifiedName~MarketingVideoProductionTests`: final 45/45. Includes package idempotency, partial ZIP membership, unapproved/duplicate/wrong-checksum rejection, tenant isolation, superseded download rejection, corrupt thumbnail/archive, and retained history. Earlier audit-reference failures were corrected and these tests rerun successfully.
- `dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --no-restore --filter FullyQualifiedName~MarketingVideo`: 13/13, including approved-only selections and absence of package publication controls.
- Three categorized video SQL Server tests passed on local SQL Express: migration upgrade/preservation, unique worker identity/claim, package foreign keys/history and clean model snapshot. This was the SQL portion of the earlier 48-case run; its three API audit failures were subsequently fixed and covered by the final 45-case API run. No unchanged SQL schema was rerun unnecessarily.
- Final UAT host rebuild: zero errors. Inspection of both ZIPs checks exact entry sets, all file hashes, approval metadata, dimensions, duration, codecs and thumbnails.

## UAT issue ledger

| ID | Severity | Finding | Repair and verification |
|---|---|---|---|
| M5-01 | P2 | Broad Marketing div rules compressed card gaps/actions | Component selectors now preserve 16 px spacing and flex actions; computed browser styles, desktop/mobile captures verified |
| M5-02 | P3 | Brief version rendered as literal Razor text | Explicit interpolation; component assertion and browser verified |
| M5-03 | P1 | Export audit reference exceeded the audit system's 64-character source limit | Reference uses immutable export ID; full checksum remains in manifest/export record; final API tests and real ZIP export verified |

All reviewer decisions are disposable fixture workflow tests, not the user's human creative approval. This acceptance does not establish production deployment, remote renderer connectivity, authoritative safety scanning, social publication or Azure readiness. Only the task-owned local acceptance processes are stopped after evidence capture; existing user services and unrelated changes are preserved.

Final outage check: a stopped/unreachable local renderer or thumbnail timeout produces an actionable conflict response without recording a successful export; covered alongside corrupt-thumbnail/archive checks. Final failure-path hardening does not alter successful media/export bytes.
