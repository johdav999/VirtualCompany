# Local publishing reliability acceptance

Date: 2026-10-18. Scope: local video publication recovery, no external publishing. Product: Virtual Company Marketing, Blazor Web, company owner with Marketing responsibility. Profile: Workspace.Uat API5398/Web5399, disposable SQLite companies and storage, retained 12-second acceptance MP4, fixture-only scanner/publisher. `realRendering=false`, `retainedMediaFixture=true`; no fresh render or real Facebook acceptance is claimed.

## Acceptance cases

| ID | Case | Evidence | Result |
|---|---|---|---|
| M4-01 | Pre-upload credential rejection persists failed request and presents Repair connection / Resume after reconnecting | expired-connection.jpg; backend and component tests | Verified |
| M4-02 | Fixture connection repair and explicit resume keep the same action/approval, original schedule and attempts | recovered-publication.json, recovered-publication.jpg | Verified; two attempts, one successful simulated upload |
| M4-03 | Missing response/ID persists ambiguous outcome across reload and never offers resume or automatic verification without ID | uncertain-outcome.jpg, final-publications.json | Verified; attempt count remains1 |
| M4-04 | Cancellation before submission/upload persists across fresh worker scopes | API tests for awaiting approval and future scheduled request | Verified |
| M4-05 | Cancellation after uncertain upload returns informative HTTP409 and preserves outcome | API timeout/outage tests | Verified |
| M4-06 | Rate limits delay attempts, enforce maximum and do not starve other due requests | API backoff/batch/attempt-limit tests | Verified |
| M4-07 | Accepted video with expired verification credential retains provider ID and is never uploaded again | API verification credential test | Verified |
| M4-08 | Newly scoped worker leaves a recent persisted claim alone and marks an abandoned claim ambiguous after15 minutes | API persisted-claim test | Verified substitute; not a hard-kill/restart test of a whole production host |
| M4-09 | Company isolation and changed-media rejection on resume | API foreign-company and stale-media tests | Verified |

Evidence folder: adjacent VideoAIAgent ignored `data/vc-m4/`. The reused MP4 SHA-256 remains `1a35d378588f9c9b453e1c889403362b5d52adadd9ff6e8ab01a55f16f50ab6d`. Fixture reviewer decisions and scan results do not establish customer creative approval or security acceptance.

## Issue ledger

| ID | Severity | Finding | Repair / verification |
|---|---|---|---|
| VIDEO-M4-001 | P1 | Verification could discard credential-expiry context or turn an accepted upload into a failed request | Retain provider ID and pending reason; mark connection health; composed test proves no second upload |
| VIDEO-M4-002 | P1 | Connection failure had no safe recovery command | Narrow resume command rechecks owning evidence and approval, preserves attempts and queues the same request; API and browser verified |
| VIDEO-M4-003 | P1 | Refusing cancellation of an uncertain upload returned HTTP500 | Controller maps owning state refusal to readable HTTP409; original timeout/outage checks rerun and passed |
| VIDEO-M4-004 | P2 | Backoff filtering after Take(batchSize) could starve due work | Filter due retry timestamps before batch limit; one-item batch regression test passes |
| VIDEO-M4-005 | P2 | No-ID uncertainty exposed an unusable Verify button and vague operator guidance | Hide no-ID verification/resume controls and show investigation instructions; browser reload and component cases verified |

Validation: 50 focused composed backend/provider checks and12 video Web checks passed. API compilation passed through composed tests; Web compilation passed through component tests; isolated Workspace.Uat build passed. No schema fields or migration were added. Scoped whitespace diff checks passed. No real Facebook Page, post, OAuth grant, paid media request or production scanner call was made. Isolated hosts are stopped after acceptance.

Reproduction and recovery guide: [marketing-video-recovery.md](../marketing-video-recovery.md).
