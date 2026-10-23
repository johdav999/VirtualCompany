# Marketing video milestone 3 acceptance

Date: 2026-10-17. Scope: approved video to Facebook Page publication through the shared Marketing approval and durable channel worker. Product profile: isolated Workspace.Uat API 5398, Web 5399, real independent Windows renderer 4318; disposable SQLite companies, fixture document storage, explicit fixture scanner/publisher. No live social post or customer creative approval was performed.

## Verified flows

| ID | Flow | Evidence | Result |
|---|---|---|---|
| M3-01 | Approved brief v3 to a real video, exact creative approval, publishing panel | video-state.json, render-evidence.json, video-ffprobe.json | Passed |
| M3-02 | Pending safety scan disables publication; fixture scan enables it | Browser form state and publishing-approval-request.jpg; API rejection tests | Passed with fixture scanner |
| M3-03 | Caption and discovered destination create separate publishing approval; no pre-approval upload | publishing-approval-request.jpg; exact-byte composed API test | Passed |
| M3-04 | Canonical Work approval shows Marketing title, caption, destination, time, SHA and source link | canonical-publishing-approval.jpg; formatter regression tests | Passed |
| M3-05 | Shared decision, Check approval, background upload, provider verification, reload retaining one attempt and provider ID/link | publication-state.json, publishing-completed-desktop.jpg, publishing-completed-viewport.jpg | Passed with fixture publisher |
| M3-06 | Changed bytes/revision/failed scan stop dispatch; company isolation; future schedule; rate-limit backoff; no ambiguous replay; abandoned upload recovery | api-tests.log | Passed |
| M3-07 | Desktop and 390px mobile layout | publishing-completed-desktop.jpg, publishing-mobile.jpg | Passed; mobile publication width and scroll width both 213px, one 181px form column |
| M3-08 | Actual Facebook Page post with valid permissions and authoritative scanner | Awaiting designated Page, provider authorization and explicit posting permission | Pending live acceptance |

## Issue ledger

| ID | Severity | Observed / expected | Fix and regression |
|---|---|---|---|
| VIDEO-M3-001 | P1 | Background worker called the interactive approval reader and failed without a signed-in member; expected system delivery from the persisted shared approval result | Company-scoped durable approval query; composed dispatch tests pass |
| VIDEO-M3-002 | P1 | Canonical publication approval was titled Payment requires approval; expected a clear Marketing publication decision | Capability-specific approval presentation; two formatter cases plus browser replay verified |
| VIDEO-M3-003 | P2 | Inherited Marketing flex rule split brief text and video into narrow columns; expected full-width review/form | Specific scoped block rule for the brief content and specific grid rule; browser replay verified |
| VIDEO-M3-004 | P2 | Mobile date field forced 4px overflow; expected one fitting column | minmax(0,1fr) and min-width:0; width/scroll equality verified at390px |

Evidence lives under the adjacent VideoAIAgent ignored `data/vc-m3/` folder. The MP4 SHA-256 is `1a35d378588f9c9b453e1c889403362b5d52adadd9ff6e8ab01a55f16f50ab6d`, 577842 bytes, H.264/AAC, 720x1280, 30fps, 12 seconds. Render technical acceptance does not establish human creative approval or ship readiness. Fixture provider ID `fixture-video-123` represents no real post.

Validation: 50 composed API/approval/safety/provider tests, 30 focused Web tests, Node check and39 Node tests passed. API compilation passed through the composed tests; final Web build passed with zero warnings/errors. No schema changes were introduced in this milestone. Scoped diff whitespace checks passed. Isolated hosts are stopped after verification; the user's original renderer is left untouched.
