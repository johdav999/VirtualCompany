# Local video publication reliability

Implemented 2026-10-18. This extends the existing durable Marketing channel queue. Local acceptance uses disposable companies, a retained real MP4, and fixture scanner/publisher adapters. It does not create a Facebook Page or send a social post.

## Recovery behavior

| Situation | Persisted behavior | Operator action |
|---|---|---|
| Scheduled, not yet due | Queued, original UTC schedule retained | Wait or cancel before upload |
| Cancelled before upload | Cancelled across worker scopes; never uploaded | Retain history |
| Expired/unavailable connection before upload | Failed with connection reason; no provider ID | Repair connection, then Resume after reconnecting |
| Explicit upload authorization rejection | Failed; connection requires reauthorization | Reconnect, then resume the same request if attempt budget remains |
| Verification credential expires after upload | Provider ID retained; pending verification reason saved | Reconnect and verify; upload is never repeated |
| Explicit rate-limit rejection | Retry scheduled with 60/120/240/480/960/1920/3600-second bounded backoff | Wait or cancel before next upload attempt |
| Attempt limit reached | Failed with retry_limit_reached | Investigate the provider limit; no automatic or connection-resume replay |
| Timeout, lost response, malformed success, server outage after write | Ambiguous; no automatic resend | Verify a retained ID; without an ID, inspect provider account and retain request for investigation |
| Worker abandoned an uploading claim | Dispatching for recovery window, then ambiguous after 15 minutes | Investigate; never replay an abandoned upload blindly |
| Provider still processing or unavailable during verification | Original ID and reason retained; attempt count unchanged | Verify later; no upload retry |
| Video, brief, approval or safety evidence changes | Blocked at resume or dispatch | Review the current version and publication intent |

Resume is `POST /api/marketing/video-publications/{actionId}/resume`, protected by company manager authorization and Marketing responsibility. It permits only a video that failed before delivery due to connection/authentication, with no provider reference, current publishing approval, current unchanged video/brief/safety, a healthy connection/destination and remaining attempts. It preserves request identity, approval, schedule and cumulative attempts, records an audit event, and queues background execution. Duplicate resume of an already queued request is idempotent. It never resumes uncertain or previously accepted uploads.

Backoff eligibility is applied before the batch limit so a waiting request cannot starve due work. Pending verification updates its reason and timestamp without incrementing upload attempts; this also rotates batches fairly. Refused cancellation returns a readable HTTP409 conflict, rather than a server error. A read or refresh never uploads anything.

## Reproducible local fault scenarios

Use the existing `tests/VirtualCompany.Workspace.Uat` profile with `VIDEO_PRODUCTION_UAT=1` and `VIDEO_PUBLICATION_UAT=1`. Set `VIDEO_RETAINED_UAT_MP4` to an existing acceptance MP4 to replay its actual bytes without requesting a fresh render. The profile reports realRendering=false and retainedMediaFixture=true in this mode. Normal rendering remains available when that variable is absent.

Set `VIDEO_PUBLICATION_SCENARIO_FILE` to a local text file. Supported contents are `success`, `authorization_expired`, `verification_expired`, `rate_limit`, `unknown`, or `processing`. Changing the file changes only the disposable publisher's next outcome. No production registration reads it. The host exposes `POST /_uat/video/repair-connection` only for this fixture profile and loopback callers, repairing the fixed disposable company's fixture connection without contacting Meta. Normal API hosts expose no such control.

Replay flow: create/review the fixture video, rescan with the labelled fixture scanner, request and decide publishing approval, then Check approval. Under authorization_expired it stops with a reconnect explanation. Change scenario to success, call the local fixture repair endpoint, and use Resume after reconnecting. Exactly one successful simulated publication follows, retaining both the original request and failed attempt. Under unknown it shows investigation guidance with no resume or automatic verification button when no ID exists.

## Acceptance limits

Composed tests save an abandoned claim, dispose its DbContext, and run newly scoped workers before and after the recovery window. This proves persistence-based recovery and no replay; it is not a hard-kill/restart test of an entire production host. SQLite covers these provider-compatible workflow behaviors; no schema migration is introduced. Live Meta behavior, real credential renewal, a production safety scanner and Azure restart behavior remain outside local acceptance.

Evidence and issue ledger: [milestone 4 acceptance](acceptance/marketing-video-milestone4.md).
