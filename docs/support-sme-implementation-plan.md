# SME customer support implementation plan

The pilot team needs to answer three questions from its inbox. Who is waiting, who owns the next action, and when is it due? The customer needs one private place to follow the conversation. The delivery boundary is the existing Support module, its connected mailboxes, Blazor workspace and public Web host.

Work follows [production implementation](../production-implementation.md), [architecture](architecture-rules.md), [design](design.md) and the [UI implementation companion](../ui-instructions.md). The [ImageGen reference](design/references/support-sme-workspace.png) and [generation prompt](design/references/support-sme-workspace-prompt.txt) cover the queue, case and customer receipt.

## Assessment of the existing support agent

The existing module already had a case record and conversation history, mailbox and Discord intake, grounded reply drafting, staff review, delivery tracking and operational reports. These formed the starting point for the implementation.

| Priority at assessment | Operational gap | Consequence for an SME support team |
|---|---|---|
| High | Case-summary limits could reject ordinary long emails. Repeatedly reading the oldest batch could delay later work. | Staff could miss a customer request while the mailbox appeared connected. |
| High | A case reference could associate an unfamiliar sender with an existing thread. Attachment evidence and the originating mailbox were hard to establish. | Staff could answer through the wrong mailbox or disclose another participant's conversation. |
| High | Repeated triage could supersede staff decisions. A first-response clock alone could not describe when an existing customer was owed the next reply. | Supervisors had an incomplete view of the team's commitments after follow-up or escalation. |
| High | Customers needed staff assistance to check progress, find an approved answer, or give structured feedback. | Routine status enquiries consumed operator time, and reports lacked a reliable feedback denominator. |
| Medium | Draft fallback language, classification and branding were inconsistent across languages and companies. | Operators had to rewrite replies before approving customer contact. |

## Interface assessment

| Issue | Current evidence | Change and acceptance |
|---|---|---|
| UI-01 · High · Queue | The eight-column queue has separate category and updated columns. Owner is an advanced filter. When a case is at risk, the Due cell replaces its date with a badge. | Keep identity, customer, owner, status, commitment and action visible. Combine classification with identity. Show a timestamp alongside urgency and identify the applicable commitment. The same information must fit a phone card. |
| UI-02 · High · Case | The detail header repeats the latest inbound body. The reply due date and owner sit in the side rail. A long message competes with the action. | Bound the preview, keep the full message in Conversation, surface owner and deadline in the header, and distinguish opening an existing draft from preparing one. |
| UI-03 · High · Exceptions | Mail problems, unfamiliar senders and supporting documents have no consistent route from the queue to the relevant evidence. | Surface outstanding exceptions; show the original message and its attachments in the case. Staff must be able to understand the blocked action and resolve it. |
| UI-04 · Medium · Customer | Existing cases, quality reports and knowledge-gap tracking primarily serve operators. | Give customers a scoped receipt, follow-up, published help, and post-resolution rating. Keep administrative publication and survey analysis on secondary staff surfaces. |
| UI-05 · High · Language | Staff UI resources exist. Reply drafting hard-codes an English fallback and a single company signature; operational triage uses English keywords. | Verify English, Swedish, Spanish and French, including fallbacks and user actions. Reuse shared locale selection. Derive the signature from tenant settings and active agent identity. |

Baseline sources include the SupportInbox and SupportCaseDetail pages and the [earlier mobile case capture](verification/support-discord/evidence/browser/07-mobile-swedish-case.png). The capture predates this checkout. Use current runtime or rendered component evidence for acceptance.

## Milestones and dependencies

| ID | Owner and prerequisites | Implementation | Acceptance and regression |
|---|---|---|---|
| M1 | Support intake and Mailbox adapters. Independent. | Store full inbound messages separately from bounded case summaries. Preserve mailbox and thread identity, handle quoted history and duplicate provider events, move the pending batch forward, and record individual failures. Keep unfamiliar senders separate until staff review. Authorize attachment retrieval through case, company and mailbox. | A long message with a PDF remains readable. A batch larger than the polling limit drains across passes despite a bad message. The same provider event creates one message. A different sender cannot receive previous correspondence. |
| M2 | Support case, triage, SLA, analytics. Independent of M1 storage; integrate follow-up after intake commits. | Distinguish a first arrival from subsequent messages. Record reopen and owner notification, preserve staff priority and escalation. Resolve actual customer tier. Track first reply, pending next reply and resolution with the company calendar, including weekends. | A resolved premium customer's urgent follow-up produces one reopening, one pending deadline, the correct queue order and an accountable owner. Sending a reply clears the pending reply clock. Replaying a message cannot create another notification. |
| M3 | Customer access, satisfaction, public knowledge. Public UI follows the reference. Reuses M2 follow-up. | Issue expiring, revocable links through authorized delivery, limit reads and writes to one case, and expose customer-visible history only. Publish approved answers explicitly. Record resolution feedback and show scores with participation. | Other tenants, expired and revoked links cannot read the case. Internal notes and private knowledge stay private. A customer can submit a follow-up and rate the resolution. Count answers and invitations, including nonresponses. |
| M4 | Drafting and communication. Independent. | Resolve tenant branding, agent identity and recipient/conversation language. Apply them to grounded drafts and localized human-review fallback replies. Retain the delivery safety and approval policy. | Two tenants with different identities receive appropriate signatures. Four languages have reviewed fallbacks. Low-grounding or composition failure stays in review. |
| M5 | Web presentation. Requires reference, M1–M3 contracts. | Integrate the actionable queue and header, use labeled line icons and progressive disclosure, provide contextual review and accessible customer pages. Preserve deep links, browser history and existing reply approvals. | Review, filter, open case, see evidence, reply and return to the same queue on desktop and phone. Validate keyboard access, explicit validation and localized labels. |
| M6 | Integration and verification. Depends on M1–M5. | Generate and inspect the combined SQL Server migration, check the model, build API/Web, and exercise domain, service, wire and UI paths. Keep third-party traffic confined to designated test boundaries. | Record concrete results and outstanding provider acceptance separately. An authenticated support user can process the Swedish billing journey from receipt to reopening and rating. |

Run M1, M2 and the M3 backend in parallel. M4 and the M5 layout assessment can progress while those contracts settle. Integrate additive query fields and components before running M6. Existing localization chats own legacy language catalogs and culture registration. Feature owners supply new resource families in all four languages.

## Pilot acceptance journey

1. Configure a company, its support mailbox and agent identity, a priority customer's agreement, business hours, and an approved public article. Set the trusted customer-facing Web origin for receipt links in `SupportCustomerPortal:WebOrigin`.
2. Deliver a Swedish billing question with quoted history and a PDF amid a backlog larger than one batch. Observe one case, the intact message, accessible evidence and the expected first-response deadline.
3. Assign a human, escalate, and receive a follow-up. Confirm the agent respects the person's decisions and the owner sees the pending action. Review a separate sender's claim without exposing the original case.
4. Review the grounded Swedish reply, send it through the approved path and confirm delivery before marking the first response. Open the customer's scoped link and check the published article.
5. Resolve the case, collect a rating, then submit a customer follow-up. Verify the same case reopens, the correct next-response clock starts, and the staff quality report reconciles. Verify revoked access, unauthorized attachment access and safe delivery retry.
6. Repeat representative staff and customer screens at desktop and mobile widths in Swedish, Spanish and French. Keep loading, empty, expired, failed and permission-denied states actionable.

## Implementation and verification

| Area | Delivered behavior and evidence |
|---|---|
| Intake | A 25,000-character email and its PDF survive ingestion. Agent-service tests exercise the digest, blocked scan, an unfamiliar sender, tenant boundaries, retries past a failed item and recovery of a previously linked attachment. The staff evidence component test exercises the case link, confirmation, refreshed review state and accessible download label. |
| Case handling | Multilingual billing triage, customer tier selection, weekend business hours, follow-up deadlines, preserving manual decisions and replay-safe reopening are exercised against the production Support module with SQLite. The queue and case show the owner and earliest outstanding commitment. |
| Staff workflow | Twenty rendered-component and typed-client checks passed for the queue, case review, reports, delivery, SLA settings, customer agreements and attachment review. They include the phone filter control and the distinct actions for a closed case and an unverified sender. The current checkout's Web project also built successfully to an isolated output directory. |
| Language | English, Swedish, Spanish and French are registered in the Web culture selector. Matching keys and nonempty values were checked across all four languages for 63 customer portal strings, 20 intake strings, 16 desk strings, 23 lifecycle strings and four reply-voice strings. Tenant-authored FAQ answers and customer messages retain their authored language. |
| Deployment | Support owns two migrations following the finance source-constraint migration. Generated SQL and the committed regression both passed against disposable SQL Server LocalDB databases with populated historical tables. The upgrade recovered the original mailbox identity and scheduled only the latest unanswered inbound message in the open case. |
| Customer browser journey | Local Chrome exercised the private receipt, rating, follow-up, case reopening, published help, expired access and staff revocation. Screenshots cover the [staff case](verification/support-sme/browser/case-desktop.png) and the [customer's phone view](verification/support-sme/browser/customer-mobile.png). |

Receipt delivery uses the configured public Web origin and the existing approved email outbox. Attachment download requires the configured document store and a successful virus scan. Local tests use controlled provider and scanner responses. Live mailbox delivery, a deployed scanner and customer acceptance require the corresponding operating environment.

The final focused runs passed 47 API and service tests, 20 staff UI and client tests, two API-to-Web contract tests and one SQL Server migration test. The API run includes the four public-portal scenarios and signature retries before and after commit, with exactly one audit entry per successful edit. These counts refer to separate suites; intermediate runs are excluded.

The [browser acceptance record](verification/support-sme/browser/README.md) includes English, Swedish, Spanish and French captures of the queue and private customer experience. In a 390 × 844 viewport the first case began at 578 px. Browser testing also covered publication and withdrawal of public help, search with no results, satisfaction reporting and a saved company signature.

The focused API build used the current Support files alongside a stable copy of unrelated modules. The full shared-checkout API build on December 1, 2026 stopped in Operations document onboarding, which referenced missing `DocumentOnboardingWriter` and `ClassifyOnboardingDocument.ApplyRecords` members.
