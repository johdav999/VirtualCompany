# Test company Release 2 handoff

Updated 2026-10-13. This is an evidence-backed handoff, not authority to expand Release 1 or to claim its open live gates have passed.

Continue with [the R2 implementation prompt pack](../../../testcompany-r2-prompts.md): one shared foundation, five parallel backend lanes, dependent customer/reset work and three separate UI lanes, followed by integrated acceptance. The pack is planning material; it does not mark R2 implemented or close the R1 live gates.

## Checkout and release state

Work in `C:\Users\Johan\source\repos\Virtual Company`, branch `main`, base `198bb02d0e381fb3328f9b23abcf7fbe0697872d`. P01–P08 are uncommitted in this shared working tree. A new checkout of the base commit will not contain the implementation. Preserve existing changes; inspect current status before continuing. [Uncommitted implementation inventory](evidence/p08-uncommitted-files.txt) names actual source/test/script/reference/prompt paths at handoff. Verification documents/evidence also live under this directory and must travel with the implementation.

Release 1 feature implementation, local integrated UI and SQL checks are complete, with 185 distinct passing checks and the final browser defect ledger closed. **Release 1 is not fully accepted:** live supplier receipt/extraction and controlled customer recipient receipt remain G01/G02 in the [P08 matrix](p08-integrated-acceptance.md). The user explicitly selected local checks with live gates recorded as blocked; no live environment URL/connection evidence was supplied. Resolve these before treating Accepted Release 1 as a Release 2 prerequisite. [Operations guide](../../testcompany-r1-operations.md) is the setup/recovery authority for the implemented features.

## Actual extension points

| Capability | Contracts / implementations / important state |
|---|---|
| Provisioning | Shared `CreateTestCompanyRequest`, `CreateTestCompanyResult`, `TestCompanyProfileDto`; Application `ITestCompanyService`; Operations `TestCompanyService`, ordinary `CompanyOnboardingService`; Domain `Company.IsTestCompany`, `TestCompanyProfile` |
| External policy | Shared `UpdateTestCompanyPolicyRequest`, `TestCompanyPolicyDto`; Operations `ITestCompanyPolicyService` / `TestCompanyPolicyService`; Platform `ITestCompanyExternalActionGuard` / `TestCompanyExternalActionGuard`; relational `TestCompanyActionPolicy`, approved recipient and connection binding |
| Template/population | Application `TestCompanyPopulationTemplateV1`, `ITestCompanyPopulationService`, `ITestCompanyPopulationDispatcher`, `ITestCompanyFixtureService`; Operations `TestCompanyPopulationService`/dispatcher; Finance `TestCompanyFixtureService`; Domain `TestCompanyRun`, `TestCompanyRunStep`, `TestCompanyRunRecord` |
| Supplier | Shared `SendTestCompanySupplierBillsRequest` and run/setup DTOs; Operations `TestCompanySupplierBillService`/dispatcher; Finance `TestCompanySupplierInvoiceRenderer`; Mailbox `TestCompanySupplierMailboxGateway`, ordinary scanners and `TestCompanyReceivingMailboxIsolation` |
| Customer | Shared `GenerateTestCompanyCustomerInvoicesRequest` and run/setup DTOs; Finance `TestCompanyCustomerInvoiceService`/dispatcher, ordinary draft/accounting/approval/render/delivery services; sender bound on `CustomerInvoiceEmailDelivery` |
| Fresh company | Shared `CreateFreshTestCompanyRequest`, `FreshTestCompanyOperationDto`; Operations `ITestCompanyFreshService` / `TestCompanyFreshService`; source `fresh_company` run, committed P01 profile and mapped target population |
| UI/HTTP | API `TestCompaniesController`, `TestCompanyPoliciesController`, population/supplier/customer/fresh controllers; Web `TestCompanyApiClient`, `TestCompanyControls`, supplier/customer/fresh components, `test-company-controls.js`; ordinary onboarding/selection, approval and Finance record routes |

The exact six migration IDs and configuration/route usage are in the operations guide. Keep the existing full EF history and snapshot. P08 introduced no migration. Retain capability ownership and Application contracts; do not introduce sibling Infrastructure references, a generic scenario manager or a second UI/provider stack.

Relevant P08 production edits are `TestCompanyCustomerInvoiceControls.razor` and Common English/Swedish resources: ledger label, readable invoice ordinal and shared company timestamp formatter. Tests add en/sv/non-server timezone rendering and strengthen `TestCompanySqlServerTests` to retain an ordinary cash account across pre-feature→current upgrade/restart. `scripts/testcompany-release1-uat.cjs` integrates the earlier controlled browser flows; four earlier scripts now accept a separate evidence directory. Their fixture connections are `.invalid`, not live credentials.

## Verified invariants to retain

- Creation is disabled by checked-in default; protection is atomic with ordinary onboarding and active owner membership. Test and legacy sales demo identities remain distinct; ordinary/legacy behaviour survives regressions and migration.
- Initial email permissions are empty. Exact destinations, current sender bindings and current policy owner are checked at enqueue/execution/retry; generic email permission never grants financial execution or a business approval.
- Immutable `fictional-services/1` inputs produce bounded real company records and a persisted product catalog. Historical shortcuts stay labelled; they do not simulate mailbox receipt or mark invoices paid.
- Stable business keys, relational checkpoints, SQL locks/concurrency and EF retry-strategy transactions prevent duplicate company/draft/issue/submission under concurrent/restarted workers. Reserved/ambiguous sends cannot be blindly requeued.
- Supplier generator stores/sends its PDF; ordinary scanning, hash correlation, extraction and authorised review produce the bill. Customer issuance uses current exact-version approval and ordinary accounting, immutable issued PDF and durable sender-bound email.
- Fresh operation checks source/result access separately and retains the committed P01 identity before population. No provider secrets/memberships/approvals/cursors are copied. Receiving scans reject shared physical mailboxes involving a test company, including IMAP aliases.
- P07 recovery adds at most three owner-authorised five-attempt batches to an unfinished terminal population step, preserving cumulative attempts and completed records. It is not a general scheduler or reset mechanism.
- Display timestamps use existing culture/timezone formatting; business dates and real UTC retry/provider time remain distinct. There is no universal simulated clock.

Evidence layers: API regression 100; Finance 42 plus separately passed ledger SQL 1; Web 28; wire 1; Mailbox 5; API SQL 8; one real integrated browser session. The initial Finance SQL skip is closed by `p08-finance-sql.trx`. Final source company retains approved supplier review and issued customer invoice after fresh creation; the ordinary company remains selectable without a test badge. Exact local IDs/hashes/PDFs/captures are in `evidence/p08-browser/` and `p08-browser-builds.json`. Disposable data is gone after host cleanup; it is not an operational environment to resume.

## Planned Release 2 scope and dependencies

Preserve the full two-release scope in [testcompany-releaseplan.md](../../../testcompany-releaseplan.md); none of these capabilities was implemented opportunistically in P08:

1. Supplier duplicate, missing purchase reference, unusually large amount, credit-note and overdue scenarios; customer partial/full payment and overdue scenarios. Supplier exceptions still enter actual email/normal review; receipts must enter ordinary bank transactions/reconciliation rather than directly changing paid status.
2. Dedicated provider sandboxes or clearly identified simulated bank/payment adapters, ordinary payment approval/posting/reconciliation and accounting-provider test organisations. Release 1's external financial/provider writes remain blocked until supported adapters and exact bindings are defined and verified. Distinguish adapter evidence from live sandbox evidence.
3. Durable bounded schedules with timezone/cadence/count limits, restart-safe occurrence identity, concurrent claim protection, bounded catch-up and pause that explains queued/running work. Pausing does not recall sent mail. Existing `CompanySimulationService` is scoped Finance support, not a universal provider clock.
4. Multiple immutable versioned templates, retained provenance and compatibility rules for earlier populations. Do not mutate `fictional-services/1` to hide differences; allocate a new version/executor.
5. Managed in-place reset with a documented supported scope, execution fencing and dependency checks before any deletion. Cover documents, stale workers, mailbox cursors/reingestion, connections and external-state reconciliation; preserve audit. Interrupted resets must resume or fail visibly. Unsupported dependencies must block before destructive work and offer the existing fresh-company alternative. Emails/payments already executed cannot be undone by reset.

Before these changes: close G01/G02, identify approved test organisations/adapters, decide supported reset ownership/external-state scope, retain schema/worker invariants and use the repository's architecture/design/test rules. Required verification expands to scenario outcomes, provider binding, bank-feed reconciliation, schedule concurrency/restart/timezone/catch-up, reset isolation/fencing/interruption/reingestion and R1→R2 SQL upgrades. UI additions require the mandatory generated reference workflow. No functional-looking R2 schedule/reset controls are currently exposed.
