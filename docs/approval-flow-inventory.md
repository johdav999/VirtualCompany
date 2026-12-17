# Approval flows

Work is the discovery queue for company approvals. Some workflows have their own
decision surface. Others ask users to initiate work on the record and review the
request in Work. This inventory covers the registered target types and related
product controls found in the repository.

## Bill and invoice approvals

| Request | Where it is reviewed |
|---|---|
| Supplier bill accounting and payment proposal | The supplier bill at `/finance/supplier-bills/{billId}?companyId={companyId}&approvalId={approvalId}`. Accounting approval and payment approval are separate requests. |
| Supplier bill agent posting action | The same bill with `postingApprovalId={approvalId}`. The bill API verifies the approval against the posting execution and the original review binding. |
| Customer invoice business review and ledger posting review | The customer invoice at `/finance/invoices/{invoiceId}?companyId={companyId}&approvalId={approvalId}`. |
| Customer invoice issuance | The approval step of `/finance/invoices/drafts/{draftId}?companyId={companyId}&approvalId={approvalId}`. |
| Xero customer invoice export | The Xero section of the invoice draft with `exportApprovalId={approvalId}`. Export approval is a separate request from invoice issuance. |
| Supplier bill intake, Fortnox registration, cancellation, credit and enrichment | The bill intake or bill detail already has in-flow review controls for these operations. Provider-wide write requests can also appear in Work. |
| Customer invoice refunds and write-offs | The invoice lifecycle panel already has an inline reviewer for current correction requests. Some correction history links still lead to Work or the compatibility approval page. |

## Other approval flows

| Area | Decisions and current entry points |
|---|---|
| Payments and treasury | Payment batches have their own approval and rejection controls on the batch detail. Treasury sources and scheduled receivables work have dedicated approval targets. Receivables exposes review controls for invoice schedules and collection reminders. |
| Accounting | Manual journals, VAT returns, FX revaluation, allocations, accounting schedules, and close tasks and waivers create their own requests. Their workspaces show readiness, status or posting controls. Several still depend on Work for the decision. |
| Provider administration | Accounting-provider mapping, cutover, activation and closure each have separate review targets. The migration workspace links to the requests. Other provider writes, including Fortnox writes, use the generic integration approval when they lack a proven native record destination. |
| Sales | Meeting invitations, change requests and change proposals have dedicated targets. Sales also has in-flow lead qualification controls. |
| Marketing and Products | Channel actions, video reviews, public offers, lifecycle journeys and catalog revisions have dedicated targets. Catalog publication uses the Products evidence and the Work approval. |
| Planning and operations | Operating plans, operating decisions and annual plan versions have dedicated approval targets. Task, workflow and agent action approvals cover cross-module and policy-bound work. |
| Support | Reply delivery and refund requests originate on the case. Refund approvals link from the case to Work. Support Memory has its own approve and reject controls. |
| Finance reporting and evidence | Report-definition reviews and audit-package sign-off have local decision controls. These are separate from routine invoice approvals. |

The registered target list is in [ApprovalEnums.cs](../src/VirtualCompany.Domain/Enums/ApprovalEnums.cs).
Several business flows share the task or action target. Approval, posting, issuing,
payment initiation and provider execution are distinct workflow operations.
