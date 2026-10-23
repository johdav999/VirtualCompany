# P05 — Supplier PDF, inbox and ordinary review

Implemented with local acceptance on 2026-10-13. Live SMTP/IMAP acceptance remains
open. The current checkout is `main`; P01–P05 changes are uncommitted.

## Setup and operation

1. Enable `TestCompanies:CreationEnabled` only in the intended test environment,
   create/select a test company, and finish P03 population.
2. Through the existing mailbox connection screens, connect a separate controlled
   supplier using **Standard Email** with Sales purpose. Keep the company's
   Finance sender intact. Credentials use the existing encrypted connection and
   endpoint-policy mechanisms.
3. Connect an isolated Finance receiving mailbox with incoming access. Read-only
   Standard Email receiving connections are supported. Keep the physical mailbox
   and routing dedicated to this company. Another company's connection IDs and
   an address actively connected to another company are rejected.
4. In the controls' email policy, allow sending, approve the supplier connection,
   and approve the exact receiving address. Reapprove changed bindings through
   the ordinary revisioned policy surface.
5. Submit 1–5 bills with a fictional supplier name (1–60 printable ASCII
   characters), seed, explicit invoice/due dates (2000–2100, at most 90 days
   apart) and the company's three-letter currency. Each PDF contains deterministic
   consulting quantity/unit price, net, scenario VAT at 25%, total, dates and
   payment reference. These are fictional review inputs with no payment account;
   the scenario rate does not assert statutory tax readiness.
6. Refresh or use **Observe again**. Open the received bill in the ordinary
   Finance inbox, resolve its normal blockers and make the authorised review
   decision. Observation completes only after verified receipt/PDF identity,
   consistent extraction and ordinary approval/promotion to a Finance bill.

Normal text extraction must work. Configure any OCR/AI credentials required by
the environment's existing extraction/classification path; P05 does not introduce
a second extractor or bypass validation and duplicate detection.

## Contracts and implementation ownership

Owner-only, company-context routes under
`/api/test-companies/{companyId}/supplier-bills`:

- `GET setup`, `POST` (202), `GET` list, `GET {runId}`;
- `POST {runId}/observe` queues recovery/observation through the existing outbox;
- `GET {runId}/pdf/{stepKey}` downloads the retained, authorised PDF.

Shared owns wire contracts. Application owns scenario/mailbox/renderer contracts
and the stable inbox-task correlation protocol. Operations coordinates durable
runs; Finance renders through the existing deterministic PDF renderer; Mailbox
resolves existing encrypted Standard Email connections and invokes real transport
and normal connected-inbox orchestration. No sibling Infrastructure dependency
was added. Web adds a working localised form and persisted progress/record links.

The exact `company.test_supplier_bill.requested` topic is internal orchestration
so observation can continue after email policy revocation. Its gateway and the
actual MailKit transport enforce current email permission and envelope/binding
checks before sending. This topic does not grant provider permission.

Migration `20261013102609_AddTestCompanySupplierSubmissionP05` adds nullable
`ExternalMessageId` and `ProviderReference` columns to existing run steps. Core
run state, attempts and provenance remain relational. Population queries filter
their own run kind, preserving their typed parameter contract.

## Durable boundaries and recovery

The immutable request retains server-resolved sender/receiver addresses and buyer
name. Before SMTP, the worker commits the PDF document/provenance and a stable
Message-ID submission checkpoint. SQL Server application locking, the attempts
concurrency token and a run lease prevent competing submissions. Existing
checkpoints are never automatically resent, including after process failure,
lost responses or duplicate outbox delivery.

Submission uncertainty persists a safe explanation and reconciliation state.
Sent-folder lookup may confirm provider acceptance. Receipt is independently
verified against the inbound Internet Message-ID and exact PDF SHA-256; neither
send acceptance nor a matching subject alone establishes receipt. Missing lookup
or receipt remains visible; a timeout never becomes fabricated success.

Ordinary ingestion creates email/attachment snapshots and normalized extraction.
P05 never inserts a replacement Finance bill when extraction fails. The run
records actual PDF, message, attachment, extraction, detected bill, ordinary scan
task, review decision, promoted bill and any linked normal approval identifiers.
Totals, currency, invoice number and dates must match the retained input. A linked
current payment proposal, if created through normal work, retains its normal
approval requirement; historical proposal links remain audit evidence.

Automatic observation is bounded to 60 cycles at 30-second intervals, with a
24-hour receipt deadline. **Observe again** resumes the original run without
resending an existing checkpoint. Pending review/approval remains pending until
the ordinary authorised action. Rejected bill review and revoked initiating-owner
authority stop the run. Completed history is retained.

For rejected sends, inspect the retained reason and repair the current connection
or policy. A rejected/unknown submission is never silently retried with a new
identity. For ambiguity, reconcile sent mail and the dedicated inbox using the
stored reference, then observe again. Do not create another run merely to retry
an unresolved send. If PDF preparation exhausts the outbox before a checkpoint,
the read model exposes that durable failure; repair storage/worker configuration
and observe the original run. Preparation recovery is tested to submit once.

After a provider proves that a failed submission was rejected before acceptance,
an owner may deliberately request a new run after repairing setup. Keep the old
failed history and verify its non-acceptance first; this creates new invoice
identities and is not a retry of an unresolved message.

## Acceptance evidence and remaining gate

The complete browser flow used real composed services/persistence and a controlled
test transport: create/select, policy setup, population with storage retry,
supplier PDF submission, received PDF verification, ordinary extraction, human
approval in the normal inbox, promoted Finance bill and completed observation.
It is **test-transport evidence**, not a real external mailbox receipt claim.

Current evidence: `p05-browser-state.json`, `p05-supplier-awaiting-review.png`,
`p05-ordinary-bill-review.png`, `p05-ordinary-approved-bill.png`,
`p05-supplier-completed.png`, `p05-final-desktop.png`, `p05-final-mobile.png`,
and `p05-representative-supplier.pdf` / `.png`, all under `evidence/`. The one-page
A4 PDF was rendered with Poppler and visually inspected; its text and totals
also pass real PDF extraction checks.

Final automated evidence is recorded in `status.md`. It covers real ingestion,
read-only receiving access, PDF/totals, policy revocation, source changes, owner
loss, foreign mailboxes/reads, ambiguity with/without receipt, normal rejection,
preparation exhaustion/recovery, SQL migration/concurrent claims/recovery,
ordinary Finance regressions, controls/localisation and the actual typed wire.

**Open live gate:** supply/validate controlled live sender and dedicated receiver
connections, normal extraction configuration and durable storage in the intended
test environment. Run the same browser sequence, verify the actual provider's
received message/PDF and ordinary review, and retain sanitised evidence. No
production database, mailbox/provider, deployment, payment or accounting-provider
write was used for this local acceptance.
