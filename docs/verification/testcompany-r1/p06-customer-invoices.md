# P06 customer invoice implementation and acceptance

Date: 2026-10-13. Checkout: main, base `198bb02d0e381fb3328f9b23abcf7fbe0697872d`, with uncommitted P01–P06 changes. P06 is implemented; live mailbox/recipient acceptance remains open.

## Operation and setup

Open Settings → Test company controls in a populated persistent test company as an active owner. Customer invoices offers **Drafts only** and **Deliver after approval**. Count is bounded to 1–5, with an explicit customer, seed, line description, quantity, price, tax rule/classification/evidence, issue and due dates. Currency comes from the company. The retained parameters and operation key are immutable; an uncertain browser response retains the original request in user/company-scoped session storage.

Drafts only uses `ICustomerInvoiceDraftService.CreateAsync` and normal calculation. It creates actual native drafts, with no issued documents, numbers, PDFs or email. Invalid calculation leaves a visible validation wait; edit/recalculate the ordinary draft and resume the original run. The seed is retained in deterministic source references; explicit line values are preserved without hidden price changes.

Delivery requires these ordinary prerequisites:

1. A customer billing profile matching the company currency and normal credit/address rules.
2. A compatible accounting pack, posting accounts/roles and ordinary setup readiness. The population's country-neutral pack deliberately does **not** support statutory invoice issuance. Do not auto-attest the fictional baseline. Complete the normal accounting setup using the intended environment's valid identity and configuration.
3. A document series covering the invoice date, an open fiscal period covering its accounting date, and an active voucher series. Select these explicitly. Configure a missing voucher series through ordinary accounting administration.
4. An active Standard Email Finance connection capable of sending PDF attachments. Approve its actual binding and the exact controlled destination in test email permissions.
5. Ordinary human approval of each current saved invoice version. The worker requests approval only when the other readiness blockers are resolved and no approval exists. Rejected, cancelled, expired or stale approvals wait for normal draft correction/submission and a new valid decision. Resume does not approve an invoice or replace a rejected approval.

For the checked-in Swedish statutory candidate's domestic 25% scenario, select its `se_domestic_sales_25` rule, `standard_goods_or_services` classification, and explicitly supply `operator_classified_domestic_standard_25` evidence when that classification is correct. This is configuration guidance for the implemented engineering scenario; its existing unvalidated statutory notice remains authoritative.

The workflow uses normal atomic issue/posting, the immutable issued snapshot and `native-invoice-pdf-2026.1` rendering, then ordinary email delivery to the retained approved destination. It uses the explicitly selected Finance sender. Electronic/preferred provider paths remain protected by P02; P06 queues only the supported email route. All normal invoice, approval and PDF links retain company scope; Finance links select the operational source.

**Completed delivery means provider acceptance.** The UI shows the actual provider reference and explicitly says recipient receipt has not been verified. It does not mark invoices paid or execute a payment/accounting provider.

## API and ownership

Owner-authorised, company-scoped `/api/test-companies/{companyId}/customer-invoices`:

- `GET setup`: real customers, Finance senders, document series, periods, voucher codes, tax rules and approved recipients.
- `POST`: persist a run and its durable instruction, return 202; no request-handler email.
- `GET`: last 50 customer-invoice runs and linked actual records.
- `POST {runId}/resume`: enqueue recovery of the original run.
- `GET {runId}/pdf/{stepKey}`: owner-authorised normal issued-artifact download.

Wire DTOs live in Shared; contracts live in Application; Finance owns orchestration through existing Finance contracts. Operations dispatches `company.test_customer_invoice.requested` through the Application dispatcher. No sibling infrastructure reference was added. The existing P03 relational runs/steps/records are reused with kind `customer_invoice`, version `customer-invoice/1`.

Stable keys bind draft creation to run/step, approval and issue to the saved version/hash, rendering to the issued snapshot/template/locale, and email to the run/step. Owning commands commit before checkpoints; an interrupted checkpoint recovers their actual IDs. SQL session locks serialize the company lifecycle across individual owning-command transactions; durable leases and operation uniqueness retain recovery protection. Automatic observation is bounded to 30 minutes; manual resume handles later setup/approval completion.

The worker rechecks the initiating owner. Actual email execution independently rechecks owner membership, selected connection, P02 destination/binding policy and stored PDF hash. SMTP claims commit a reconciliation checkpoint **before** transport execution. Concurrent claims cannot both send; interruption or a lost response never blindly resends. Legacy records left in `sending` also require reconciliation. Known provider rejections retain ordinary failure/retry classification.

Durable instruction exhaustion is projected as an operator-visible wait with repair/resume guidance. Queries never render, issue, scan or send. A terminal owner-loss run stays failed. Restore permissions/setup and inspect ordinary records; an uncertain submission requires Sent-folder and recipient investigation rather than generating a new delivery identity.

## Migration and lifecycle repairs

`20261013122016_BindCustomerInvoiceSenderP06` adds nullable `sender_connection_id` to `customer_invoice_email_deliveries`. Earlier deliveries retain null and their ordinary sender selection. Attempts is an EF concurrency token; no new SQL column is needed for that token. The snapshot is updated. SQL Server and Docker SQL Server use the same migration.

P06 also repaired defects exposed by the real lifecycle:

- Native issue resolves the tax account from calculated line tax roles; zero-tax issue does not require a nonexistent generic tax account. The supported native path rejects multiple distinct output tax roles explicitly.
- Issuance stores accounting tax facts as the owning reader's object shape, including retained evidence. Legacy evidence arrays remain readable without rewriting issued history or inventing missing facts.
- Issued drafts cannot be edited/discarded through the service.
- Native draft approval review shows actual totals, dates, lines, saved version/hash and a company-scoped draft link, with an issuance title. Its handler does not enable generic approval creation; native submission retains ownership and exact-version decision checks.
- Update/submission/issue transactions run inside EF execution strategies, matching production SQL Server retry configuration.
- Ordinary customer email dispatch binds sender/recipient replay identity and reserves uncertain submission before the provider call.

## Verification and UAT

Final authoritative results: `p06-api.trx`, `p06-finance.trx`, `p06-web.trx`, `p06-wire.trx`, and `p06-sql-server.trx` in [evidence](evidence). Intermediate `p06-debug.trx` and initial/second browser states are diagnostic history, not acceptance.

| Final check | Result |
|---|---|
| Composed API lifecycle/policy/approval/delivery/supplier regressions | 55 passed |
| Finance draft/accounting/posting/statutory/render/delivery policies | 42 passed; 1 existing SQL-dependent case skipped |
| Web controls/client/accounting/localisation/approval presentation | 24 passed |
| Real API/Web controls wire contract | 1 passed |
| SQL Server upgrade, production retry strategy, concurrent claims and independent recovery | 1 passed |
| API, Web and disposable UAT host builds | 0 errors; existing NuGet/model/nullable warnings remain |
| EF pending-model check and whitespace check | Clean |

123 distinct tests passed across the final TRX files. Commands used:

```powershell
dotnet test tests/VirtualCompany.Api.Tests --no-restore -m:1 --filter 'FullyQualifiedName~TestCompanyCustomerInvoiceTests|FullyQualifiedName~CustomerInvoiceDraftApi|FullyQualifiedName~CustomerInvoiceDeliveryApi|FullyQualifiedName~CustomerInvoiceAccountingApi|FullyQualifiedName~ApprovalTargetHandler|FullyQualifiedName~TestCompanyPolicyTests|FullyQualifiedName~TestCompanySupplierBillTests'
dotnet test tests/VirtualCompany.Finance.Tests --no-restore -m:1 --filter 'FullyQualifiedName~CustomerInvoice|FullyQualifiedName~StatutoryDocument|FullyQualifiedName~AccountingPosting'
dotnet test tests/VirtualCompany.Web.Tests --no-restore -m:1 --filter 'FullyQualifiedName~TestCompany|FullyQualifiedName~FinanceApiClientCustomerInvoice|FullyQualifiedName~CustomerInvoiceAccountingSurface|FullyQualifiedName~LocalizationQualityGate'
dotnet test tests/VirtualCompany.Web.Contract.Tests --no-restore -m:1 --filter FullyQualifiedName~TestCompanyControlsWireContractTests
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --filter FullyQualifiedName~TestCompanyCustomerInvoiceSqlServerTests
dotnet build src/VirtualCompany.Api --no-restore -m:1
dotnet build src/VirtualCompany.Web --no-restore -m:1
dotnet build tests/VirtualCompany.Workspace.Uat --no-restore -m:1
dotnet ef migrations has-pending-model-changes --no-build --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api
node scripts/testcompany-customer-invoices-uat.cjs
node scripts/testcompany-customer-invoices-final-captures.cjs
git diff --check
```

SQL execution requires `VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION` pointing at an authorised disposable-test SQL Server host. Compile in the normal sandbox; LocalDB execution required the normal Windows user's integrated registry/database access. NuGet vulnerability-feed warnings reflect restricted feed access; they are not validation success for package vulnerabilities.

Tests cover real draft-only calculation; count/key conflicts; incomplete readiness; ordinary approval/rejection/stale edits; atomic issuance, snapshot/PDF and normal invoice detail reads; legacy tax evidence; execute-time owner and policy revocation; uncertain SMTP response without resend; unsupported electronic/preferred routes; request checkpoint interruption; tenant scope; typed Web recovery and normal links; localisation; scoped approval-handler ownership; real Web/API wire composition.

The SQL test upgrades P05 to P06 with existing company data retained, enables the same SQL retry strategy as production, concurrently requests the same run, interrupts after draft commit before its checkpoint, recovers on an independent host, and concurrently dispatches an email whose response is lost. It asserts one draft per action, one number/issued document, one SMTP submission and no restart resend. It uses disposable GUID databases and restores LocalDB to its original stopped state.

Product profile: local Blazor Web/API, active owner `p04-owner`, disposable in-memory company, real Finance/approval/outbox/storage services, **controlled test transport only**. Web ran on 5153, disposable API proxy on 5224; production data/providers were untouched. Tracked hosts are stopped after verification. Browser automation uses installed Chrome and Playwright. Windows DPAPI/EventLog access required the Web host to run under the normal user context. The in-app browser adapter remains unavailable as recorded in P05.

Browser cases:

- Create/select/populate a new company; create two drafts only; open the ordinary native draft.
- Configure disposable test accounting and controlled connections explicitly in the UAT host; approve the Finance sender/destination through the real controls.
- Request one delivery invoice; stop at ordinary human approval; review and decide through `/approvals`; resume original work to real issue/posting/render and provider acceptance.
- Download the actual normal PDF; open the issued invoice detail; capture desktop 1440×1000 and mobile 390×844 with no horizontal page overflow.

Final state: [browser state](evidence/p06-browser-state.json). Compiled Finance/Web hashes used for browser acceptance: [builds](evidence/p06-browser-builds.json). Visual target: [reference](../../design/references/test-company-customer-invoices-reference.png). Captures: `p06-drafts-only.png`, `p06-ordinary-draft.png`, `p06-awaiting-approval.png`, `p06-ordinary-approval-current.png`, `p06-provider-accepted.png`, `p06-ordinary-issued-invoice.png`, `p06-desktop-form.png`, `p06-mobile-form.png`, `p06-mobile-run.png`. [Downloaded PDF](evidence/p06-issued-customer-invoice.pdf) is one A4 page; Poppler rendering was visually inspected against its real invoice number, dates, customer and 1000/250/1250 SEK totals. PDF bytes match the attachment in composed lifecycle tests.

| Finding | Severity | Acceptance and regression | Disposition |
|---|---|---|---|
| P06-UAT-01: invoice approval labelled as a payment | P1 | Ordinary review describes saved invoice issuance and shows its actual material; formatter/API/handler tests | Verified in ordinary approval browser capture |
| P06-UAT-02: invoice link opens list only | P2 | Link opens the actual issued record with company/operational context | Verified in issued-record browser capture |
| P06-UAT-03: issued invoice detail fails on tax evidence shape | P1 | Ordinary detail reads issued invoices and legacy evidence arrays; composed API regression | Verified in issued-record browser capture |
| P06-REC-01: crash after SMTP could resend | P1 | Persist checkpoint; lost response, concurrent SQL and independent-host recovery never resend | Verified with controlled transport and SQL Server |

## Remaining live acceptance gate

Configure the intended environment's durable storage, ordinary accounting/statutory setup and Finance SMTP connection, then approve that exact sender binding and a controlled destination. Run the normal browser approval/issue flow, retain actual provider acceptance/reference, inspect the controlled recipient inbox and compare the received PDF's invoice number, artifact hash, dates and totals. Record receipt separately from SMTP acceptance. No live credentials/provider receipt were validated in this task; no live receipt or statutory acceptance is claimed. Deployment/native companion acceptance also remains separate. P07 is locally accepted in [its ledger](p07-fresh-company.md); [P08's integrated matrix](p08-integrated-acceptance.md) now records the local release result and remaining live gates.
