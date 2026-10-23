# Marketing video milestone 2 — Windows acceptance

Date: 2026-10-17. Product: VC Marketing Content, Blazor web, company owner with Marketing responsibility. Profile: disposable composed API (`VideoProductionUatHost`), SQLite company fixture/test storage, actual independent Windows VideoAIAgent renderer at port 4318. Shared approval behavior was exercised with a disposable test reviewer; no customer's creative approval is claimed. SQL Server schema/backfill invariants were exercised separately against disposable local SQL Express databases.

## Verified flows

| Flow | Steps and observed result | Evidence |
| --- | --- | --- |
| M2-01 Revision | Generate original, Request changes, enter feedback and revised headline/CTA, create replacement; both distinct jobs/assets remain | `versions-before-approval.json`, two MP4/probe files |
| M2-02 Comparison | Reload, compare previous/latest with independent players; both decode as 720×1280, 30fps, 12 seconds | Browser media state `readyState=4`, playback and desktop screenshot |
| M2-03 Approval | Open exact-version review, require picture/sound checkbox, approve version two with fixture reviewer; reload retains version-specific approval | `versions-approved.json`, `shared-approval.json`, desktop capture |
| M2-04 Stale evidence | Change input, QA, brief or stored media after opening a review; old token cannot approve; altered bytes invalidate an already approved version | Composed API regression tests |
| M2-05 Isolation | Another authorized company cannot revise, review or approve the source record; missing confirmation is rejected | Composed API regression tests |
| M2-06 Approval replacement | Approve a version, request its successor; historical sign-off retained, effective approval superseded, child unapproved | Composed API regression test |
| M2-07 Mobile | At 390×844 the comparison stacks into a 215px single column with both players inside it | `comparison-mobile.jpg`, clientWidth=scrollWidth=215 |

Version one: H.264/AAC, 720×1280, 30fps, 12.000 seconds, 577842 bytes; SHA-256 `1a35d378588f9c9b453e1c889403362b5d52adadd9ff6e8ab01a55f16f50ab6d`.

Version two: H.264/AAC, 720×1280, 30fps, 12.000 seconds, 576324 bytes; SHA-256 `c9f000adf096ae9da66e6bf2ff5d1e375aa81267455878cbc00a1c29e969334e`.

Local evidence is under the adjacent VideoAIAgent repository's ignored `data/vc-m2/`: `version-1.mp4`, `version-2.mp4`, their `*-ffprobe.json`, `versions-approved.json`, `shared-approval.json`, `approved-comparison-desktop.jpg`, `approved-version-comparison.jpg`, `comparison-mobile.jpg`, `api-tests.log`, `web-tests.log`, `sql-tests.log`, `model-check.log`, `node-check.log`, `node-tests.log`.

## UAT issue ledger

| ID | Severity | Issue | Repair and regression | Status |
| --- | --- | --- | --- | --- |
| VIDEO-M2-001 | P1 | Parent refresh briefly passed the old approval ID and dismissed the new confirmation panel | Preserve confirmation while the parent read model catches up; continue invalidating it on changed media/latest/approval state; regression simulates parent old-model rerender, repeated live flow passed | Verified |
| VIDEO-M2-002 | P2 | An unapproved historical version was labelled as though it had a previous approval | Distinguish previous version from superseded historical sign-off | Verified |

Validation passed: 25 composed backend/approval-handler checks, 11 Web/Marketing checks, 2 real SQL Server migration/claim/backfill scenarios, API/Web builds and EF no-pending-model check. VideoAIAgent's syntax/provenance/version check and all 39 tests passed. Its renderer source was unchanged; real Windows rendering validates the companion client's explicit template edits.

The new migration was not applied to a customer's existing database. Production rollout still requires the normal migration and API/Web restart. Paid AI revision/narration, Azure, remote connectivity, full scene editing and publishing were not exercised or added. Test reviewer sign-offs verify workflow behavior and do not replace human creative review of a customer film.
