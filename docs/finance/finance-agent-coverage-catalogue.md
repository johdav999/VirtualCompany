# Finance agent coverage catalogue

This document is the checked-in baseline for `finance-agent-coverage-v1`. It is derived from
`FinanceAgentCoverageCatalogue.Manifests`; the completeness tests compare the same metadata with the trusted tool
registry, the Finance authority matrix, planner projection metadata, and effective authority. Coverage never grants
authority. `AgentEffectiveAuthorityResolver` and the P0 actor authorization policy remain authoritative at planning
and execution time.

Catalogue validation runs when the effective-coverage service is constructed. In addition to single ownership, it
requires matching registry and planner action metadata, matching tool versions, a supported scope, known support and
availability-reason values, and non-empty integration/source declarations. This makes an incomplete tool fail closed
before it can enter Laura's effective projection.

## Generated baseline

Updated from code metadata and coverage tests on 2026-12-09.

| Measure | Count |
| --- | ---: |
| Domain workflow capabilities | 21 |
| Classified operations | 188 |
| Registered and singly owned Finance tools | 179 |
| Implemented read operations | 83 |
| Implemented recommend/draft operations | 43 |
| Implemented execute operations | 53 |
| Configuration-dependent operations | 2 |
| Unsupported operations | 1 |
| Permanently human-only operations | 6 |

| Capability ID | Workflow | Baseline coverage |
| --- | --- | --- |
| `finance.daily_cash` | Daily cash and liquidity | Cash evidence, daily priorities, record-linked forecast scenarios, and tracked follow-ups with owners and completion |
| `finance.transaction_review` | Transaction review and categorization | Implemented read, recommend, single-item execute, and bounded per-item-decision batch execute |
| `finance.invoice_review` | Invoice review | Implemented read, recommend, and governed execute |
| `finance.management_reporting` | Management reporting | Implemented bounded P&L read |
| `finance.natural_language_queries` | Bounded Finance questions | Implemented deterministic read |
| `finance.role_analysis` | Finance role analysis | Implemented recommendation |
| `finance.paid_bill_accounting` | Paid supplier-bill accounting | Implemented governed execute |
| `finance.accounting_provider_migration` | Accounting-provider migration | Implemented read, recommend, and governed execute |
| `finance.payables_operations` | Payables, bills, and subscriptions | Mailbox scan, inbox review, verified PDF links, business decisions, internal accounting, supervised Fortnox actions and payment proposals. |
| `finance.subscriptions` | Supplier subscriptions and recurring costs | Agreement and discovery reads, price and duplicate reviews, reviewed bill and receipt matching, agreement-change previews, and cash projections with expected subscription charges. |
| `finance.payments` | Payment preparation and settlement | Batch validation and supervised preparation, owning batch review, recorded execution state, and exact matching of confirmed settlement to bank evidence. |
| `finance.issues` | Finance issues and follow-ups | Source-backed queue, scoped Work tasks, assigned agents, and decisions verified against the underlying record. |
| `finance.customer_billing_receivables` | Customer billing and receivables | Drafts, issue, delivery, recurring schedules, collection cases, reminders, allocations, and corrections through the owning Finance workflows |
| `finance.ledger_financial_reporting` | Ledger, periods, and financial reporting | Ledger reads, report catalog, previews, retained runs and source drill-down, exports and reviewed schedule management |
| `finance.bank_reconciliation` | Banking, imports, reconciliation, and payments | Bounded import-row review and reviewed conflict decisions, versioned reconciliation previews and supervised application, and settlement evidence. Bank connection configuration-dependent. Payment initiation human-only. |
| `finance.advanced_accounting` | Advanced accounting and drafts | Bounded FX, dimensions, schedules, and fixed-asset evidence, deterministic accounting proposals, reviewable accounting drafts, guarded submission, and voucher verification against the retained draft and approval. |
| `finance.close_year_end` | Close and year-end | Current close and audit evidence, assignment and evidence proposals, guarded eligible assignment, and typed evidence tasks. Final authority remains human-only. |
| `finance.compliance_audit` | Compliance and audit | Implemented reads, evidence checklists, audit definition previews, and approval-gated package requests; final filing/sign-off human-only |
| `finance.administration` | Finance integrations and administration | Configuration-dependent; credential changes human-only |
| `finance.approval_governance` | Approval governance | Self-approval permanently human-only |
| `finance.provider_reconciliation` | Ambiguous provider outcomes | Final ambiguity resolution human-only |

The reporting tools use the same calculations, retained runs, exports and schedule ownership rules as the
Finance Reports workspace. A scheduled or provider-backed action shows its owning job or receipt and its
current outcome. See [Reporting Engine implementation](report-engine-implementation.md) for report inventory
and reviewed liquidity monitoring.

The six permanent human-only operations are payment initiation/release, credential and consent changes, final
statutory filing or sign-off, final close/lock/reopen/year-end authority, self-approval, and resolution of ambiguous
provider outcomes. The planner detects explicit requests for these operations before an AI-provider call and returns
the safe preparation or navigation alternative declared by the catalogue. Close status, readiness, blocker, and
history questions remain read intents and are not treated as requests to exercise final close authority.

## Adding or changing Finance coverage

1. Add or change the trusted Finance tool manifest and its selection metadata.
2. Add that tool to exactly one domain-workflow operation in `FinanceAgentCoverageCatalogue.Manifests`. Declare the
   action class, permission, scope, risk, approval behavior, integrations, sources, support state, reason, and safe
   fallback. Do not derive this metadata from a route.
3. Add execute risk metadata to `FinanceToolRiskPolicyCatalog` and a complete Prompt 7 readiness contract to
   `FinanceExecuteToolReadinessCatalog`; preserve the P0 actor/effective-authority checks.
4. Run `FinanceAgentCoverageCatalogueTests`. An unowned, duplicate, missing, action-mismatched, permission-mismatched,
   or risk-mismatched tool fails the test and is excluded from Laura's effective authority projection.
5. Update this generated baseline when counts or workflows intentionally change. A coverage entry documents product
   support; it does not add a grant to any persisted agent profile.

Future unsupported workflows must first become explicit catalogue operations. Permanent human-only declarations must
not be converted into execute tools merely by increasing agent autonomy.
