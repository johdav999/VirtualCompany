# R2-P08 — supported in-place baseline reset

Date: 2026-10-14. Backend reset and the existing history view's retirement handling are implemented. P11 owns the preview/confirmation/progress screen and confirmed browser reset acceptance; P12 owns integrated release acceptance. No shared company was reset for verification.

Current implementation revalidated against the P07-integrated workspace: **97 distinct checks passed**. The current evidence and additional mailbox/persistence protections are documented below; the original delivery evidence is retained separately.

## Supported scope

An active owner of a persistent test company can reset a completed `fictional-services/1` or `fictional-workshop/1` baseline, including completed additional population history. The selected baseline's immutable version/hash and original seed, size, business dates and currency are pinned. Restoration removes the proven synthetic Finance setup, master data, unpaid draft invoices/bills, independent fixture cash transactions/balances and unmodified product-catalogue application records. It then executes the ordinary P02 population services in the next generation. Original catalogue bytes remain at their original generation-qualified storage keys as retained evidence; the retired document row cannot be read as an existing application document.

Owner/memberships, company settings, agents and supported configuration, prior runs/steps/record provenance, audit and external history survive. The settings snapshot is restored after ordinary population refreshes its fixture metadata. Existing schedules remain paused, with their occurrence history and reset identity preserved. Old pending population instructions are marked discarded with the reset ID; their payloads and delivery evidence remain.

Manual/unowned Finance or document records, modified catalogue bytes, incomplete population, issued/posted/paid financial records, locked periods, attested statutory identities, unresolved provider outcomes, active execution/inbox/outbox claims, supplier-ingestion dependencies, accounting bindings/connections/history and other unsupported populated entities block before fencing/deletion. A native bank account still references the source Finance ledger, so that configuration requires a fresh company; the P04 participant's adapter-history retirement capability does not establish safe deletion of its ledger dependencies. No accounting-integrity constraint is disabled. Ordinary companies, legacy demos and foreign/non-owner access are refused.

Finance, Mailbox and Operations own their reset participants. The coordinator consumes delivered lane participants by their registered keys, including P07 when registered, and requires the baseline, document, mailbox, template and schedule participants. Additional coverage uses the new Application `ITestCompanyResetScopeContributor`; P01's participant interface and wire DTO are unchanged. Unknown company-owned EF dependencies fail closed. On SQL Server, read-only catalog inspection also detects company-owned rows in tables absent from the EF model. Legacy model-only tables that never existed in the migration-created database cannot contain dependencies and are explicitly described as absent; managed participant tables remain mandatory. No schema repair DDL runs in production queries.

## Mailbox isolation

Mailbox connections, credentials, cursors, UID validity and provider messages are preserved. Quiescence records a permanent company/connection/source-generation/reset/cutoff barrier in `test_company_mailbox_reset_barriers`. Existing connection IDs cannot acquire read leases or pass receiving-mailbox scan isolation again. Reconnecting, adding an alias sharing the OAuth account or reusing the same physical IMAP/mailbox identity does not bypass the barrier, including across companies. This supported scope deliberately requires a new isolated physical receiving mailbox for future ingestion. It never rewinds a cursor or deletes provider messages. Existing ingestion/business history is unsupported and offers the fresh-company/connection alternative before deletion.

P01's persisted active/unresolved inbox/send/generation/workflow attempts and claimed outbox work block confirmation. Actual scans still execute through that boundary. All EF business writes, including ordinary manual writers, join the same SQL generation lock and consult the server-written reset exclusion marker. The relational profile remains the generation/fence authority; the marker in the existing settings column permits generation-zero legacy SQL seed compatibility. The marker and relational fence commit atomically. Restoration admission additionally requires the matching server-only reset context. There is no public fence or generation-advance API.

Retired mailbox rows are now protected from deletion and changes to their physical identity: company/provider, email address, provider mailbox ID, OAuth account link, IMAP host and authenticated username. Alias detection depends on those retained values; allowing their removal or replacement would let a new connection escape the quarantine. Status, display name, cursor updates and credential erasure remain ordinary supported operations. A refused identity change returns the existing HTTP 409 policy mapping with `test_company_mailbox_identity_retired`; use a new isolated physical receiving mailbox. Read admission also checks the permanent company/connection barrier directly before resolving a mailbox row.

The DbContext's synchronous and asynchronous save methods, including both `acceptAllChangesOnSuccess` overloads, all route through the same generation/reset/persistence guards. Previously the Boolean overloads inherited EF's implementation and could bypass the reset exclusion check. The existing save pipeline and EF's acceptance flag are preserved.

## P11 contracts

All routes are authenticated, require company context and recheck active owner access in Application/Operations:

| Method and suffix below `/api/test-companies/{companyId}` | Contract and behavior |
|---|---|
| `GET /reset-preview` | Pure `TestCompanyResetPreviewDto`; no preview row or business/audit mutation |
| `POST /reset-previews` | Saves an owner-specific version-1 snapshot under the generation lock; returns `PreviewId`, fingerprint and 15-minute expiry |
| `POST /resets` | `ConfirmTestCompanyResetRequest(PreviewId, Fingerprint, ConfirmDestructive)`; explicit `true`, initiating owner, current unexpired fingerprint and full eligibility required |
| `GET /resets/{resetId}` | Pure `TestCompanyResetProgressDto`; state, source/target generations, committed stages and actionable recovery diagnostics |
| `GET /resets` | Pure list of the latest 50 company resets; discovers interrupted operations after a lost confirmation response or page reload |
| `POST /resets/{resetId}/recover` | The initiating owner resumes the same persisted reset; no new preview, operation or baseline is created |

Preview includes immutable baseline identity, per-participant managed/preserved records and blockers, and `FreshAlternative` pointing to the existing fresh-company API. P11 should present readable summaries/counts and translated errors, rather than storage keys as product copy. Confirmation is idempotent for the same preview/fingerprint, including after expiry once its reset exists. Changed owner/settings/records/participant fingerprints or SQL company-table metadata invalidate an unused preview. Errors use 409 with `code`, unavailable progress uses 404, and unauthorized access uses 403. Interrupted work returns explicit `recovery_required` progress while retaining exclusion.

Population `TestCompanyRunRecordDto` adds compatible `Available` (default true) and `RetiredByResetId` fields. Retained source-generation Finance links become unavailable after stage 2, and document links after stage 3. IDs/types/purposes and prior provenance are unchanged. The existing history component disables those links and displays a localized retirement label. Detailed deleted business/document reads return not found. This is a small compatibility correction, not the P11 reset UI.

## Stages and recovery runbook

Confirmation atomically stores `TestCompanyResetOperation`, a target-generation reset provenance run, source fence, settings exclusion marker and owner-confirmation audit. A SQL session driver lock (plus local serialization) prevents competing recovery drivers; transaction-level generation locks and unique company/source-generation and company/preview indexes enforce durable identity.

| Committed stage | Meaning |
|---|---|
| 0 | Confirmation and fence persisted; no managed data removed |
| 1 | Owning participants quiesced, mailbox read barriers committed, schedules paused, eligible pending instructions discarded |
| 2 | Proven Finance baseline removed under intact constraints; original participant fingerprint checked again |
| 3 | Proven catalogue document rows retired; original bytes retained; managed-data removal provenance complete |
| 4 | Generation advances exactly once into `restoring`; exclusion stays held |
| 5 | P02 ordinary population completed with stable key `reset-populate:{resetId:N}`; restoration provenance complete |
| 6 | Restoration leases drained, reset completed, original settings restored and exclusion released; old schedules/mailbox reads remain retired |

Each local destructive stage and its checkpoint commit together. Template restoration has its own ordinary durable run/steps; interruption before its coordinator checkpoint reuses that same idempotent run. No timeout establishes that a send/payment never occurred. Unexpected failures retain the fence, visible safe failure diagnostics, reset/audit records and server exception logging.

For `recovery_required`, inspect progress and the retained reset/run audit. Resolve the named blocker without discarding history, then call `/recover` as the initiating active owner. Repeated recovery skips committed stages and verifies the exact expected fence/generation. Never manually clear the profile/reset marker, recreate deleted rows by hand, rewind a mailbox cursor or start old schedules. If ownership is removed, restore the legitimate owner's authority through normal administration before recovery. Unsupported external/financial history requires preserving this company and using the existing fresh-company flow.

## Current verification and handoff

The current run used `artifacts/r2-p08-refresh-checkpoint`, an isolated source/build checkpoint with reduced compiler concurrency. All 88 composed API checks passed, covering actual reset of both supported templates, all six interrupted stages, stale/pure/explicit previews, old links/documents, mailbox identities and aliases, credential erasure, all four EF save overloads, confirmation racing with an inbox claim, generation/population/template/schedule/P04/P07 integrations, DI and wire authority. SQL additionally rechecked R1 upgrade, current model, concurrent reset confirmation, restarted recovery and retired mailbox protection in a uniquely named disposable database.

| Current verification | Result | Evidence |
|---|---|---|
| Backend/reset and integrated capability regressions | 88 passed | [Current API regression](evidence/p08-current/p08-current-regression.trx) |
| SQL R1 upgrade/concurrency/restarted recovery and mailbox protection | 1 passed | [Current SQL](evidence/p08-current/p08-current-sql.trx) |
| Existing history controls and retirement display | 7 passed | [Current Web](evidence/p08-current/p08-current-web-history.trx) |
| API/Web wire composition | 1 passed | [Current wire](evidence/p08-current/p08-current-wire.trx) |
| API/Web builds through owning test projects | Passed | [Reproduction and logs](evidence/p08-current/verification.md) |
| EF model check | No pending changes | [Current model](evidence/p08-current/r2-p08-current-model.log) |

No additional migration or schema change was needed for this hardening. Migration `20261014124216_AddSupportedTestCompanyResetR2P08` and the combined history/model remain intact. [Current source manifest](evidence/p08-current/source-manifest.csv) compares the working tree with the tested checkpoint, including the six changed source/test paths and existing P08 contracts, participants, migration/model and registrations. All recorded hashes match. [Binary manifest](evidence/p08-current/binary-manifest.csv) identifies the built/tested assemblies. The original 77 checks below are historical evidence, not additional distinct checks in the current count of 97.

The initial current SQL attempt failed at sandbox Windows authentication (SSPI); the final isolated SQL run passed with Windows authentication outside that boundary. Web restore initially hit blocked NuGet sockets; offline fallback selected incompatible cached dependency versions. Restoring the already declared dependencies with network access resolved it without changing package versions or project files. Final Web/wire checks passed. No live messages, payments or accounting writes were performed.

P11's actual preview/confirmation/progress/fresh-alternative routes and DTOs above are unchanged. Confirmed browser reset remains P11 acceptance. P12 still owns final integration and external release gates.

## Original schema checkpoint and verification

Migration `20261014124216_AddSupportedTestCompanyResetR2P08` adds nullable `ActiveResetId`, reset previews, reset operations and mailbox read barriers with scoped uniqueness. It preserves the combined existing P01/P02/P06/P04/P05 history and earlier R1 IDs. Its Up contains only these P08 schema additions. SQL verification upgrades from `AddPopulationRecoveryP07`, preserves retained R1 company/account/profile data, checks model parity, tests unmapped SQL dependencies, concurrent confirmation and interrupted recovery using a new API host. It uses only a uniquely named `virtualcompany_r2p08_*` disposable database.

| Verification | Result | Evidence |
|---|---|---|
| Reset, generation, population, templates, schedules, simulated payments, DI and wire architecture regressions | 67 passed | [API regression](evidence/p08/p08-regression.trx) |
| Lost-response discovery/recovery and reset read authorization | 2 passed; 1 new distinct test | [Discovery](evidence/p08/p08-discovery.trx) |
| SQL R1 upgrade, actual schema inventory, concurrent reset and restarted recovery | 1 passed | [SQL](evidence/p08/p08-sql.trx) |
| Existing controls/history component, including retirement handling | 7 passed | [Web](evidence/p08/p08-web-history.trx) |
| API/Web wire composition | 1 passed | [Wire](evidence/p08/p08-web-wire.trx) |
| API/dependency build and Web build through owning test projects | Passed; existing warnings remain | [Build](evidence/p08/build.log) |
| EF pending-model check | No changes | [Model check](evidence/p08/model-check.log) |

[Commands and diagnostics](evidence/p08/commands.md) distinguish the sandbox SSPI failure, SQL legacy-table discovery and time-dependent bank fixture repairs from final checks. The payment fixture now selects the ordinary policy's recommended execution date and advances its controlled feed clock to that date before expecting bank ingestion; provider success/approval/settlement assertions are preserved.

There are **77 distinct passing checks** across the final API regression, discovery, SQL, Web and wire results. The discovery authorization check overlaps the regression suite and is counted once. API and Web compile through their owning test builds; existing warnings remain. [Verification summary](evidence/p08/verification-summary.json) records the final counters.

Changes remain uncommitted on `main` with preexisting R1/R2 and unrelated changes preserved. Base `198bb02d0e381fb3328f9b23abcf7fbe0697872d` alone is not a usable implementation checkpoint. The [source manifest](evidence/p08/source-manifest.txt) and [checkpoint](evidence/p08/checkpoint.json) identify P08-owned files and intentional shared registration/model/compatibility edits. A late concurrent P07 edit required one missing `VirtualCompany.Application.Auth` import to compile; its implementation was preserved, and the final discovery/reset recovery check passed with its participant registered. P08 does not claim complete P07 acceptance.

No live sends, payments or accounting provider writes occurred. R1 live supplier receipt/extraction and customer recipient receipt gates remain blocked. P11 browser/reset UX and P12 integrated release acceptance are separate pending gates.
