# Marketing video milestone 1 — local Windows acceptance

Date: 2026-10-17. Role: fixture company owner with Marketing responsibility. Browser: in-app Chromium, default desktop viewport and 390×844 responsive check. API: real composed VC test host, disposable SQLite company records and test document storage; VideoAIAgent: real native Windows renderer on 127.0.0.1:4318. SQL Server invariants were exercised independently on local SQL Express in an isolated disposable database.

## Flows and evidence

| Flow | Steps and observed result | Result |
| --- | --- | --- |
| VIDEO-001 Create and recover | Open Marketing Content, create 12-second portrait template; reload during generation; same persisted job remained with measured progress | Verified |
| VIDEO-002 Review real output | Native worker produced H.264/AAC 720×1280 at 30 fps for 12.000 seconds; VC imported draft and played it in-page (`paused=false`, currentTime advanced, readyState=4) | Verified |
| VIDEO-003 Duplicate | Create again with the same brief/options; one existing production and one external render remained | Verified |
| VIDEO-004 Cancel | Submit 20-second landscape production, observe preparing, Cancel; UI and service reached cancelled, without importing an output asset | Verified |
| VIDEO-005 Company isolation | Authorized owner in another company could not list, retrieve, cancel or submit against the source company's brief/job | Verified by composed API tests |
| VIDEO-006 Responsive | At width 390px the video card had client/scroll width 247px, with the player inside it; no card overflow | Verified |

Output checksum: `1a35d378588f9c9b453e1c889403362b5d52adadd9ff6e8ab01a55f16f50ab6d`; 577842 bytes. Renderer acceptance and downloaded VC bytes matched. ffprobe retained in adjacent VideoAIAgent `data/vc-integration/ffprobe.json`.

Local evidence in adjacent VideoAIAgent's ignored `data/vc-integration/`: `marketing-video-acceptance.jpg`, `marketing-video-mobile.jpg`, `vc-prosa.mp4`, `real-vc-job.json`, `final-vc-jobs.json`, `api-sql-tests.log`, `web-tests.log`, `model-check.log`, `node-check.log` and `node-tests.log`. The screenshot reference and prompt are committed source artifacts under `docs/design/references/`; generated video and UAT captures remain outside Git.

## Issue ledger

| ID | Severity | Issue | Repair and regression evidence | Status |
| --- | --- | --- | --- | --- |
| VIDEO-UAT-001 | P1 | Existing Marketing article flex rules compressed the new production card/player | Specific component layout rule and div-based job rows; desktop and narrow browser captures | Verified |
| VIDEO-UAT-002 | P2 | Razor displayed the brief-version expression literally | Explicit Razor expression; browser shows brief v1 | Verified |
| VIDEO-UAT-003 | P1 | Cancellation after a lost submission response could leave an external job running | Durable submitting state, idempotent reconciliation, cancellation concurrency check; backend regression | Verified |

Checks: 11 focused backend scenarios + 1 real SQL Server migration/unique-key/atomic-claim/model-consistency scenario; 18 Web/Marketing regression checks; API/Web builds; EF pending-model check; 39 VideoAIAgent tests and syntax/provenance/version checks all passed.

No production company database was migrated by this acceptance. Paid AI/narration, full host/process restart with VC's production SQL database, Azure, scene editing and publication were not exercised. Expired-lease recovery is implemented; local job-service restart behavior retains its existing separate Windows acceptance. Human creative approval is not inferred from these tests.
