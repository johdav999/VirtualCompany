# Test company Release 2 operations

Updated 2026-10-18. Read the [integrated acceptance decision](verification/testcompany-r2/acceptance.md) before treating any result as release acceptance. These controls operate real company records and normal approvals. A simulated bank result is explicitly simulation. Local mailbox transports and controlled accounting HTTP are verification fixtures, not live receipt or provider acceptance.

## Access and setup

1. Enable `TestCompanies:CreationEnabled` in the intended environment. Create a separate synthetic-data-only company at `/test-companies/new` as its owner. Ordinary companies and legacy Sales demos retain their existing protections.
2. Open Settings → Demo & test controls (`/settings/test-company?companyId=…`). Select a template, size, seed and business dates; populate once and follow the retained run to ordinary records. A retry uses the original saved command. Changing its inputs requires a new operation after a definite refusal.
3. Connect dedicated sender/Finance receiving mailboxes through normal connection setup, then explicitly allow the sender/action and controlled recipients in test permissions. A fresh company does not inherit credentials or safe-mailbox assertions. The ordinary provider still needs its real credentials, extraction configuration and consent.
4. Open the Finance link in customer controls (`/settings/test-company/finance?companyId=…`). Configure a simulated binding against an existing native bank account in the company's currency. Accounting setup, fiscal periods, document series and human approvals remain ordinary prerequisites. Never reuse live financial credentials as a test binding.
5. Open Settings → Activity and reset (`/settings/test-company/activity?companyId=…`) for schedules and reset. All three pages enforce current company/owner access at the server. Readiness is evaluated again at execution, not just when a page loads.

## Immutable templates and scenarios

The template catalogue returns the exact immutable identity/version/hash, bounds and readiness. Runs retain those values; installing a new definition must use a new version. Identical seed/version/date/size inputs reproduce defined fictional values, while company and generation isolate record identities. AI extraction and provider timing are not promised to be deterministic.

| Template | Small customers/suppliers/products/history | Medium | Large | Opening cash | Terms |
|---|---|---|---|---|---|
| `fictional-services/1` | 2/2/3/5 | 5/3/5/20 | 10/5/8/50 | 42,000 | 30 days |
| `fictional-workshop/1` | 3/2/4/8 | 8/4/6/24 | 16/6/10/60 | 18,000 | 14 days |

Seeds accept signed 32-bit integers. Business dates are within 2000–2100 and a window of at most 366 days. Historical sample invoices are identified as setup fixtures, not native issuance or proof of bank settlement. The current ordinary invoice policy and provenance determine their presentation. Starting accounting identities remain fictional/unverified. Additional history requires a matching, unchanged baseline and later date window; use a fresh company when incompatible.

| Supplier scenario (version 1) | Required input and observable result |
|---|---|
| Normal | Purchase reference; received PDF → extraction → ordinary review/approval → native bill |
| Duplicate | One invoice, two intentional message steps; ordinary duplicate review blocks the second |
| Missing reference | No purchase reference; retained extraction finding and review requirement |
| High value | Amount above current approval threshold; unresolved high-value finding blocks promotion |
| Credit note | Approved original bill in this company, matching supplier/currency and sufficient amount; signed credit PDF and ordinary credit review |
| Overdue | Past due date; normal ingestion/review preserves ordinary overdue state |

Supplier count is 1–5; duplicate and credit accept one business invoice. Net magnitude is 1–1,000,000 with two decimal places and deterministic 25% scenario VAT. Purchase references are 1–48 ASCII letters/digits/hyphens. Dates are within the previous 365/next 90 days, with a 0–90-day term; overdue must already be due. The retained API definition is authoritative. Expected review exceptions keep their waiting/review status; they are not approved financial completion. Ordinary run links expose PDFs, messages, extraction, duplicate checks, credit and review evidence.

| Customer scenario (version 1) | Ordinary result |
|---|---|
| `customer_partial_receipt` | Synthetic booked bank input, native feed and allocation reduce the outstanding balance |
| `customer_full_receipt` | Native allocation/reconciliation/posting settles the exact remainder; insufficient input truthfully leaves an open balance |
| `customer_overdue` | Actual past-due issued invoice produces a collection case/reminder draft under ordinary policy; no reminder is sent by this scenario |

Receipts require a native-issued/booked invoice, current simulated binding, today's explicit UTC business date and 1–5 positive amounts (at most 1,000,000, two decimals) with the exact invoice number/currency. Overdue uses no binding or receipt list. Mismatched reference/source/account requires review. Overpayment does not bypass allocation validation. Invoice paid status is never a scenario toggle. Draft, approval, issue, PDF and delivery remain separate R1 operations.

## Bank and accounting boundaries

The simulated bank is a real persisted local adapter and never moves live funds. Native payment batch validation, independent approval, queueing and execution are required. Provider completion, imported feed, reconciliation and settlement/posting are separate milestones; inspect the native links for each. The adapter supports completed, rejected, temporary-failure and ambiguous outcomes. Reconcile ambiguity using the original execution; never create a new payment merely because an acknowledgement was lost.

Direct synthetic feed inputs are bounded to 1–100 per command and 10,000 per binding. Each nonzero amount has at most two decimals and absolute value ≤1,000,000, bound currency, a UTC booking date within one year and 1–200-character reference/counterparty. Keys are lowercase, nonempty, at most 100 characters; `payment:` is reserved. Identical replay returns the same input; changed data conflicts. Revoking a binding prevents subsequent execution but preserves history.

Fortnox is the only implemented accounting test provider. Its supported configuration is an independently verified **dedicated test organisation on the normal Fortnox endpoint**, not a fictitious sandbox URL. With no approved organisation, the UI explicitly reports unavailable; unknown providers are refused.

An authorised operator must supply the exact `TestCompanyAccounting:FortnoxOrganisations` tuple: company ID, connection ID, database number, organisation number and evidence reference. The normal OAuth store holds credentials (`companyinformation`/`bookkeeping` scopes); never include tokens in this list, reports or screenshots. An owner then verifies/binds the connection against current provider metadata. Reads never call the provider. The only supported write is an ordinarily approved committed-journal voucher export through the durable outbox. A binding is not approval.

Destination, credentials (including token refresh), endpoint, organisation, generation, owner, authority, approval or binding-revision changes can invalidate an intent. Rebind after approved setup changes; do not silently rebind an existing intent or retry an ambiguous write. Preserve provider references and use ordinary reconciliation. See [P05's exact adapter contract](verification/testcompany-r2/p05-accounting-test-organisations.md). No external banking sandbox is claimed by the implemented simulated baseline.

## Schedules and time

Create from an available retained scenario input after population. Creation is paused; Start is explicit. Templates and scenario identity/hash, actor, input and company timezone are pinned. Only registered supported scenarios appear. Generation creates ordinary work; it never approves, issues, settles or sends around normal policy.

- Up to ten schedules per company generation; cadence every 1–30 local days.
- An explicit UTC window of at most 90 days, starting at most five minutes in the past or 90 days ahead.
- At most 90 occurrences, 1–5 records per occurrence, 1–10 reserved records per schedule per UTC day, and ten per company per UTC day across schedules/generations. Failed/cancelled reservations still consume budget.
- DST spring gaps use the first valid local minute; autumn folds use the earlier UTC instant exactly once. Changing company timezone does not reinterpret old schedules.
- Catch-up skips older due slots and admits at most the latest due slot per schedule; after the window ends all missed slots are skipped. Pending/uncertain work prevents overlapping generation.
- The worker polls every 30 seconds and processes at most 50 companies per tick. Claims last eleven minutes, exceeding the ten-minute internal generation lease. Three automatic claims are allowed before owner recovery.

Pause blocks new reservations. The explicit cancel-reserved option cancels only unclaimed occurrences; otherwise reservations drain. Running work, ordinary queued business runs and completed provider actions remain visible. Updating settings requires a paused schedule without history; otherwise create a new bounded schedule. Restart/recovery uses the same occurrence business key and discovers an already-created run before retry. A dispatched occurrence means a durable business run exists; inspect its separate run status.

Fixture business dates, UTC reservation budgets, actual provider time and any explicitly supported disposable test clock are different. Production controls do not alter the host clock or advance every worker.

## Fresh companies and supported reset

Fresh-company creation is the preferred restart after ordinary issued/posted business activity. It supports both templates, retains the source history and returns one stable result company on retry. Configure new mailboxes and financial bindings separately.

Reset is supported for an intact, completed synthetic population baseline, its managed documents, compatible pending population work and safe paused/unclaimed activity, with all nine owning participants present. Preview inventories the actual company-owned model and SQL tables; unknown/manual/immutable dependencies fail closed. It is not a general eraser for all scenarios.

| Combined configuration | Reset decision |
|---|---|
| Untouched synthetic baseline for either template, safe schedule history and unused mailbox connection | Restore baseline, preserve owner/settings/history; retire old mailbox read identity |
| Supplier send ambiguity, pending dispatch, received/detected/native bill dependencies | Block; drain/reconcile or create a fresh company |
| Native bank account linked to the baseline ledger, imported feed, payment execution or posting | Block before deletion; fresh company required |
| Native-issued customer invoice, receipt allocation/reconciliation, overdue/reminder dependencies | Block before deletion; preserve issued/financial history |
| Accounting connection, active test binding, export/mapping/provider history | Block even if connection is disabled; revocation does not erase history |
| Manual records, modified fixture documents, locked fiscal period, unknown company-owned SQL table, active worker/scan or ambiguous provider attempt | Block with the specific dependency; never override ownership checks |
| Missing/duplicate reset participant registration | Block before fencing or deleting; restore module registration |

The simulated-bank participant can retire an eligible adapter binding in isolation, but that does **not** establish that the complete company can reset: the baseline owner also checks native account/ledger dependencies. Read the **whole** preview, not one participant's supported flag.

1. Read the current preview; it performs no mutation. Inspect managed/preserved records, template, blockers and irreversible external history.
2. Prepare a saved preview and deliberately confirm its current fingerprint. Any changed dependency invalidates it; read a new preview instead of changing the fingerprint yourself.
3. The persisted operation fences the generation. Six committed checkpoints quiesce/retire adapters and mailboxes, remove eligible Finance baseline, retire managed documents, advance generation, restore the pinned template, and release the fence only after successful completion.
4. If interrupted or disconnected, reload/discover and recover the **same reset ID/original confirmation**. Completed stages are reused. A failed reset stays fenced; closing the page does not release it. Investigate its reason and repair the dependency/registration before recovery. Never manually edit generation/fence fields.
5. Old schedule history stays paused. Old mailbox identities, aliases and linked accounts remain permanently protected against reimport; cursor/provider messages are preserved. Use genuinely fresh approved routing after reset. Old run links identify retired records accurately, and audit/run/reset evidence survives.

No reset recalls delivered email, executed payments or provider-side history. Never use a shared company for destructive acceptance. No standalone public fence/generation-advance override exists.

## Deployment and verification

Apply only the authoritative EF migration history through `VirtualCompany.Persistence.Migrations` and API startup. Existing R1/R2 IDs are retained. `DatabaseInitialization:ApplyMigrationsOnStartup=false` must report incompatible pending migrations. Verify `dotnet ef migrations has-pending-model-changes` and upgrade disposable pre-R1 and populated-R1 databases before release. Local Windows SQL Express and Docker SQL Server use the same migrations; supply the test connection through the owning test environment variable, never commit credentials.

The [acceptance packet](verification/testcompany-r2/acceptance.md) records exact source/build identities, isolated SQL upgrades/restart/concurrency, automated and desktop/mobile browser results, defects and external gates. Launch/reproduction and PID cleanup are recorded there. Keep R1 live supplier receipt/extraction (G01), customer recipient receipt (G02) and authorised Fortnox test-provider evidence open until actual evidence is supplied. Build/test success does not imply deployment, statutory approval or full release acceptance.
