# Facebook video flow check — 2026-10-22

Scope: Virtual Company Marketing, approved content brief through video review, authoritative scanning, separate publication approval, durable upload and verification. Provider and scanner calls in the checks below are test doubles; no real Facebook post was created.

## Findings and acceptance

| ID | Severity | Finding | Result and evidence |
|---|---|---|---|
| FB-001 | P1 | The 25 MiB image rescan limit rejected videos otherwise eligible for the 128 MiB publication limit. | Fixed: MP4 rescans use a bounded 128 MiB limit; images retain 25 MiB. A composed API regression scans a video over 25 MiB, requests separate publishing approval, uploads the same bytes once and verifies delivery. |
| FB-002 | P1 | Video rescans sent a PNG filename with MP4 content. | Fixed: scanner receives `.mp4`, `video/mp4`, original checksum and exact stored bytes. Covered by the same composed regression. |
| FB-003 | P1 | Live Page workflow cannot be verified without the selected company/Page, Meta app configuration, provider authorization and authoritative Marketing scanner. | Blocked: no target company/Page was supplied; repository defaults disable Meta OAuth, delivery and Marketing scanning, and no corresponding flat API user-secret or process-environment overrides were found. Do not enable delivery or substitute fixture scanning for production scanning. |
| FB-004 | P2 | Fresh browser UAT could not start the disposable local Web host. | Unverified in browser: the host rejected its relative content-root path. The bounded health check failed; the two owned host processes were cleaned up. Component and composed API tests are the current acceptance substitute. |

## Checks actually run

- 68 backend checks passed: `MarketingVideoProductionTests`, `MarketingFacebookVideoPublisherTests`, `MarketingCreativeSafetyTests`. Includes the new larger-video path, publication approval, stale evidence, tenant isolation, rate limits, interrupted claims and uncertain provider outcomes.
- 8 `MarketingVideoPublicationTests` Web component checks passed.
- Disposable Workspace.Uat build passed with zero warnings/errors.
- Scoped `git diff --check` passed (line-ending notices only).
- Backend TRX: `artifacts/facebook-flow-20261022/facebook-flow.trx`.

No database migration, real provider write, OAuth grant, paid render or production scan was performed. Existing uncommitted work was preserved.

## Meta setup follow-up

The operator created the unpublished Meta app **Virtual Company**, ID `1126046863216701`. Added the Pages use case alongside the existing ads use case. With explicit operator approval, enabled `pages_manage_posts`; Meta shows it, `pages_show_list`, and `pages_read_engagement` as ready for testing. Registered the exact local API callback `https://localhost:7120/api/marketing/channel-oauth/callback`; Meta's validator reports it valid. Evidence: `artifacts/meta-local-callback-validated.png`.

| ID | Priority | Finding | Acceptance / status |
| --- | --- | --- | --- |
| FB-005 | P1 | Web-origin callback cannot reach the API callback in a split local deployment. | Added Web callback configuration; focused transport regression checks configured and default callback plus company context. Live round trip pending app secret and local hosts. |
| FB-006 | P1 | Facebook-only apps were forced to request Instagram scopes and discover linked Instagram accounts. | Added `Meta:IncludeInstagram=false`; focused backend checks both modes. Live provider round trip pending. |
| FB-007 | P1 | No managed test Page appeared in the account. | Opened Page creation; awaiting explicit Pages Terms approval before continuing. |

No Page grant, real post, or local secret configuration has been completed during this follow-up. The authoritative scanner remains a prerequisite for video publication.

Validation: 2 `MarketingMetaOAuthScopeTests` and 2 `MarketingOAuthCallbackTests` passed, building API and Web respectively. Existing unrelated compiler warnings remain. These are transport/provider-fixture checks, not a live Meta connection.

## Live completion requirements

### Local setup progress and final consent checkpoint

Created the public **Virtual Company Testing** Page with explicit operator approval of Pages Terms. Facebook authorization identifies its Page ID as `1369899322875689`; its public profile URL uses `61595675073505`. FB-007 is resolved. Evidence: `artifacts/meta-test-page-created.png`.

Stored and verified the Meta app secret through the existing encrypted local secret store at reference `marketing/meta/local-test-app-secret`; deleted the temporary credential input. No credential values are recorded here.

The existing local database had pending migrations, so it was left unchanged. Applied official migrations to isolated database `virtualcompany_meta_test_20261022` and started the API at HTTPS port 7120 and Web at 7125. Created company **Virtual Company Facebook Test**, ID `15010331-746d-4fa2-ba51-81ac4e49bff0`, through onboarding. Its Marketing Meta button successfully reaches real Facebook authorization with Facebook-only scopes and the configured API callback. FB-004's earlier host issue is superseded by this running local environment; FB-005/006 still need successful callback and destination discovery for live acceptance.

Selected only the existing **Virtual Company Testing** Page, excluding all future Pages. Meta's final Save review requests permission to create/manage content, read published Page content, and list the selected managed Page. Evidence: `artifacts/meta-test-page-consent.png`.

After explicit operator approval, completed the real OAuth grant on 2026-10-22. The previous browser session was unavailable, so a fresh authorization was started through the local Marketing button with the same restricted Page selection and approved permissions. The API callback returned connection `d0414507-82b7-4d67-a5e2-84986302d24e`, status `connected`, health `healthy`, and active destination `e7c5f51c-05e6-402c-ad59-8dc58b958fb1` for Page `1369899322875689`. The Marketing Channels UI independently displays the healthy Meta connection and exactly one manageable destination, **Virtual Company Testing**. FB-005 and FB-006 now have live callback/discovery acceptance. Evidence: `artifacts/meta-test-page-connected.png`.

No real post was created; delivery remains disabled and the authoritative scanner is still unconfigured. This verifies the live connection, not live publication.

Use the owning company and a designated Facebook Page. Configure the reviewed Meta app, exact HTTPS callback allowlist and protected client-secret reference through the existing operator configuration. Complete destination authorization/discovery through Marketing channels. Configure the authoritative Marketing scanner for MP4 files up to 128 MiB. Start the local renderer/API/Web or the approved hosted equivalents, review the actual current video and caption, and decide its separate publication approval. Enable delivery only after these prerequisites pass, then verify the retained provider ID until ready and published. See `docs/marketing-video-publication.md` and `docs/marketing-operations-runbook.md`.
