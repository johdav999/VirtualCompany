# Test company Release 2 — implementation prompts

Date: 2026-10-13

Status updated 2026-10-18: P01–P12 implementation and local integrated verification are complete in the combined working tree. Full acceptance remains withheld for the explicit live gates in the [R2 acceptance decision](docs/verification/testcompany-r2/acceptance.md). Scope authority: [two-release plan](testcompany-releaseplan.md). The original prompts below retain their implementation/dependency contract; current operation and evidence are in the [R2 operations guide](docs/testcompany-r2-operations.md) and [status](docs/verification/testcompany-r2/status.md).

## Execution and parallel work

The user requested maximum useful parallelism. This pack has **12 prompts**, with a shared foundation, **five independent backend lanes**, dependent scenario/reset work, **three separate UI lanes**, then integrated acceptance. Start a prompt as soon as its prerequisites are delivered; there is no need to wait for unrelated lanes. Dependencies mean tested code/contracts, not merely a promise that another chat will implement them.

| Prompt | Working outcome | Required earlier prompts | Can overlap with |
|---|---|---|---|
| R2-P01 | Enforced company execution generation, leases and stable extension contracts | Actual R1 implementation | First serial checkpoint |
| R2-P02 | Multiple immutable templates, population and fresh provisioning | P01 | P03, P04, P05, P06 |
| R2-P03 | Supplier exception scenarios through ordinary email ingestion | P01 | P02, P04, P05, P06 |
| R2-P04 | Explicit simulated bank feed and approved payment execution adapter | P01 | P02, P03, P05, P06 |
| R2-P05 | Guarded accounting test-organisation configuration and execution | P01 | P02, P03, P04, P06 |
| R2-P06 | Durable bounded schedules, pause and occurrence recovery | P01 | P02, P03, P04, P05 |
| R2-P07 | Customer partial/full receipt and overdue scenarios | P01, P04 | P08, P09; other unfinished independent lanes |
| R2-P08 | Supported in-place reset, mailbox isolation and staged recovery | P01, P02, P06 | P07, P09 |
| R2-P09 | Template/fresh-company/supplier-scenario UI | P02, P03 | P07, P08, P10, P11 when ready |
| R2-P10 | Bank/payment/accounting/customer-scenario UI | P04, P05, P07 | P09, P11 |
| R2-P11 | Schedule/reset preview, confirmation and progress UI | P06, P08 | P09, P10 |
| R2-P12 | Final integration, SQL upgrade, UAT, operations and release decision | P01–P11 | Final serial acceptance |

Here and below `Pxx` means **R2-Pxx**, not the similarly numbered R1 prompt.

Recommended dispatch:

1. Complete P01 and make its exact tested checkout available to every lane.
2. Launch P02–P06 together, subject to available workers. They need not share a writable checkout.
3. Start P07 when P04 finishes; P08 when P02/P06 finish; P09 when P02/P03 finish. These can overlap.
4. Start P10 after P04/P05/P07 and P11 after P06/P08. All three UI lanes can run together.
5. Integrate completed lanes continuously. Run P12 after all production slices and their focused checks are delivered.

The current R1 work is uncommitted on `main`; base `198bb02d0e381fb3328f9b23abcf7fbe0697872d` alone does not contain it. Before using separate branches/worktrees, carry a verified R1 checkpoint or complete patch including untracked implementation files into each checkout. Record its identity and available contracts. Preserve unrelated changes. Do not assume another chat's edits or history exist in an isolated checkout.

### File ownership and serial integration points

Parallel lanes own capability files and separate tests/evidence. Do not have several agents edit a shared checkout's same file, output directory, database, host port or runtime. If isolated worktrees are unavailable, execute conflicting edits/builds serially and do independent inspection/design in parallel.

| Owner | Exclusive implementation area / intentional shared changes |
|---|---|
| P01 | Shared execution/lease/reset-participant/provider-binding contracts; generation state/model; central enforcement integration; compatibility changes in R1 coordinators; make `TestCompanyApiClient` partial without changing R1 methods |
| P02 | Template-specific Application/Shared contracts, versioned executors; `TestCompanyPopulationService`, `TestCompanyFixtureService`, `TestCompanyFreshService` and template read API |
| P03 | Supplier-specific scenario contracts/coordinator; `TestCompanySupplierBillService`, supplier PDF renderer/gateway extensions and narrowly owning ingestion/validation fixes |
| P04 | Finance test bank/payment provider files, bank feed/payment contracts and owning dispatch guard changes |
| P05 | Accounting test-organisation contracts, adapters, provider-specific guarding and capability/readiness APIs; do not edit P04 payment files |
| P06 | New Operations schedule files, occurrence model/worker and schedule APIs; do not edit supplier/customer/template executors |
| P07 | Finance customer receipt/overdue scenario files and owning reconciliation integration; do not edit P04 adapter implementation or P03 supplier generator |
| P08 | New reset coordinator and owning reset participants, mailbox reset/reingestion implementation; do not redesign P02 population or P06 scheduler |
| P09 | Existing test controls parent, supplier/fresh controls, scenario/template client partials and their own localisation resources |
| P10 | Existing customer controls plus Finance scenario/connection components, Finance client partials and their own localisation resources; do not edit P09 parent |
| P11 | A separate schedule/reset settings page/components, Settings hub link, activity/reset client partials and their own localisation resources |
| Integration owner | Shared module registrations, DbContext hub, central topic classification, final parent/navigation mounting and **EF migration/designer/snapshot** integration |

The integration owner is a role held by the coordinating implementation chat, not an extra feature prompt or permission requirement. Lanes may make necessary central registration changes in their isolated branch to prove their slice works; submit small explicit integration patches. Integrate them under one writer. Keep new behaviour in owning files rather than expanding registration hubs or catch-all services.

**Schema checkpoint:** schema-dependent lanes develop entities/configuration/tests independently, then reserve a serial migration slot before declaring completion. Rebase/integrate against the current combined migration/model state, generate the next EF migration and snapshot using the repository rules, inspect it, and run that lane's SQL upgrade/concurrency checks. Never combine competing snapshots by choosing one wholesale. If a private migration was generated before another lane landed, reconcile it before deployment and verify the combined history; never rewrite an already shared/deployed migration. A lane is not done until its final integrated migration/model is verified. Parallel implementation does not mean parallel mutation of one EF snapshot or shared database.

New UI localisation belongs in lane-owned resources, for example `TestCompanyScenariosResources`, `TestCompanyFinanceResources` and `TestCompanyActivityResources`, with English/Swedish counterparts. Avoid concurrent additions to `CommonResources.resx`. P01's partial typed client enables separate client-method files without a competing constructor/registration. Do not create duplicate wire shapes.

Each lane writes `/docs/verification/testcompany-r2/pXX-<capability>.md` plus a separate evidence directory. Its handoff includes branch/checkpoint, changed paths, actual public contracts/routes, registration patch, migration ID, tests/results, provider mode, blockers and dependencies. The integration owner updates `/docs/verification/testcompany-r2/status.md`; lanes do not race to edit one status document. Proposed names/extension points below are implementation requirements, not claims that they already exist.

## Shared implementation contract

Every prompt includes this contract by reference. Read this section and the named stable repository files when assigning an individual prompt.

- Follow `/production-implementation.md`, all applicable `AGENTS.md`, `/docs/architecture-rules.md` and `/docs/design.md`. Read scoped source/test/Web guidance before editing those areas. Architecture rules remain authoritative for ownership, tenancy, approvals, outbox/provider execution, database/migrations and test placement.
- Deliver production implementation with real authenticated APIs, persistent application state, ordinary business services and durable workflows. Intentional fictional inputs and a visibly simulated bank adapter are real declared product capabilities; UI fixtures, test transports and fake provider success are not production implementations.
- Keep cross-capability coordination behind Application contracts in Operations; Finance/Mailbox/provider behaviour stays in its owner. No sibling Infrastructure dependencies, generic cross-domain manager or second orchestration stack.
- P01 freezes common schemas for versioned template/scenario identity, execution generation, bounded commands/occurrences, adapter mode/binding and reset participants. Extend through owning new files. Request a coordinated contract amendment if a real requirement is missing; do not fork common DTOs or make parallel incompatible edits.
- Reuse R1 run/step/provenance where suitable. Store queryable lifecycle, ownership, limits, generation and correlation in relational state; snapshots/settings may use JSON. Maintain stable business keys and real links, pure queries and truthful readiness/failure/reconciliation states.
- Apply `Database and EF Core`, `Workflow and Approval`, and `External Side Effects and Outbox` rules. Recheck current company, generation, owner, binding, destination and required approval immediately before execution/retry. Ambiguous provider outcomes require reconciliation. No provider label or client company ID proves access or sandbox safety.
- The user selected **local checks with live gates recorded as blocked** for R1. R2 code and controlled local tests can proceed on that verified local baseline. Missing live credentials do not block unrelated implementation. Full R2 acceptance still requires the plan's R1 live receipt gates and evidence for each claimed supported test provider. Do not silently authorise live sends/payments/provider writes or call local transport live acceptance.
- Never copy production credentials into fixtures. Test-bank simulation must never reach a live payment provider. Provider test organisations require actual verified bindings and normal secure credential storage. Unsupported provider environments fail visibly without a fallback to a live organisation.
- Preserve ordinary companies, legacy sales demos, R1 DTOs/routes/migration IDs and `fictional-services/1` semantics. R2 reset is limited to a documented supported test-company scope; audit/external history remains preserved. An old R1 job must not become a provider bypass after schema upgrade.
- Significant UI additions require `/docs/design.md`'s written prompt and generated reference before implementation; store references under `/docs/design/references/`. Use `$polish-uat-loop`, real role-specific user flows and desktop/mobile evidence. No functional-looking controls for an unavailable backend. Each UI prompt consumes actual completed APIs.
- Run focused tests after changes, then one justified broader integration pass. Use owning Domain, Finance, API, Web, Web.Contract and Mailbox suites. SQL-specific migrations/claims/concurrency need SQL Server; keep tests/worktrees/ports/storage isolated and follow Web host lifecycle guidance.
- Every definition of done includes complete in-scope functionality, actionable errors, tenant/authority/failure/idempotency checks, verified migration where applicable, API/Web builds for affected layers and current lane evidence. Continue after in-scope failures and fix them. Do not stop at contracts, scaffolding, a build report or a deferred TODO. State exact external gates separately from implementation completion.

## R2-P01 — Enforce execution generations and freeze shared boundaries

### 1. Title and outcome

Deliver a working execution boundary that prevents obsolete test-company work from acting after a generation is fenced, and publish stable shared contracts so independent R2 capabilities can be implemented safely in parallel.

### 2. Current context

R1 uses `TestCompanyRun`, `TestCompanyRunStep`, `TestCompanyRunRecord`, Operations `CompanyOutboxInfrastructure`, Platform `TestCompanyExternalActionGuard`, ordinary mailbox scan/read leases and Finance delivery/payment dispatchers. R1 population keys/IDs assume one baseline, and `TestCompanyApiClient` is currently a non-partial class. Read the R1 handoff and inspect these actual paths; no reset/schedule generation is currently implemented.

### 3. Dependencies

R1 code and recorded local checks. No earlier R2 prompt or live credential. Apply the shared contract.

### 4. Implementation requirements

- Persist company execution generation and lifecycle/fence state with safe generation-zero compatibility for existing companies/runs/jobs. Define durable generation-bound leases/reservations for generation, sends and inbox ingestion; ordinary companies remain on ordinary behaviour.
- Enforce the boundary in real R1 command/worker/provider/inbox paths, including direct calls and retries. Fencing blocks new work and drains/reconciles already-started work. An expired lease alone must not establish that a provider submission never occurred. Persist unresolved/ambiguous attempts so reset cannot proceed through them.
- Define Application/Shared contracts for immutable template/scenario identity and parameters, execution envelope/occurrence identity, capabilities, verified simulated/sandbox binding decisions and owning reset participants (preview, quiesce, staged restore/recovery). Keep business-specific inputs in capability contracts, not one untyped payload or universal manager.
- Provide the existing implemented R1 scenario adapters/registration as usable consumers of these boundaries; future scenarios are absent/unavailable until their real handlers exist. Preserve old API constructors/JSON bindings and ordinary record reads. Do not expose a reset or generation-advance endpoint before P08.
- Add owner-scoped execution/readiness diagnostics and audit denial/recovery reasons. Make `TestCompanyApiClient` partial as a compatibility-preserving extension seam. Publish actual signatures, key derivation, legacy payload handling, schema and registration ownership in the lane handoff.
- Generate/verify the foundation migration and seed the R2 status document with implementation and acceptance kept distinct.

### 5. Constraints and preservation rules

Follow the shared contract. This must enforce real existing paths, not only define future interfaces. Default policy still denies unsupported external actions. Do not permit payment/accounting execution until a later verified adapter/binding and ordinary approvals are present. Do not mutate R1 template outputs or lose old run evidence.

### 6. Acceptance criteria

Generation-zero R1 commands/jobs behave as before. A stale/fenced generation cannot create records, send or ingest through any covered path and receives durable diagnostic evidence. Concurrent execution leases have defined ownership/expiry/reconciliation; a possible in-flight provider action blocks destructive restoration. New wire contracts compile without duplicating R1 shapes.

### 7. Verification

Composed R1 supplier/customer/population/outbox and direct-provider regressions; foreign company/owner denial; stale generation, cancellation after reservation and concurrent leases; SQL upgrade preserving R1 company/history and legacy jobs; EF model check and API/Web/contract builds. Record the exact finished checkpoint for parallel lanes.

### 8. Definition of done

The common boundary is operational and tested in real R1 execution, migration is verified and actual stable contracts/handoff are available. Meet the shared definition of done; P02–P06 can start without changing P01-owned contracts or central enforcement.

## R2-P02 — Deliver versioned templates and generalised fresh population

### 1. Title and outcome

Owners can discover/select multiple immutable demonstration templates, populate ordinary records reproducibly and create a fresh isolated company from each supported version.

### 2. Current context

`TestCompanyPopulationTemplateV1` lives in Application's `TestCompanyPopulationContracts.cs`; Operations population/fresh services and Finance `TestCompanyFixtureService` implement one `fictional-services/1` template. Product catalog is a persisted document, and R1 additional history protects an unchanged chart/baseline. These are not a general template catalogue yet.

### 3. Dependencies

P01. No supplier-scenario, bank-adapter, accounting-provider, schedule or live mailbox dependency. Apply the shared contract. Own P02 paths in the ownership table.

### 4. Implementation requirements

- Implement an owner-authorised template catalogue/read API and immutable version resolution with at least two meaningful selectable templates, retaining R1 `fictional-services/1` exactly. Persist a definition/version hash and pin population/fresh results to the selected resolved version.
- Describe supported seeds, sizes, business-date windows, starting data and scenario defaults/capability requirements. Defaults refer only to scenarios a caller can actually execute; missing later handlers/readiness are reported, not fabricated.
- Execute selected templates through ordinary population/Finance fixture contracts. Preserve accounting setup limitations, coherent balances/history and product catalog provenance. Additional-history eligibility must use the selected immutable baseline and execution generation.
- Generalise P01/P03/P07 R1 population/fresh composition using the registry/executor contracts, preserving stable recovery/result mappings and source/result authorisation. Use generation-qualified baseline/record identity where required for a later reset, while retaining legacy generation-zero keys/outputs.
- Supply the concrete template restoration contract/participant consumed by P08; it restores only an authorised current template/generation after the reset coordinator establishes eligibility, never deletes state independently.
- Add real APIs, validation/audit, any required model/migration changes and the P02 handoff. Do not edit the P03 supplier generator or P06 scheduler.

### 5. Constraints and preservation rules

Follow the shared contract. Version updates create a new version; do not rewrite earlier definitions. No secret/approval/provider binding copy. Population is fixture preparation, not live extraction, issued statutory data or bank settlement. Preserve existing R1 route/version compatibility.

### 6. Acceptance criteria

Two templates produce their specified bounded ordinary data. Identical version/seed/date/size inputs reproduce defined values with company/generation-isolated identities. Retry/fresh recovery returns the same result. Older versions remain resolvable; missing versions fail before mutation. Incompatible additional history is rejected with the fresh-company alternative.

### 7. Verification

Owning Domain/Finance template invariants; composed population/fresh replay, generation, tenant and pure-read tests; both templates and all supported sizes; SQL R1 upgrade and concurrent baseline/fresh recovery; API/wire checks. UI is P09; do not claim browser acceptance here.

### 8. Definition of done

Catalogue, both executors, population/fresh APIs and reset restoration boundary are production-ready and verified. Meet shared/migration completion checks and provide exact selectable IDs/versions and API shapes to P08/P09.

## R2-P03 — Exercise supplier exceptions through normal ingestion

### 1. Title and outcome

Owners can run normal, duplicate, missing purchase reference, high-value, credit-note and overdue supplier scenarios, each entering through the real email/ordinary review path with its expected business outcome.

### 2. Current context

R1 `TestCompanySupplierBillService`, `TestCompanySupplierInvoiceRenderer` and `TestCompanySupplierMailboxGateway` send one normal invoice shape and correlate received PDFs to ordinary extraction and bill review. Use existing duplicate detection, validation, approval and credit handling; inspect their actual semantics rather than directly inserting target outcomes.

### 3. Dependencies

P01. Uses the preserved R1 template/company without waiting for P02. Local controlled mail/extraction tests can proceed; live receipt remains a separate authorised gate. Apply the shared contract.

### 4. Implementation requirements

- Add versioned supplier-scenario commands/run shapes with explicit supported count/date/amount/reference bounds and a concrete expectation per scenario. Preserve the R1 normal request and unsupported-field validation.
- Render the correct ordinary invoice or credit-note PDF and send through the existing durable guarded sender/receiver route. Retain unique scenario-step/send identity, immutable artifact and original business invoice identity needed by duplicate detection. An intentional second message is explicit scenario work; worker retries never create it.
- Missing-reference and high-value inputs must reach actual policy/review blockers; credit notes must follow native credit/sign/original-reference semantics; overdue business dates must appear in ordinary follow-up without advancing the provider/host clock. Repair owning native capability gaps if required for these supported scenarios.
- Derive completion/expected exception from received message, attachment, extraction and ordinary review/duplicate/credit evidence. A blocked-for-review scenario must display that actual outcome rather than falsely claiming financial completion.
- Supply generation and reset-participant information for managed scenario artifacts/references. Preserve audit and block reset for unresolved provider or immutable/unsupported financial state. Add capability APIs, audit, limits, migrations if needed and handoff.

### 5. Constraints and preservation rules

Follow the shared contract. No direct generator bill insertion, disabled duplicate validation or automatic human approval. Do not require P02 to publish template defaults before supplier scenarios can run; consume the P01 boundary and existing R1 baseline.

### 6. Acceptance criteria

Every named scenario reaches its documented ordinary outcome with linked evidence. Intentional duplicate messages do not duplicate approved bills unexpectedly; lost response/concurrent retries do not add another send. Credit totals/signs and overdue dates are coherent. Policy/owner/binding/generation changes prevent dispatch and foreign mailbox IDs are rejected.

### 7. Verification

Composed real renderer/transport/scanner/extraction/review tests for all cases, duplicate-vs-retry distinction, approval/rejection, credit validity, revocation and ambiguity; SQL unique claims/restart/migration; owning Mailbox/Finance regressions and API/wire builds. Provide sample PDFs and sanitised references. Browser controls are P09; live mailbox evidence is recorded separately.

### 8. Definition of done

All supplier scenarios are executable behind real APIs with truthful outcomes and tested recovery; any required native-flow gap is fixed. Meet shared/migration checks and deliver scenario IDs/contracts/limits to P06/P09/P12.

## R2-P04 — Implement an explicit simulated bank and payment adapter

### 1. Title and outcome

A test company can synchronise synthetic bank transactions and execute normally approved supplier payments through a clearly identified simulated adapter without reaching live funds.

### 2. Current context

Application already defines `IBankFeedProvider`/registry/service/runner in `BankFeedContracts.cs`, and `IPaymentInitiationProvider`/registry plus payment batch service/dispatcher in `PaymentExecutionContracts.cs`. Finance `PaymentBatchExecutionDispatcher` and normal bank/reconciliation/posting services exist. R1's guard rejects financial execution; no R2 simulated test-company adapter is established by those ordinary capabilities.

### 3. Dependencies

P01. No P03 supplier exceptions, P05 accounting provider, P06 schedules or live bank credential is needed. Ordinary R1 bills can supply controlled payment inputs. Apply the shared contract; own Finance bank/payment files.

### 4. Implementation requirements

- Implement a production capability explicitly named/labelled simulated, using existing provider contracts, durable company-scoped configuration and reproducible persisted synthetic feed/payment results. It must work across process restarts, not use an in-memory fake/test-support transport as the product adapter.
- Bind mode/company/account/currency/generation and exact provider route authoritatively. Introduce the narrow P01 policy permission needed for this verified route at enqueue and actual payment provider submission/poll/cancel/remittance boundaries. All other unverified/live financial paths stay blocked; a boolean client sandbox flag is insufficient.
- Use normal payment batch snapshot/current approval, authority/beneficiary checks, submission, result handling and settlement posting. Emit resulting booked transactions through the ordinary bank feed/import/reconciliation path; do not mark invoices paid or bypass posting services.
- Support finite seeded bank input insertion/query commands for P07 customer receipts with stable transaction/business keys. Match supplied approved account/currency/reference and reject conflicting replay or foreign targets. Amount/time/outcome inputs remain bounded and visibly simulated.
- Handle simulated rejection, temporary failure and ambiguous response with ordinary durable recovery semantics. An available real provider sandbox may be supported only through a separately verified binding; simulation remains the complete baseline without it.
- Provide a reset participant for adapter-owned state and define which posted/settled native dependencies block managed reset. Add real setup/capability APIs, audit, schema/migration and owning evidence.

### 5. Constraints and preservation rules

Follow the shared contract. Ordinary companies must not accidentally select this adapter, and test companies cannot select live funds by changing a provider/account ID. Do not alter P05 accounting-provider implementation or P07 customer scenario coordination. Label simulation on every result/read model used by UI/evidence.

### 6. Acceptance criteria

An approved batch executes once and its simulated settlement enters normal feed/posting/reconciliation; missing/stale approval refuses it. Feed replay/restart does not duplicate transactions. Revoked bindings/generation and cross-company accounts are rejected before provider activity. No simulated path can invoke a live financial provider.

### 7. Verification

Provider conformance and Finance policy/posting tests; composed approval-to-execution-to-feed flow, rejection/ambiguity, foreign account and revoked binding; SQL concurrent claims/transaction identities/restart/upgrade; API/wire builds. Evidence must identify adapter mode explicitly; absent sandbox credentials are an open provider gate, not an incomplete simulation implementation.

### 8. Definition of done

The persisted simulated adapter and ordinary end-to-end payment/feed path are usable and verified, including all guard call sites. Meet shared/migration checks; publish receipt-input contracts and exact modes/binding IDs to P07/P10.

## R2-P05 — Bind accounting execution to verified test organisations

### 1. Title and outcome

Owners can configure supported dedicated accounting test organisations, execute permitted ordinary accounting workflows against that exact binding, and see clear limitations for providers without a usable test environment.

### 2. Current context

Finance contains `FortnoxApiClient`, `AccountingProviderExportService`, ordinary accounting authority/provider-switch services and guarded execution. R1 intentionally blocks accounting-provider calls for test companies. Existing ordinary integrations or provider-switch rehearsal do not prove an approved test organisation or live sandbox acceptance.

### 3. Dependencies

P01. Independent of P04 simulated banking, P02 templates and P06 scheduling. Live test-organisation credentials are needed only for claiming actual provider execution/acceptance. Apply the shared contract.

### 4. Implementation requirements

- Inventory the providers actually supported by current code and publish a capability/readiness model stating verified test organisation, sandbox mode, unavailable test environment and required normal setup. Do not invent a provider sandbox.
- Persist owner-reviewed company/provider/organisation/environment/credential-binding identity and allowed operations. Verify organisation/account identity through the actual adapter's metadata where possible; labels, names or a user checkbox alone do not prove the destination. Secrets remain in normal protected storage.
- Extend the P01 policy boundary narrowly for the verified accounting route and inspect all direct adapter/background/export/retry call sites. Preserve ordinary authority, approval and immutable financial snapshot rules. Changing credentials' account identity, organisation, endpoint or authority invalidates the permission before execution.
- Implement real authenticated setup/read/revoke and a bounded ordinary accounting test operation for each declared supported configuration. Retain request/result/reconciliation/audit evidence. With no authorised test organisation, refuse safely with the specific capability limitation; do not redirect to a live organisation or simulate provider success.
- Provide a reset participant that declares external mappings/history and blocks destructive reset until explicitly reconciled or a fresh connection/company is required. Keep P04 payment guards/files under that lane's ownership; central integration changes use the single-writer checkpoint.
- Add needed models/migrations and controlled HTTP adapter contract tests; implement all unaffected code despite absent live credentials.

### 5. Constraints and preservation rules

Follow the shared contract. Do not replace the normal accounting system of record or broaden test-company policy to general provider writes. An unavailable provider test environment is a visible supported limitation, not a hidden TODO. No external organisation deletion/reset is implied.

### 6. Acceptance criteria

Only an exact verified authorised test binding can reach the provider. Foreign/revoked/changed/unknown/live bindings fail before HTTP, including retries and direct calls. Supported operations retain ordinary approval/state and real provider references; unavailable providers give actionable limitations. Adapter contract evidence and actual provider acceptance are distinguished.

### 7. Verification

Owning Finance/direct-adapter tests with controlled HTTP, token/account changes, approval/policy revocation and ambiguous result; tenant/authority tests, SQL binding upgrade/revision concurrency and persistence; API/wire checks. Run actual provider UAT only with explicit authorised environment/bindings, recording the exact remaining gate otherwise.

### 8. Definition of done

Configuration, capabilities, guarded ordinary operations and unavailable-provider handling are implemented and tested. Meet shared/migration checks and deliver provider matrix/contracts/remaining live gates to P08/P10/P12 without claiming a missing sandbox passed.

## R2-P06 — Schedule bounded activity with durable pause and recovery

### 1. Title and outcome

Owners can start/pause a persisted activity schedule that creates finite, reproducible ordinary scenario runs without duplicate occurrences or an uncontrolled catch-up burst.

### 2. Current context

R1 generation is manual with durable outbox and per-command limits. `CompanySimulationService` has a scoped Finance clock; it is not a shared provider scheduler. P01 supplies existing real R1 scenario adapters and generation/capability contracts. There is no current test-company activity schedule.

### 3. Dependencies

P01 only. Initially execute existing R1 supplier/customer handlers; do not wait for new P03/P07 scenarios. Newly delivered handlers become eligible through P01's actual capability registration. Apply the shared contract; own new schedule files.

### 4. Implementation requirements

- Implement owner-authenticated create/read/start/pause/update commands and a durable owning Operations worker. Persist scenario/version/input selection, company timezone, cadence, occurrence bounds, per-run/per-period counts, paused state and next due occurrence in relational state.
- Define finite backend maximums and validation, DST ambiguous/nonexistent-time policy, UTC occurrence identity, non-overlapping claims and bounded missed-occurrence catch-up. Use injected time for timers; never alter host/provider time or claim all Finance workflows advance with a business date.
- Pin template/scenario definitions available at scheduling time. Dispatch through real Application scenario contracts and stable company/schedule/generation/occurrence keys; do not duplicate supplier/customer/Finance rules. Unsupported/unready handlers are visible and cannot enqueue external work.
- Coordinate P01 leases/fence with pause: atomically stop new occurrence reservation, identify already queued/running actions and offer explicit safe cancel/drain handling. Recheck generation/policy/approval at actual execution; pause must not claim to recall accepted mail/payments.
- Persist execution/skip/failure/limit/recovery evidence and actual generated run links. Expose quiesce/recovery through P01's contracts for P08; no dependency on P08's implementation and no destructive reset here.
- Complete actual limits/time semantics documentation, schema/migration and API handoff. Later scenario lanes supply their own registrations without editing the scheduler.

### 5. Constraints and preservation rules

Follow the shared contract. One scheduler subsystem, no separate cron/LLM orchestrator per scenario. Unrelated internal workflow continues when generation pauses. Do not edit P02/P03/P07 executors or change company/provider clocks.

### 6. Acceptance criteria

Schedules survive restart, obey timezone/limits and generate each due occurrence once under concurrent workers. Downtime produces at most the documented catch-up bound. Pause prevents new reservations and truthfully exposes pending/running work; stale generations cannot execute. Unavailable scenarios fail visibly without fake runs.

### 7. Verification

Pure cadence/DST/limits tests; composed real R1 scenario scheduling, revoked policy/approval, pause/enqueue races, cancellation and recovery; SQL unique occurrence/claim/restart/upgrade tests; API/wire checks. No UI browser claim until P11.

### 8. Definition of done

Usable schedules, worker, pause and recovery APIs operate with existing real scenario handlers; migration and meaningful concurrency checks pass. Deliver exact API/time/limit/quiesce contracts to P08/P11 and meet the shared definition of done.

## R2-P07 — Settle customer invoices through normal bank reconciliation

### 1. Title and outcome

Owners can exercise partial payment, full payment and overdue customer invoices with ordinary receivable, bank-feed and reconciliation evidence.

### 2. Current context

R1 Finance `TestCompanyCustomerInvoiceService` creates drafts or completes ordinary approval/issue/PDF/email. It intentionally does not implement receipts/settlement scenarios. Existing Finance bank-feed, native/advanced reconciliation and overdue policies must remain authoritative; inspect `BankFeedContracts.cs`, `BankReconciliationContracts.cs` and `AdvancedReconciliationContracts.cs`.

### 3. Dependencies

P01 and P04's delivered simulated feed input/synchronisation contracts. No P02 template or P03 supplier exception dependency. Apply the shared contract; use the existing R1 company/customer baseline.

### 4. Implementation requirements

- Implement finite versioned customer scenario APIs/workers for partial/full settlement and overdue follow-up. Link the intended existing/native-issued invoice or create it through ordinary commands and required current approval; do not manufacture an issued invoice.
- Generate partial/full receipt inputs through P04's declared adapter/ordinary bank feed with stable company/generation/scenario/transaction identity, matching account/currency/reference/value date and bounded amounts. Then use normal reconciliation/posting/settlement services; do not write paid status directly.
- Report actual remaining balance, matching/reconciliation decision, approval/posting references and ordinary record links. Full settlement can require multiple real feed inputs; conflicting replay, overpayment/underpayment and currency/reference mismatch must follow ordinary handling.
- Construct overdue inputs using explicit business dates and ordinary follow-up policy/clock semantics. Internal overdue work may occur without email permission; reminders require ordinary authority/approval and exact current test destinations. Do not time-travel SMTP or disable overdue rules.
- Register delivered scenarios with P01 for schedules without editing P06. Supply owning reset preview/eligibility for bank/reconciliation/issued dependencies; unsupported immutable or unresolved outcomes block reset with a fresh-company alternative.
- Add actual setup/readiness, audit, migrations if needed and a P07 handoff to P10.

### 5. Constraints and preservation rules

Follow the shared contract. P04 owns adapter implementation; P07 consumes its Application contracts. Every payment outcome is labelled simulated unless separately verified sandbox evidence exists. Preserve native invoice/draft approval and posted ledger immutability.

### 6. Acceptance criteria

Partial receipts reduce the ordinary outstanding balance by the posted/reconciled amount; full receipts settle through normal records; overdue invoices appear in ordinary follow-up based on actual supported date semantics. Restart/duplicates do not apply receipts twice. Foreign invoices/accounts, revoked bindings/generation and unapproved reminder targets are refused.

### 7. Verification

Finance receipt/reconciliation/remaining-balance invariants; composed invoice-approval-to-feed-to-reconciliation flows for each case and mismatch/overpayment/replay; SQL receipt identities/rollback/concurrent claims/restart; API/wire builds and ordinary R1 invoice regressions. Browser controls are P10.

### 8. Definition of done

All customer scenarios operate through actual business services with readable evidence and tested recovery. Meet shared/migration checks; deliver scenario IDs, setup prerequisites and settlement/readiness projections to P10/P12.

## R2-P08 — Restore a supported test-company baseline safely

### 1. Title and outcome

An owner can preview and confirm a bounded in-place reset for a documented supported configuration, with stale work fenced, audit retained and interrupted restoration recoverable. Unsupported dependencies are detected before deletion.

### 2. Current context

R1's safe restart is fresh-company creation; existing Sales demo reset is not a full-company reset. P01 provides execution/participant boundaries, P02 immutable restoration and generation-qualified population, P06 durable schedule quiescing. Ordinary issued/posted data, document storage and external mail/provider state cannot be treated as one database transaction.

### 3. Dependencies

P01, P02 and P06. P03/P04/P05/P07 can still be finishing: use their registered participant capabilities when delivered, and reject any unrecognised data/binding before destructive work. Final integrated reset acceptance must cover all delivered R2 capabilities in P12. Apply the shared contract.

### 4. Implementation requirements

- Implement owner-scoped pure preview/read APIs describing managed records/documents, preserved settings/memberships/audit/external history, selected immutable baseline, dependencies and blockers. Persist a versioned preview fingerprint; execution requires explicit destructive confirmation of the current preview and fails if dependencies changed.
- Define a concrete supported managed scope and deliver a genuinely successful reset for it, including ordinary synthetic baseline records/documents. Reset must also safely reject manual/unowned data, unresolved sends/payments, unsupported provider bindings or immutable financial dependencies that owning services cannot legally restore. Do not return unsupported for every configuration to avoid implementing restoration.
- Pause generation, acquire persisted company fence and quiesce actual leases/inbox/generation/provider participants before changes. Cancel/invalidate old pending work with retained evidence; drain or reconcile started work. Recheck owner, dependency snapshot and fence before each destructive stage.
- Use durable staged restore checkpoints: preserve prior run/audit metadata, safely manage application documents, restore selected template in the new generation and resume only eligible new work after success. Old record links must identify retired/unavailable records truthfully; do not pretend deleted business rows still exist.
- Implement mailbox cutoff/cursor/read-lease handling through the owning Mailbox participant. Old messages cannot regenerate removed bills after reset, concurrent scans cannot cross the fence, and unrelated provider messages are never deleted. If safe isolation/reconciliation is unavailable, block before deletion and offer fresh company/connection.
- Include participants provided by other lanes under their exact supported scopes. No unsafe fallback to unknown dependencies. Persist interruption/recovery/audit and protected reset APIs, migrations and scope/runbook documentation.

### 5. Constraints and preservation rules

Follow the shared contract. Never reset an ordinary/legacy demo/foreign company, disable accounting integrity constraints or erase audit to restore fixtures. Confirmation applies to actual execution, not a destructive preview. A reset cannot undo delivered mail, executed payments or provider-side history.

### 6. Acceptance criteria

A supported company returns to the selected template with preserved owner/settings/audit and no stale work/reimported old mail. A changed preview, active ambiguous action, immutable/unsupported dependency or foreign company is blocked before data changes. Interruption at every stage recovers the same reset and does not duplicate baseline restoration or silently release the fence.

### 7. Verification

Tenant/owner/preview purity and confirmation tests; real baseline/document restoration; mailbox reingestion, scan/worker races, staged failure/restart and audit/link preservation; SQL R1→R2 upgrade, concurrent reset/fence/lease claims and interrupted recovery. Use disposable controlled data. UI and confirmed browser reset are P11; never delete a shared company to validate this prompt.

### 8. Definition of done

One documented meaningful supported reset path succeeds and unsupported dependencies fail safely before deletion, with complete owning participant coverage and recovery. Meet shared/migration checks and give P11 exact preview/confirmation/progress/fresh-alternative contracts.

## R2-P09 — Expose templates and supplier scenarios in owner controls

### 1. Title and outcome

Owners can select real template versions, populate/create a fresh company and run all supplier scenarios with accurate ordinary outcome links and connection readiness.

### 2. Current context

Web has `TestCompanyControls`, `TestCompanySupplierControls`, `TestCompanyFreshControls`, typed `TestCompanyApiClient` and user/company-scoped uncertain-request storage. P02/P03 provide completed APIs. P01 makes the client partial. P09 owns the existing parent/template/supplier/fresh surface; Finance and activity UI are separate lanes.

### 3. Dependencies

P02 and P03 plus their P01 checkpoint. No dependency on P07/P08 or financial/schedule UI. Apply the shared contract and mandatory `/docs/design.md` reference workflow before significant UI changes; invoke `$polish-uat-loop`.

### 4. Implementation requirements

- Generate/store a written reference prompt and reference for template/scenario controls. Preserve Settings/ordinary Finance navigation, test badge and existing layout while using reusable components, accessible labels and responsive treatment.
- Add real template/version selection, bounded input summaries, capability/prerequisite explanations, reproducibility/provenance, fresh-company recovery and source/result selection/setup. Older runs retain their pinned names/versions.
- Expose supplier scenario selection and only the inputs actually supported by P03; distinguish intended duplicate input from retry and review/exception outcomes from ordinary approved completion. Link retained PDF/message/extraction/duplicate/credit/review records.
- Extend typed client through scenario/template partials; use Shared DTOs, common company transport, cancellation/permission handling and immutable uncertain-request storage. Own lane-local en/sv resources; do not edit P10's customer/Finance components or P11's activity page.
- Mount only these ready capabilities in the parent. Publish reserved final mounting locations for other lanes; the integration owner performs any cross-lane parent additions when the actual backend/UI is ready. No placeholder schedule/payment/reset controls.

### 5. Constraints and preservation rules

Follow the shared contract. UI never approves a business decision or chooses a provider route itself. It shows simulation/provider and generation/time limitations accurately. Do not duplicate R1 wire shapes or lose pending requests on ordinary refresh/company change.

### 6. Acceptance criteria

An owner runs both templates and all supplier cases through their actual APIs/normal records; uncertainty retries the original operation; private data clears on access loss. Fresh-company connection setup remains separate. Desktop/mobile controls are readable, keyboard-usable and localised; ordinary company navigation is unchanged.

### 7. Verification

Owning Web components/typed-client/localisation tests, Web.Contract wire composition, real Chrome/API/services template/fresh/supplier UAT and PDF/ordinary review inspection. Test non-owner/foreign context and desktop/mobile, record defects and fix/recheck them. Controlled versus live mail remains separate evidence.

### 8. Definition of done

The real template/supplier/fresh UI is mounted, functional and browser-verified against its generated reference. Meet the shared definition of done and provide actual component/navigation integration details to P12.

## R2-P10 — Expose financial test setup and customer outcomes

### 1. Title and outcome

Owners can configure the actual simulated/sandbox Finance routes and execute/inspect customer receipt/overdue and approved supplier-payment flows without confusing them with live financial execution.

### 2. Current context

P04 provides test bank/payment APIs, P05 provider test-organisation capability/binding APIs and P07 customer scenario APIs. Existing customer controls/native draft, invoice, approval and bank/reconciliation screens remain ordinary workflow destinations. P10 owns existing customer controls and Finance-specific components/partials; P09 owns the parent and supplier/fresh controls.

### 3. Dependencies

P04, P05 and P07 plus P01. No P08/P11 dependency. Apply the shared contract, `/docs/design.md` reference-first workflow and `$polish-uat-loop`.

### 4. Implementation requirements

- Generate/store a Finance scenario/setup reference before implementation. Extend existing customer controls with partial/full receipt and overdue scenarios, explicit values/dates/reference/account choice and actual prerequisites. Retain draft-only/current approval/issue behaviour.
- Add working setup/capability/revoke views for persisted simulated bank bindings and supported accounting test organisations. Label every result as simulated, verified sandbox/test organisation, unavailable or unverified as appropriate; no live-provider success placeholder.
- Expose bounded payment/feed actions via completed P04 contracts and link ordinary payment batch approval, execution, bank transaction, reconciliation, settlement and receivable/overdue records. Required human decisions remain on normal review screens.
- Use Finance typed-client partials and lane-local en/sv resources. Mount ready components within the P10-owned customer/Finance surface; supply a small final parent/navigation patch instead of editing P09's parent concurrently. Keep secrets out of display and recheck server readiness after changes.
- Preserve original pending-request keys, company/actor scope, cancellation and access-revocation behaviour. Explain unsupported test providers and route to actual available setup, not a fictitious provider wizard.

### 5. Constraints and preservation rules

Follow the shared contract. No paid-state toggle as scenario completion, automatic approval or client sandbox-authorisation flag. Financial simulation/provider acceptance/actual settlement are different evidence. Do not add reset/schedule controls under this lane.

### 6. Acceptance criteria

Partial/full receipts display ordinary reconciled remaining balance, overdue displays normal follow-up, and approved supplier payments show actual simulated adapter/feed/posting evidence. Missing or changed binding/approval refuses execution visibly. Unavailable accounting test organisations stay explicit. Ordinary Finance navigation, en/sv and mobile layouts work.

### 7. Verification

Web components/typed-client/recovery/localisation; actual wire contracts; real browser/API Finance scenario setup, native approval and reconciliation flows, revoked/foreign binding/readiness failures and desktop/mobile. Record provider mode on each evidence packet; actual external test provider UAT requires a supplied authorised environment.

### 8. Definition of done

Finance/customer UI consumes real services, normal record/approval links and truthful capability results with verified responsive flows. Meet the shared definition of done and give P12 completed mounting/evidence details; absent live credentials remain specific gates.

## R2-P11 — Operate schedules and confirmed supported reset

### 1. Title and outcome

Owners can start/pause bounded activity, inspect generated work, preview a supported reset and explicitly confirm/recover it through a working settings surface.

### 2. Current context

P06 has real schedule/time/limit/quiesce APIs and P08 has real reset preview/fence/staged restore/recovery. Existing test controls are Settings workflows. P11 owns a separate activity/reset settings page, its components, Settings hub link and client partials/resources; it must not race on P09's parent or P10's Finance surface.

### 3. Dependencies

P06 and P08 plus P01. P09/P10 may run concurrently. Apply the shared contract and `/docs/design.md` reference-first workflow; invoke `$polish-uat-loop`.

### 4. Implementation requirements

- Generate/store an activity/reset reference and implement a company-scoped owner route such as `/settings/test-company/activity`, discoverable from the P11-owned Settings hub. Consume actual schedule/reset DTOs through typed partials and lane-local en/sv resources.
- Show selected scenario/version, company timezone, cadence/limits, next occurrence, bounded missed-work handling and generated run links. Start/pause/update only supported backend actions; explain already queued/running work separately from stopping future generation.
- Present actual reset preview: managed/preserved records and documents, template/version, mailbox/provider dependencies, irreversible external history, supported scope and blockers. Provide an actual fresh-company alternative for unsupported reset.
- Require deliberate confirmation tied to the current backend preview fingerprint; preview is read-only. Use the real fenced command and show each staged progress/failure/recovery. An uncertain response recovers the same reset identity; never silently creates another destructive request.
- Show remaining fence/lease/reconciliation blockers without implying that closing the modal unpauses workers or recalls mail. Keep stale/foreign preview/access loss handled safely, with proper keyboard/focus/destructive-action accessibility and mobile treatment.

### 5. Constraints and preservation rules

Follow the shared contract. Only disposable approved test data is used for destructive browser acceptance. Do not reset an existing shared company merely to make a screenshot. No provider/mailbox deletion shortcut or frontend override of unsupported dependency checks.

### 6. Acceptance criteria

Schedule start/pause has observable persisted effects and visible pending work. Supported reset preview matches actual managed scope and confirmed execution restores it; changed preview/unsupported dependencies prevent deletion. Interrupted or lost-response reset recovers the same operation. Owner/foreign company checks, responsive layouts and localisation pass.

### 7. Verification

Web/wire tests for confirmed fingerprint, stale/foreign access, uncertain response/recovery and time/limit presentation. Real browser schedule/pause and supported disposable reset/reload/recovery, blocked external/immutable dependency with fresh alternative, ordinary history preservation and mobile. Capture/fix/recheck defects and compare to reference.

### 8. Definition of done

The separate schedule/reset page and Settings entry are mounted and operate completed backends with real confirmation/recovery and UAT evidence. Meet the shared definition of done; give P12 any final main-controls link patch and declared acceptance scope.

## R2-P12 — Integrate all capabilities and decide Release 2 acceptance

### 1. Title and outcome

Deliver an operable, integrated Release 2 with every planned capability, repaired in-scope defects, exact provider/reset support boundaries and a defensible evidence-backed release decision.

### 2. Current context

P01–P11 deliver independent production slices and lane-local verification. Parallel branch completion is not integrated acceptance. R1's G01/G02 live gates remain open under the user's local-only choice. Read all lane evidence, the actual combined migration history and the two-release coverage plan; do not assume a green branch proves another lane's integration.

### 3. Dependencies

P01–P11 integrated production code/contracts and final schema checkpoints. SQL Server, runnable real API/Web/workers/storage and controlled local adapters are required for unaffected verification. Live mailbox/provider test credentials are required only for their authorised acceptance gates. Apply the shared contract and `$polish-uat-loop`.

### 4. Implementation requirements

- Integrate central registration/topic/DbContext/navigation patches under one writer. Verify every delivered handler, guard and reset participant is registered once in its owner and reachable through actual UI/API. No conflicting contract/resource/snapshot variants or functional-looking unavailable controls.
- Exercise all templates, supplier exceptions, customer receipts/overdue, normally approved simulated payments, accounting test capability/binding handling, schedule restart/DST/limits/pause, fresh companies and supported/blocked/interrupted reset through real business surfaces. Check normal record/approval links and generation/provider labels.
- Verify reset against the **combined** P03/P04/P05/P07 data/bindings and P06 schedules, not only the minimal scope P08 started with. Require complete preview/participant coverage for each declared supported configuration; unknown/manual/immutable/external dependencies must refuse before deletion. Fix integration gaps without weakening business constraints or moving required R2 scope into an unnamed later release.
- Upgrade a pre-R1 SQL Server database with retained ordinary/demo/business data through all R1/R2 migrations, and separately upgrade a populated R1 company. Test new/restarted hosts, concurrent occurrences/payments/resets, stale workers/inbox scans, ambiguities and pure reads. Preserve original migration IDs and check pending model changes.
- Maintain a prioritised reproduction/evidence ledger, fix every in-scope implementation defect and rerun its original flow plus the narrow regression. Complete one appropriate broader final build/test pass after fixes.
- Deliver `/docs/testcompany-r2-operations.md`, `/docs/verification/testcompany-r2/acceptance.md` and current status with setup/capabilities, immutable scenario/template definitions, exact limits/time semantics, binding/approval rules, pause/recovery/reconciliation and supported reset/dependency handling. Link each release-plan acceptance criterion to automated/SQL/browser/adapter/actual-provider evidence.
- Carry R1 G01/G02 and each R2 provider gate forward explicitly. Under the current local-only choice, finish all local implementation/UAT and record live gates blocked; do not attempt unauthorised external effects or claim full acceptance. If an authorised test environment is later supplied, verify actual receipts/provider operations separately and update the decision with sanitised references/PDFs/hashes.

### 5. Constraints and preservation rules

Follow the shared contract and preserve the two-release plan. No reset of shared data, bypassed approval, re-sending ambiguous outcomes, deployment/statutory assertion from test results, or fabricated provider acceptance. Account for all planned R2 scope, including supported in-place reset and the complete simulated baseline.

### 6. Acceptance criteria

Every R2 criterion has implemented observable behaviour and evidence, or an exact externally blocked acceptance gate with unaffected work complete. No in-scope product defect is deferred. Simulation is complete/useful without live bank credentials; unsupported accounting test environments are visible. Supported reset works safely across integrated participants; unsupported dependencies block before deletion. Ordinary/legacy/R1 regressions pass.

### 7. Verification

Final owning automated suites, SQL upgrades/restart/concurrency/generation checks, API/Web/wire builds, mandatory reference comparison and real desktop/mobile UAT of every scenario/schedule/reset choice. Verify actual provider tests only where authorised/configured and record them independently from simulation. Use tracked hosts and disposable databases; retain exact compiled/code identities and meaningful evidence.

### 8. Definition of done

All R2 implementation and unaffected verification/docs are complete with an explicit release decision. Full acceptance is claimed only when required R1/R2 gates pass; otherwise deliver the completed local implementation and exact outstanding provider/environment evidence without relabelling it accepted.

## Coverage and acceptance ownership

| Release 2 requirement | Implementation | Integrated acceptance |
|---|---|---|
| Shared authority/generation/idempotency/fence and old R1 compatibility | P01, each owning lane | P12 |
| Supplier normal/duplicate/missing reference/high value/credit/overdue | P03; UI P09 | P12, real receipt evidence separate |
| Partial/full customer receipts and overdue follow-up | P04/P07; UI P10 | P12 |
| Approved supplier payments, booked test feed, ordinary posting/reconciliation | P04; UI P10 | P12, explicit simulated baseline and any actual sandbox separate |
| Accounting dedicated test organisation or visible unavailable provider | P05; UI P10 | P12, provider-specific binding/evidence |
| Restart-safe bounded schedules, DST/catch-up, pause/queued work | P06; UI P11 | P12 |
| Immutable selectable versions and fresh companies for all templates | P02; UI P09 | P12 |
| Scenario/time/provenance/ordinary-record/readiness observations | Each lane; P09–P11 UI | P12 |
| Managed reset preview, confirmation, supported restoration, preserved audit | P01/P02/P06/P08 with owning participants; UI P11 | P12 |
| Stale worker fencing, mailbox reingestion, interrupted reset, unsupported external dependencies | P01/P08 and each owning participant | P12 |
| EF authoritative combined history and ordinary/demo/R1 data retention | Each serial schema checkpoint | P12 |
| Operating instructions, precise limits and provider/reset evidence matrix | Each lane handoff | P12 |
