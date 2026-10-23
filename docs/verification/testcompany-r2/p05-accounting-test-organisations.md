# R2-P05 — guarded accounting test organisations

Date: 2026-10-14. Status: implemented and locally verified. Scope: prompt 5 backend, with P01 generation protection. Live provider acceptance remains blocked; no live credentials or accounting writes were used during implementation.

## Supported provider and evidence boundary

The installed accounting provider and committed-journal export adapter are Fortnox. No Visma or other accounting adapter is registered. The API explicitly returns unavailable when there is no approved test organisation; an unknown provider cannot be configured.

Fortnox supplies test databases through its [developer portal](https://www.fortnox.se/developer/developer-portal). Its [company-information API](https://api.fortnox.se/apidocs) exposes `DatabaseNumber` and `OrganizationNumber`, but does not attest sandbox status. Therefore an API label or owner checkbox cannot establish a test destination. Environment operators must independently verify the database in the developer portal, retain an evidence reference, and approve the exact company/connection/database/organisation tuple in deployment configuration. The owner then verifies the current credentials against the real company-information endpoint and reviews the binding through the authenticated API.

The supported mode is a **dedicated test organisation on the normal Fortnox API**, not a separate sandbox URL. P01's binding-policy wire mode is `sandbox`; the product capability and binding expose `dedicated_test_organisation`. Controlled HTTP responses used in tests are explicitly test fixtures, not a runtime simulated accounting provider.

## Setup and operation

Use the normal Fortnox OAuth connection and tenant-protected token store. It requires `companyinformation` and `bookkeeping` scopes. The deployment-only `TestCompanyAccounting:FortnoxOrganisations` list contains entries with `CompanyId`, `ConnectionId`, `DatabaseNumber`, `OrganisationNumber`, and `EvidenceReference`. It is empty by default. None of these fields are credentials. Never populate it by trusting a company name or copying production connection credentials. Remove the entry to withdraw environment authorisation.

The owner binds the existing connection. Binding verifies metadata through the actual HTTP adapter, creates the normal Finance connection projection when needed, and persists the reviewer, generation, revision, credential fingerprint, destination, endpoint, evidence reference and allowed operation. API reads return no secrets or credential fingerprints and make no HTTP calls.

The bounded operation is one **committed journal export**. It uses `AccountingProviderExportService`, an ordinary immutable journal, the normal Finance approval request, retained provider write command, and `FortnoxOutboundActionExecutor`. It does not change the accounting authority or post a substitute journal. Normal human approval and subsequent execution/retry requests enqueue `company.test_accounting.execute_requested` in the existing durable company outbox. Workers call the owning Finance dispatcher. No provider write occurs in the P05 HTTP request handler.

Every export intent pins the company, connection, initiating owner, generation, binding revision/fingerprint and accounting-authority version. The lowest common Fortnox HTTP path also checks those fields, the exact approved command and payload hash, current approval status, authority, current credentials and provider metadata. Direct adapter methods cannot use a binding for other writes or imports. The permitted route is exactly `POST vouchers`; payments, invoices, deletion, arbitrary paths and reads through the general adapter remain blocked for test companies.

HTTP redirects are disabled. The endpoint must remain `https://api.fortnox.se/3/`. Changes to the approved provider evidence, endpoint, credentials, OAuth client/endpoints, organisation, authority or owner membership invalidate permission. The conservative credential fingerprint also invalidates a binding after token refresh; refresh through normal OAuth and have an owner bind again before creating new exports. Existing intents are never silently rebound. Use a fresh company/connection when an earlier immutable export cannot safely be reused; reconcile any possible submission first.

The final identity round trip uses the same access token as the write. Local binding/approval checks repeat after that round trip. There are no automatic HTTP write retries for test exports. P01 send reservations preserve accepted/ambiguous outcomes and prevent duplicate submission; ordinary export records retain provider references and reconciliation status. A cancelled or ambiguous request is not evidence that nothing reached Fortnox.

## Contracts and routes for P10

All request/read DTOs are defined once in `VirtualCompany.Shared/Contracts/Finance/TestCompanyAccountingContracts.cs`. Services and dispatcher contracts are in Application Finance. Every route requires authenticated company membership and the service additionally requires an active owner of the test company.

| Method | Route under `/api/test-companies/{companyId}/accounting` | Result |
|---|---|---|
| GET | root | Provider capability and current binding readiness |
| PUT | `/binding` | Bind `Provider`, `ConnectionId`, `ExpectedRevision` |
| POST | `/binding/revoke` | Revoke using `ExpectedRevision`; available while fenced |
| GET | `/operations` | Latest 100 retained exports, approval IDs, status, provider references and pinned revisions |
| POST | `/exports` | Queue one `LedgerEntryId` with `ExpectedBindingRevision`; returns normal approval identity |
| POST | `/exports/{exportId}/execute` | Recheck approval/binding and enqueue execution; returns 202 |

Revision conflicts return 409. Unsupported or unavailable configurations return 400 with a stable `test_company_accounting_*` reason. Foreign or non-owner access returns 403. Normal accounting-authority refusal returns 409. No endpoint grants approval, asserts provider success or deletes external organisations.

## Reset and integration ownership

`TestCompanyAccountingResetParticipant` is registered once with key `accounting-test-organisation`. It declares preserved binding reviews, exports, approvals, mappings and external history. Existing accounting connections or external history block destructive restoration and require a fresh company/connection. Revocation does not erase external history. Restore/recovery recheck the preview and cannot bypass it. P08 must combine this with its other participants.

Finance registers the service, policy/gate, P01 verifier, dispatcher, reset participant and metadata HTTP client. The small Operations integration patch classifies the new outbox topic as internal orchestration, validates its company/generation and invokes the Application dispatcher. The actual write remains behind the Finance gate and P01 send reservation. P04 payment code is untouched by this lane.

## Schema and verification

Migration `20261014065949_AddTestCompanyAccountingR2P05` adds `test_company_accounting_bindings` and `test_company_accounting_export_intents`, their restricted relationships, optimistic revision token and unique company/write-request identity. It follows the existing P02, P06 and P04 migration IDs. P04's independently delivered bank migration appeared during generation; its duplicate generated operations were compared for exact equivalence and removed from the new, undeployed P05 migration. The combined snapshot retains every lane's model; SQL upgrade and pending-model checks passed. No earlier migration was rewritten.

| Verification | Result | Evidence |
|---|---|---|
| Owning Finance adapter/configuration/authority tests | 38 passed | [TRX](evidence/p05/finance.trx) |
| Composed API, real approval/outbox, direct Fortnox and module registration tests | 24 passed | [TRX](evidence/p05/api.trx) |
| Existing test-company policy, generation and wire authority regressions | 20 passed | [TRX](evidence/p05/regression.trx) |
| SQL Server upgrade, retained records, restart and conflicting revisions | 1 passed | [TRX](evidence/p05/sql.trx) |
| API and Web builds | Passed | [API](evidence/p05/api-build.log), [Web](evidence/p05/web-build.log) |
| EF pending model changes | None | [Model check](evidence/p05/model-check.log) |

83 distinct tests passed. The composed cases use the real owner API, ordinary Finance approval and outbox and the real Fortnox adapter against controlled HTTP. They verify both accepted vouchers and ambiguous 503 responses, retained provider/approval references, P01 submission evidence and no duplicate submission. They also prove approval itself performs no provider write. Finance cases cover foreign/unknown/live/revoked bindings, exact payload, credential/account/endpoint/authority/owner changes, generation fencing, metadata mismatch and revocation during identity verification. SQL uses a unique disposable database on local SQL Server Express and preserves a pre-P05 company and financial balance; a stale revision cannot overwrite revocation.

The tests found and fixed two execution assumptions: ordinary approval invokes the provider executor synchronously while its transaction is still open, and its interactive approval read cannot run as a background worker. P05 now queues atomically in that transaction, with generation-protected persistence, and the owning worker checks the retained approval and immutable payload directly at the guarded provider boundary. Ordinary companies retain their existing behavior. The hosted-service registration expectation was also updated for the already-present P06 schedule worker; that worker's feature acceptance is outside P05.

[Commands](evidence/p05/commands.md) document reproduction and the sandbox SSPI failure followed by the successful local SQL run. Existing compiler/model warnings and unavailable NuGet vulnerability metadata are retained in logs. No warning was represented as a completed dependency audit.

The checkout is shared with other R2 lanes and contains uncommitted R1/P01 work; the base Git commit alone is not this implementation. [Checkpoint](evidence/p05/checkpoint.json) records the tested assembly hashes and [P05 source manifest](evidence/p05/source-manifest.txt). Shared integration touches are Finance module registration, the Fortnox client/executor, Operations outbox dispatch/classification, DbContext filters and the combined migration snapshot. No P04 payment implementation file was edited. The common status file is left to the integration owner; its P05 row can now be marked implemented, locally verified, live provider gate blocked.

## Remaining external gate

Supply an explicitly authorised developer-portal test database, the corresponding normal OAuth connection, operator evidence and an owner-reviewed binding. Then verify one normally approved committed journal against that exact provider database, retain its real voucher reference, and exercise provider-specific reconciliation. This is a separate live-provider acceptance gate. R1 live supplier/customer receipt gates and P12 integrated release acceptance remain open. P10 UI and P08 reset coordination are separate lanes.
