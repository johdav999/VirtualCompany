# Discord Support acceptance — 2026-10-22

## Product profile

ASP.NET API and Blazor Web, tenant-scoped ordinary company and restricted member.
The acceptance host uses disposable SQLite and a controlled `IDiscordSupportApi`.
Native authorization, cases, knowledge, triage, draft editing, approval, outbox
processing and delivery reconciliation remain real. SQL migration and concurrent
workers are exercised separately against a uniquely named SQL Express database.

Build the API, Web and `tests/VirtualCompany.Workspace.Uat`, then use
`scripts/start-support-discord-uat.ps1`, `-WebOnly` and `-MemberOnly` to start
recorded hidden hosts on ports 5341, 5342 and 5344. Probe health separately before
running `node scripts/support-discord-uat.cjs`. Stop only the process IDs in
`evidence/host-pids.json` when finished. No production configuration is changed.

## Scope and evidence

The reference in `docs/design/references/support-discord-reference.png` was
generated before the UI was implemented. Its invented plan upsell was omitted;
ticket channels use explicit private permissions. Settings retain the existing
shell, responsive panels and company-scoped navigation.

| Check | Evidence / current result |
| --- | --- |
| Signed interactions, stale/tampered signatures, OAuth state, admin/member and tenant isolation | `SupportDiscordTests`, 17 focused API checks including the HTTP adapter |
| Real HTTP payloads, private permissions, mention suppression, durable reply references, classified failures | `SupportDiscordHttpTests`, focused API TRX |
| Existing Support service and DI regression | 219 passing checks; `support-discord-regression.trx` |
| SQL fresh migration, upgrade with retained email history, idempotent reapplication and concurrent intake/send | Passing; `support-discord-sql.trx` |
| Typed Web client against real routes | Passing; `support-discord-wire.trx` |
| Localized component states, scoped late responses, save failure and reconciliation | 5 passing; included in Web suite |
| Full Web presentation regression | 1,248 passing; `support-discord-web-regression.trx` |
| Browser settings, draft review/queue, uncertain-post recovery, restricted member and Swedish mobile | Passed; `evidence/browser/acceptance.json` and seven screenshots; one channel and one provider post |
| EF pending-model check | No model changes since the migration; `evidence/tests/model.log` |
| Live Discord OAuth/Gateway/server delivery | External gate: deployment-managed app credentials and controlled Discord server required |

TRX files are copied to `evidence/tests` for the final record. Browser acceptance
uses explicit loopback-only fixture controls, never production routes or tokens.
The provider is controlled; screenshots do not claim live-provider acceptance.

## Issue ledger

| ID | Finding | Resolution and recheck |
| --- | --- | --- |
| DS-01 | A restarted worker could not rely on a nonce being returned in fetched history | Durable support reference in reply footer, own-bot and body validation; HTTP adapter and lost-ack tests |
| DS-02 | Background knowledge retrieval had no originating membership | Recheck installation administrator membership; native drafting and approval flow |
| DS-03 | A deletion could be ignored when an earlier remote edit timestamp was ahead of the local clock | Terminal deletion takes precedence; edit/delete integration test |
| DS-04 | A queued reply could race a durably staged customer event | Block new posts while customer inbox events are pending; focused delivery test |
| DS-05 | Full Web run found a Marketing fixture missing the existing video-package panel reads | Updated only the fixture's scoped request set; 1,248 Web checks pass |
| DS-06 | Browser driver dispatched before the UI had confirmed durable queueing | Wait for the native queued status before advancing the controlled worker |
| DS-07 | Rapid deletion before a staged create was applied, and ignored admin posts could block catchup | Handle changes against the durable inbox and advance poll cursors for ignored messages; integration test |

No external credential was fabricated. The live Discord gate remains explicit.

Final API, Web and acceptance-host builds passed with zero warnings and errors.
All three recorded acceptance hosts were stopped. `evidence/manifest.json`
retains source and binary hashes; the acceptance host's Support binary matches
the final module build. Screenshots were inspected at desktop and mobile sizes;
the final browser run recorded no application errors.
