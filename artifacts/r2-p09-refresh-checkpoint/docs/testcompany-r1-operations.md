# Test company Release 1 operations

Updated 2026-10-13. Release 1 implementation and local integrated verification are complete. **Live supplier ingestion and customer recipient receipt are still required before full release acceptance.** See the [acceptance matrix](verification/testcompany-r1/p08-integrated-acceptance.md) and [Release 2 handoff](verification/testcompany-r1/release2-handoff.md).

## Prerequisites and installation

Use the ordinary API/Web application, authentication and active Owner membership. A test company is a separate persistent company, not an ordinary company converted to a demo and not a legacy sales scenario. Existing onboarding eligibility still applies. Subsequent controls require active owner access server-side; a route/query/header company ID does not grant access.

Configure the intended test environment's SQL Server connection, durable document storage, credential encryption/Data Protection and ordinary authentication. Preserve encryption keys across host restarts; losing them can make existing mailbox credentials unreadable. Configure the existing Finance inbox scanner, extraction and agent services before live supplier acceptance. Keep provider secrets in the normal protected connection/configuration mechanism, never in prompt files, browser evidence or this guide.

Apply the ordinary EF migration history from the repository's API startup configuration:

```powershell
dotnet ef database update --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api
dotnet ef migrations has-pending-model-changes --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api
```

Configure the connection for that authorised environment before running these commands. SQL Server LocalDB and Docker SQL Server use the same migration history and provider wiring. P08 verified LocalDB; Docker deployment itself was not executed. `DatabaseInitialization:ApplyMigrationsOnStartup` controls automatic application; with it disabled, the application must have a compatible migrated schema. Do not use `EnsureCreated`, hand-written repair DDL or drop/recreate an application database to install this feature.

Enable `TestCompanies:CreationEnabled=true` only in the intended environment (for example environment variable `TestCompanies__CreationEnabled`). The checked-in default is false. This flag enables company creation, not email permissions. Start the ordinary API/Web/registered workers using the repository's existing launch configuration. The disposable `TESTCOMPANY_UAT=1` host is for local evidence only; it uses in-memory persistence and controlled transport and is not a live acceptance environment.

Required Release 1 migrations, in order:

| Prompt | Migration |
|---|---|
| P01 | `20261013072755_AddPersistentTestCompanyP01` |
| P02 | `20261013080546_AddTestCompanyExecutionPolicyP02` |
| P03 | `20261013090922_AddTestCompanyPopulationP03` |
| P05 | `20261013102609_AddTestCompanySupplierSubmissionP05` |
| P06 | `20261013122016_BindCustomerInvoiceSenderP06` |
| P07 | `20261013133042_AddPopulationRecoveryP07` |

## Create, select and populate

Open `/test-companies/new`, enter a name and confirm fictional inputs. Creation runs ordinary onboarding and creates owner membership, agents, settings, identity/profile and ordinary company selection atomically. If already a company member, explicitly confirm another company. The new company has a persistent **Test company** badge; its controls are under Settings → Demo & test controls, `/settings/test-company?companyId={companyId}`.

Choose `fictional-services/1`, a signed 32-bit integer seed, size and explicit start/end dates. Names must be 1–200 characters. Population dates are ordered, within 2000–2100, with at most 365 days between endpoints (366 inclusive dates). The company must have a three-letter currency. One immutable baseline is permitted; population never replaces an existing financial setup. For reproducible demonstrations, retain template version, seed, size, dates and company currency together.

| Size | Customers | Suppliers | Products in catalog document | Historical invoices / bills / cash transactions |
|---|---:|---:|---:|---:|
| Small | 2 | 2 | 3 | 5 of each |
| Medium | 5 | 3 | 5 | 20 of each |
| Large | 10 | 5 | 8 | 50 of each |

The four durable steps are accounting fixture setup, customers/suppliers, product catalog and historical activity. Generated historical invoices/bills are ordinary persisted drafts; cash activity is explicitly independent fixture history, not payment of those drafts. The catalog is a persisted company document. Opening/closing balances, provenance and ordinary record links are retained. This historical preparation does not prove live email ingestion, statutory identity or invoice-issuance readiness.

**Additional history** keeps the same template/seed/size/currency, starts after all previous windows and requires every earlier population to be completed. The baseline chart/opening balances and internal accounting authority must still match; dates must not overlap closed/reporting-locked periods. It adds history without replacing manual master data or opening balances. On incompatibility, preserve the company and use fresh-company creation.

## Connections and email policy

Set up connections through `/agents/mailboxes/connect?companyId={companyId}`. Release 1's manual supplier sender is an active **Standard Email** SMTP connection with send capability and a non-Finance purpose. Its separate receiver is an active Finance mailbox with read capability and supported ordinary ingestion/attachment access. Sender and receiver cannot be the same connection or address. Customer delivery uses an active **Standard Email Finance** sender with SMTP send capability. The receiver can also be that company's Finance sender when correctly configured, but the supplier sender stays separate.

Use dedicated controlled test mailboxes and a controlled customer recipient. Enter credentials through the normal secure setup. Verify current SMTP/IMAP endpoints, authentication and TLS through the existing connection flow. Each fresh company needs its own setup. A receiving mailbox active in multiple companies is rejected whenever either is a test company. Email aliases sharing an IMAP host/login are not isolation; use a separate physical receiving mailbox. Same provider account identifiers and exact receiving addresses are also checked before scans.

In Demo & test controls, approve **Send email**, the exact receiving/customer destination addresses and each intended sender connection, then save permissions. Approving a connection does not approve every recipient. The supported action values are `email.send` and `email.draft`; draft permission does not permit sending. Policy defaults are empty. Configuration is revisioned; refresh after a stale-revision conflict rather than overwriting newer permission changes.

Dispatch and retries recheck current owner, policy, complete envelope and connection binding. Changing the provider/account/address/endpoints requires reviewing and saving that current connection binding again. A token refresh does not itself grant a different route. Removing the configuring owner or disallowing a destination blocks queued sends with recorded reasons. Required internal work continues with email disabled. Payment/bank execution, accounting-provider writes, electronic delivery, calendars/Teams and unknown external actions remain blocked in Release 1. Do not enable a production financial account to work around these limitations. The [boundary inventory](verification/testcompany-r1/p02-execution-boundaries.md) lists actual protected adapters and topics.

## Supplier PDF to ordinary approval

In **Send supplier bills**, choose the supplier sender and Finance receiver, fictional supplier name, count 1–5, seed and explicit invoice/due dates. Supplier names are 1–60 printable Latin/ASCII characters. Dates are ordered within 2000–2100 and due within 90 days; currency must match the company. Each retained input has a stable message/reference and consistent seeded net/25% scenario VAT/gross totals, and is labelled fictional and not for payment.

Request the run once. Durable workers retain/render the PDF, reserve the submission and send it through the ordinary mailbox boundary. The generator does **not** insert a Finance bill. Ordinary receipt, attachment hash correlation, ingestion and extraction must supply the bill candidate. Review the real PDF and extracted values through the linked bill inbox, then use ordinary **Approve invoice** or reject. Approval promotes the normal Finance bill. Return to the run and **Observe again** to refresh persisted receipt/review evidence.

Supplier completion requires matching receipt/extraction/validation and an authorised ordinary approval; a provider submission alone is insufficient. Observation is bounded to 60 automatic attempts within 24 hours. After timeout, repair receiver/extraction readiness and observe the same run. A mismatch, rejection or extraction failure must be resolved in the ordinary workflow, never by directly inserting a replacement bill.

For live acceptance, download the retained PDF, inspect the actual receiving mailbox message and attachment, record sanitised message/provider/run references and the received attachment SHA-256, then complete ordinary review. Local controlled transport evidence is not live receipt.

## Customer drafts, approval and delivery

Choose an existing company customer, count 1–5, seed, description (up to 120 characters), positive quantity up to 1000 and unit price 0–100000, tax rule/classification and explicit invoice/due dates. Issue dates are within 2000–2100; due must be within 90 days after issue. Tax evidence supports at most eight comma-separated classifications and 512 characters. The company currency comes from the current company, not a forged input.

**Drafts only** uses ordinary Finance draft creation and calculation without issuance or sending. Validation blockers remain visible. **Delivery** additionally requires an approved exact recipient, current Finance sender, numbering series, open fiscal period, voucher series and ordinary accounting/statutory readiness. Complete `/finance/accounting/setup?companyId={companyId}` using the intended environment's valid setup; fictional population and the explicit local UAT accounting fixture do not establish statutory readiness.

Open the linked draft and approval. Review its current saved version/calculation, then approve through ordinary `/approvals`. Missing, rejected or stale approval stops issuance; editing a reviewed draft does not reuse an old approval. Resume the original run after the decision. Finance owns atomic issue/posting, immutable issued snapshot and PDF rendering, followed by durable guarded delivery. Issued drafts cannot be rewritten through the draft editor.

The completed delivery run means **provider acceptance**, not recipient receipt. Download the issued PDF and inspect the controlled customer's actual mailbox separately. Preserve invoice number, issued artifact hash, issue/due dates, net/VAT/gross, approval reference and sanitised provider/message references. The local candidate accounting pack/fixture and SMTP substitute establish only the recorded local checks.

## Dates, progress and recovery

Business dates are explicit inputs. Population history uses its selected date window; supplier/customer invoices use their selected issue/due dates. Operational run/outbox timestamps and retry/observation timers use real UTC time. UI run headers use the shared formatting culture/timezone context, with UTC fallback when no valid timezone is available. Neither company timezone nor a historical date advances the host, provider, mailbox or worker clock. There is no Release 1 universal simulation clock or activity schedule.

API request keys are stable per company/business operation; conflicting parameter reuse is rejected. The browser keeps an uncertain request's original body/key in user/company-scoped session storage and freezes its inputs until recovered. Repeat **the same request** after a lost response; a new key requests new work and is not a retry. Completed steps and ordinary records are retained across workers and process restart.

| State / problem | Operator action |
|---|---|
| Queued/running/retry scheduled | Refresh and inspect the owning worker/outbox; bounded automatic retries use the original action. |
| Missing accounting, connection, permission or approval | Repair the stated ordinary prerequisite, then use the original run's recovery/observation action. A repaired policy does not erase a required business approval. |
| Initial population terminal failure | Retain the run and inspect outbox diagnostics. The initial controls do not expose a general population-resume HTTP endpoint; preserve the failed company and use **Create a fresh demo**, rather than changing its baseline key or deleting records. |
| Fresh company's terminal population failure | From the source company's fresh operation, **Resume original operation** authorises up to three additional batches of five attempts for its failed unfinished step; attempts/IDs/completed steps remain retained. Repair prerequisites first. |
| Supplier preparation exhausted before submission | Repair PDF storage/worker diagnostics, then **Observe again**; the same document and original submission identity are retained. |
| Customer durable instruction exhausted | Repair accounting/PDF storage/worker/policy diagnostics and **Resume original run**. |
| Ambiguous/reserved supplier or customer submission | Inspect sent mail/provider records and correlated receipt using the retained message/artifact identity. Never blindly resend, change the key or mark it successful. Supplier observation can reconcile a matching receipt. Customer reconciliation remains an explicit ordinary operator/provider check; do not invent receipt or requeue an unresolved send. |
| Access revoked or binding changed | Restore authorised membership or explicitly review the current connection/policy, then recover only eligible work. UI permission failure clears private run data. |

Per-request generation counts are bounded as above; Release 1 has no automatic recurring generation or aggregate scheduling quota. Repeated deliberate new manual requests create separate work. Supplier automatic observation and customer automatic observation (30 minutes, 30-second buckets) are bounded; explicit recovery is visible and does not recall completed mail.

## Create another company and retain old history

Use **Create a fresh demo**, provide another name plus the built-in template/seed/size/dates, and confirm that it creates another company without retracting previous emails. Source operation, P01 provisioning key and target population mapping are durable. On interruption, **Resume original operation** returns the same company; only the initiating owner may recover, and current Owner access to both companies is required.

Use **Select and inspect new company** to open its real population run through ordinary selection. Configure its own mailboxes and policy with **Set up its mailbox**. No old credentials, memberships, approval decisions, provider bindings or mailbox cursors are copied. Old business/history data remains available through the normal dropdown; its audit receives the new request/mapping events. There is no in-place reset, mail recall or release-wide delete action.

## Repeat local acceptance

Build `tests/VirtualCompany.Workspace.Uat` and `src/VirtualCompany.Web` serially. With ports free, run tracked foreground hosts:

```powershell
$env:TESTCOMPANY_UAT='1'
dotnet tests/VirtualCompany.Workspace.Uat/bin/Debug/net9.0/VirtualCompany.Workspace.Uat.dll --urls http://localhost:5224
# Separate terminal, working directory src/VirtualCompany.Web:
dotnet bin/Debug/net9.0/VirtualCompany.Web.dll --urls http://localhost:5153 --ApiBaseUrl http://localhost:5224 --DevelopmentAuth:Subject p04-owner --DevelopmentAuth:Email p04-owner@example.invalid --DevelopmentAuth:DisplayName TestOwner
# Repository root; choose a fresh evidence directory for a new disposable host:
$env:TESTCOMPANY_UAT_EVIDENCE='artifacts/testcompany-r1-new-session'
node scripts/testcompany-release1-uat.cjs
```

Both hosts use `ASPNETCORE_ENVIRONMENT=Development`. On Windows, the Web host requires the normal user's DPAPI key context. Check listeners first, track host/session identities and stop only owned hosts after verification, per `src/VirtualCompany.Web/AGENTS.md`. A new disposable API does not contain the previous session's company IDs; use a fresh evidence directory. The script's controlled mailboxes/accounting setup live only in the UAT host; none of its fixture endpoints are production setup APIs.
