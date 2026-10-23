# P08 integrated acceptance and release decision

Date: 2026-10-13. Checkout: `C:\Users\Johan\source\repos\Virtual Company`, branch `main`, base `198bb02d0e381fb3328f9b23abcf7fbe0697872d`. P01–P08 work remains uncommitted in the shared checkout.

**Decision: implementation and local integrated acceptance complete; full Release 1 acceptance is blocked on live supplier ingestion and customer recipient receipt.** The user explicitly selected “Use local checks; record live gates as blocked.” No configured live acceptance URL, controlled live connections/credentials or live receipt evidence was supplied. All local work is complete; live verification remains outside the selected scope. The controlled transport is explicitly labelled in the UI/evidence and is not a deployed provider result. Deployment and statutory approval are not established by this task.

Operate the implementation using [the operations guide](../../testcompany-r1-operations.md); resume planned future work using [the Release 2 handoff](release2-handoff.md). This decision supersedes earlier prompt-by-prompt local checkpoints without changing their provider evidence boundaries.

## Product profile and evidence packets

Local Blazor Web on 5153, disposable API/TestServer proxy on 5224, registered real outbox processing, real onboarding/Finance/approval/policy/selection services, controlled test mail transport/storage/extraction. Owner: development identity `p04-owner`. Ordinary seed company: `04040404-0404-0404-0404-040404040404`. Browser: installed Chrome via Playwright, desktop 1440×1000 and mobile 390×844. API/UAT and Web builds succeeded; Windows DPAPI/EventLog required the Web host to run under the normal user context. The in-app browser adapter limitation recorded in P05 remains; no native companion acceptance is claimed.

The full browser sequence runs through `scripts/testcompany-release1-uat.cjs`, which preserves separate P05/P06/P07 state files in a new evidence directory and uses one company for supplier/customer work. Its subordinate scripts now accept `TESTCOMPANY_UAT_EVIDENCE`, preserving earlier evidence. Each session uses its own disposable host/data; state from a stopped host is historical evidence only.

| Flow | Preconditions and real surface steps | Expected / observed | Evidence |
|---|---|---|---|
| F01 create/select/identity | Owner creates via `/test-companies/new`, confirms and opens ordinary selected company controls | Own persistent test identity, badge, protected defaults / passed | `p08-browser/p04-created-controls.png`; API/SQL creation tests |
| F02 population/configuration | Explicit Jan 2026 dates; controlled one-time storage failure; refresh run and inspect ordinary links; configure sender/destination in actual controls | Retry visibly resolves without duplicate baseline; exact policy persists / passed | `p04-population-retry.png`, `p04-population-completed.png` inside `p08-browser/`; API policy/population cases |
| F03 supplier ingestion/approval | Configure disposable mailboxes; request PDF send through UI; open ordinary bill inbox; review retained PDF/totals and approve; observe same run | Actual ordinary receipt/extraction and approved Finance bill, no generator bill insertion / passed with controlled transport | `p08-browser/p08-supplier-completed.png`, `p05-ordinary-approved-bill.png`, `p05-representative-supplier.pdf` |
| F04 customer drafts/delivery | Same company; two drafts only; open normal draft; explicit UAT accounting/sender setup; request delivery; approve current invoice in ordinary Work; resume and download issued PDF | Draft-only does not issue/send; approval pauses issue; immutable issued PDF and provider acceptance / passed with controlled transport | `p08-browser/p06-drafts-only.png`, `p06-ordinary-approval.png`, `p08-customer-completed.png`, `p06-issued-customer-invoice.pdf` |
| F05 fresh company/preserved history | From source, confirm another named company/date window; wait for linked population; select target; verify no copied permissions/connections; return via dropdown and reopen original bill/invoice | New IDs/baseline; old approved bill and issued invoice remain inspectable / passed | `p08-browser/p08-fresh-completed.png`, `p07-new-company-controls.png`, `p08-original-issued-invoice.png`; composed/SQL fresh tests |
| F06 responsive and ordinary company | Mobile controls with no horizontal overflow; select ordinary seed company and open settings | Readable stacked controls; ordinary company has no test badge / passed | `p08-browser/p07-mobile-fresh.png`, `p08-mobile-customer-completed.png`, `p08-ordinary-company.png` |
| F07 denial/recovery | Composed real dispatchers with changed policy/owner/account, foreign IDs, interrupted commits and lost send response; SQL concurrent/restarted hosts | Denied before provider; retained identities; uncertain sends not blindly resent / passed | API regression, SQL and Finance SQL TRX files below |

Final [integrated browser state](evidence/p08-browser/p08-integrated-state.json) records original/fresh company and ordinary record identities, zero final browser errors, controlled transport and both live receipt flags as unverified. [Compiled hashes](evidence/p08-browser-builds.json) identify the exact Operations/Finance/Mailbox/Web assemblies. All final captures were visually inspected; the existing [customer reference](../../design/references/test-company-customer-invoices-reference.png) and [fresh reference](../../design/references/test-company-fresh-reference.png) remain the layout targets. P08's production edits are small presentation repairs, not a new screen.

Both PDFs were rendered with Poppler and inspected: [supplier rendering](evidence/p08-browser/p08-supplier-pdf.png), [customer rendering](evidence/p08-browser/p08-customer-pdf.png). Each is one page without clipping/overlap. Supplier retained totals are 1505.00/376.25/1881.25 SEK; customer issued totals are 1000/250/1250 SEK and number `TEST-2026-000001`. [Artifact hashes](evidence/p08-pdf-hashes.json) retain the local PDFs' SHA-256 values. Composed tests verify attachment bytes against downloaded artifacts. These are local retained artifacts, not PDFs received from a live external mailbox.

## Release 1 acceptance matrix

Numbered criteria refer to [the release plan](../../../testcompany-releaseplan.md). Supporting coverage rows also cover every item in P08's prompt coverage table.

| Requirement | Automated evidence | SQL Server evidence | Browser evidence | Live / final disposition |
|---|---|---|---|---|
| R1-1 ordinary onboarding, owner, persistent selection, tenant rejection | `TestCompanyProvisioningTests`, `CompanyOnboardingIntegrationTests`, company selection / API regression | `TestCompanySqlServerTests.Concurrent_requests_recover_same_company_and_new_host_rehydrates_selection_and_profile` | F01/F06 | Locally accepted; deployment persistence remains environment-specific |
| R1-2 versioned template, seed, sizes/dates, ordinary customers/suppliers/catalog/balances/history, replay | `TestCompanyPopulationTests`, including all sizes, reproducibility, additional history, pure reads and failures | `TestCompanyPopulationSqlServerTests` | F02, ordinary draft/record screens | Locally accepted; historical fixture preparation is labelled |
| R1-3 supplier PDF, receipt, normal ingestion/extraction/review/approval without direct generator insertion | `TestCompanySupplierBillTests.Real_pdf_goes_through_ordinary_ingestion_then_authorised_review_promotes_the_bill` and extraction/rejection/recovery cases | `TestCompanySupplierBillSqlServerTests` | F03, retained PDF / approved bill | **G01 blocked:** live SMTP + physical receiver + extraction/storage acceptance and received-PDF correlation |
| R1-4 customer draft, exact approval, atomic issue/posting/PDF/email; missing approval pauses | `TestCompanyCustomerInvoiceTests`, Finance invoice/render/accounting/approval suites | `TestCompanyCustomerInvoiceSqlServerTests`; Finance posting SQL | F04, native draft/approval/issued detail / PDF | **G02 blocked:** live provider submission and controlled customer inbox/PDF receipt; statutory readiness is environment-specific |
| R1-5 revoked destination stops queued/retried sends while internal work continues | `TestCompanyPolicyTests.Internal_notifications_dispatch_but_queued_email_and_payments_stop_when_policy_is_revoked`; supplier/customer revoked policy and binding cases | Policy competing-update test; customer dispatch SQL | Real permission form in F02; destructive/ambiguous cases use composed controlled dispatch | Locally accepted policy boundary; no uncontrolled live failure injection |
| R1-6 restart/concurrent claims/idempotency, ambiguity/reconciliation | Customer/supplier lost-response tests, population interruption and fresh mapping-crash tests | All 8 API SQL cases plus atomic ledger SQL | F02 retry/progress; same-run resume/observe in F03–F05 | Locally accepted; an ambiguous external result still needs actual provider reconciliation |
| R1-7 fresh company, isolated IDs/readiness and preserved old history | `TestCompanyFreshTests`, result owner denial and shared IMAP alias denial before provider read | `TestCompanyFreshSqlServerTests` | F05 | Locally accepted; live mailbox setup for any new company requires G01/G02 |
| Test badge, owner controls and server authorisation | Provisioning/population/policy/non-owner/foreign-ID matrix; typed wire tests | Current owner checks during creation/recovery | F01/F05/F06 | Locally accepted |
| Unsupported finance/accounting/provider execution visibly blocked | P02 actual direct provider boundary tests and P06 unsupported preferred/electronic route cases | Current policy persisted through upgrades | Controls show unsupported actions; no functional schedule/reset buttons | Locally accepted; banking/accounting execution remains R2 |
| Durable runs, provenance/audit, actual records, failures/readiness | Run/step mapping, approved bindings, pure reads and exhaustion tests | Relational indexes/claims/upgrades and recovery | F02–F05 actual links/status/approval/setup | Locally accepted |
| Complete upgrade with existing data preserved; no pending EF model | Strengthened P01 SQL upgrade test stores pre-feature cash account and restarts | Pre-P01 → all six R1 migrations; ordinary/sales-demo metadata and balance retained | Browser host uses SQLite only, not deployment proof | All SQL checks passed; Docker/deployed SQL not independently executed |
| Ordinary companies and legacy sales demos preserved | Onboarding/selection, `DemoScenarioServiceTests`, demo migration/policy regressions, DI/wire architecture tests | Pre-feature ordinary/demo preservation | F06 normal selection/no badge | Locally accepted |
| Reference, localisation, responsive UI and defect closure | English/Swedish completed-record/step rendering and non-server timezone regression; presentation formatter DST/fallback checks | Not applicable | F04/F06; final screenshots below | Locally accepted |
| Operations guide, precise evidence and R2 boundary | This matrix, [operations](../../testcompany-r1-operations.md), [handoff](release2-handoff.md) | Exact migrations/commands recorded | Repeatable isolated browser runner | Delivered; live gates remain explicitly open |

## Prioritised defect ledger

Affected source company is `c1a8b50b-b6f4-43cc-af06-693bfa0c2c5c`; customer run is `8892eda2-ee8c-44be-a3cc-ee3b31d68125`. Baseline: [before](evidence/p08-browser/p08-customer-before.png). Final: [after](evidence/p08-browser/p08-customer-completed.png).

| ID / severity | Reproduction; expected / actual | Owner and repair | Acceptance / regression | Disposition |
|---|---|---|---|---|
| P08-UAT-01 / P2 | Complete delivery, inspect recorded accounting result; expect readable Ledger entry, actual `TestRecord_ledger_entry` | Web Common English/Swedish missing record label added | Real completed-record component in en/sv and final browser text/image | Verified |
| P08-UAT-02 / P3 | Inspect completed invoice step; expect Customer invoice 1, actual `invoice_01` | Customer controls project retained key to localised ordinal heading; wire/storage key retained | Same component tests assert both headings; browser checks human-readable heading | Verified |
| P08-UAT-03 / P2 | Compare supplier/population and customer run headers; expect shared timezone/culture, actual customer uses server-local conversion (16:07 versus 14:07) | Customer uses existing `ILocalDateTimeFormatter`, matching other controls | Real formatter with New York context asserts 07:00 for 12:00 UTC, en/sv; formatter DST/fallback suite; final browser | Verified |
| P08-HARNESS-01 / diagnostic | Read review heading before asynchronous history load; assertion incorrectly reported missing source history | Wait for actual saved review record; allow interactive Blazor hydration before captures | Original bill history and issued invoice reopen successfully without a new request | Verified harness repair; no product data loss |

No in-scope product defect remains open from this session. Live gate failures are environmental acceptance blockers rather than silently deferred code fixes.

## Final checks and commands

**185 distinct tests passed.** Authoritative final files are the seven rows below. Initial focused reruns overlap these tests. The Finance matrix initially skipped its SQL case because its connection variable was unset; that exact case subsequently passed in `p08-finance-sql.trx`, so no required local SQL case remains unexecuted.

| Final suite | Result | Evidence |
|---|---|---|
| API feature/ordinary/demo/DI/wire regression matrix | 100 passed | `evidence/p08-api-regressions.trx` |
| Finance draft/calculation/issue/posting/render/delivery | 42 passed; initial SQL skip closed below | `evidence/p08-finance.trx` |
| Web feature/mailbox/localisation/approval/date presentation | 28 passed | `evidence/p08-web.trx` |
| Real API/Web typed contract | 1 passed | `evidence/p08-wire.trx` |
| Mailbox owning polling/manual/connected regressions | 5 passed | `evidence/p08-mailbox.trx` |
| Full R1 API SQL upgrade/concurrency/restart matrix | 8 passed, no skips | `evidence/p08-sql-server.trx` |
| Finance atomic numbering, rollback, idempotency, tenant keys and immutability on SQL | 1 passed | `evidence/p08-finance-sql.trx` |

```powershell
dotnet test tests/VirtualCompany.Api.Tests --no-restore -m:1 --filter 'FullyQualifiedName~TestCompany&Category!=SqlServer'
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --filter '(FullyQualifiedName~TestCompany|FullyQualifiedName~DemoScenario|FullyQualifiedName~CompanyOnboarding|FullyQualifiedName~CompanySelection|FullyQualifiedName~DependencyInjectionArchitecture|FullyQualifiedName~WireContractAuthority)&Category!=SqlServer'
dotnet test tests/VirtualCompany.Finance.Tests --no-restore -m:1 --filter 'FullyQualifiedName~CustomerInvoice|FullyQualifiedName~StatutoryDocument|FullyQualifiedName~AccountingPosting'
dotnet test tests/VirtualCompany.Web.Tests --no-restore -m:1 --filter 'FullyQualifiedName~TestCompany|FullyQualifiedName~LocalizationQualityGate|FullyQualifiedName~MailboxProviderSetupSurface|FullyQualifiedName~ApprovalPresentationFormatter|FullyQualifiedName~PresentationFormatterTests'
dotnet test tests/VirtualCompany.Web.Contract.Tests --no-build --no-restore --filter FullyQualifiedName~TestCompanyControlsWireContractTests
dotnet test tests/VirtualCompany.Infrastructure.Mailbox.Tests --no-build --no-restore --filter 'FullyQualifiedName~StandardMailboxInboundSyncBackgroundServiceTests|FullyQualifiedName~ManualInboxBillScan|FullyQualifiedName~ConnectedMailboxInboxScan'
# Set VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION for an authorised disposable-test SQL host:
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --filter 'FullyQualifiedName~TestCompany&Category=SqlServer'
dotnet test tests/VirtualCompany.Finance.Tests --no-build --no-restore --filter FullyQualifiedName~AccountingPostingSqlServerIntegrationTests
dotnet build tests/VirtualCompany.Workspace.Uat --no-restore -m:1
dotnet ef migrations has-pending-model-changes --no-build --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api
node scripts/testcompany-release1-uat.cjs
git diff --check
```

API/Web composed test builds and UAT build succeeded with zero errors. No new schema was needed in P08; EF has no pending model changes. LocalDB registry access failed in the normal sandbox, so already-built SQL tests ran under the authorised Windows user context, using isolated GUID databases. Both API and Finance SQL runs restored LocalDB to its original stopped state. Owned browser hosts are stopped after evidence capture. Normal workspace compilation remained sandboxed. Existing package-feed/compiler/model warnings remain; unavailable NuGet vulnerability metadata is not a passed security audit. Logs are under `artifacts/testcompany-p08/`.

## Open gates and exact completion procedure

| Gate | Missing evidence / prerequisites | Completion |
|---|---|---|
| G01 live supplier | Configured authorised environment URL; dedicated supplier SMTP and isolated Finance receiving mailbox; credentials stored normally; durable storage and working normal extraction/agent configuration; actual provider/message/attachment receipt | Follow operations supplier flow once; retain sanitised submission and actual inbox message, received PDF/hash, ordinary extraction/approval/bill references; compare retained input and received attachment |
| G02 live customer | Same environment's valid ordinary accounting/statutory readiness; dedicated Finance SMTP; approved controlled customer address; actual provider acceptance and recipient mailbox access | Run ordinary draft/current approval/issue/render/send; separately inspect recipient inbox; retain received PDF/hash/number/dates/totals and approval/delivery correlations |

Provider submission and recipient receipt must be distinct matrix entries. Do not copy production mailbox secrets into a fixture, invoke a real payment/accounting provider, or re-send an uncertain action to fill a missing evidence cell. After G01/G02 pass, update this decision with the actual environment/build and evidence. Deployment/native companion/statutory sign-off remain separate from this software-local verification; no acceptance is inferred for them.
