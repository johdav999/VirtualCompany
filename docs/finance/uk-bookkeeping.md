# UK limited-company bookkeeping

The `uk-limited-company-bookkeeping` policy pack, version `1.0.0`, adds a
product-owned UK starter chart to the existing accounting setup workflow.
It is intended for private limited companies using accrual bookkeeping in GBP.
It is not an official national chart or a statutory accounting certification.

## Use

Open **Finance → Accounting → Setup**, select **United Kingdom · limited company
bookkeeping**, choose the fiscal-year start, and review the starter accounts,
monthly periods and journal series before completing setup. Selecting the pack
defaults the currency to GBP. Preview, completion, direct configuration and
policy-pack changes enforce the pack's GBP boundary on the server.

Setup creates 45 nominal accounts, 13 account-role assignments, 12 monthly
periods, five journal series and management-report mappings through the existing
transactional, company-scoped service. Repeating a completed setup does not
create duplicate accounts or periods. Existing incompatible nominal codes are
preserved and setup proposes distinct internal codes. Review imported account
semantics and existing report mappings before using them.

Use **Chart of accounts → Add account** for company-specific nominal codes.
The existing provider import and accounting migration workflows are unchanged;
this release does not introduce a new CSV chart importer. Account-role resolution
uses account identities, not fixed UK account numbers. Existing approval,
posting, correction, period lock and account-lifecycle rules still apply.

The pack supplies management classifications for non-current assets and
liabilities, cost of sales, depreciation, interest and income-tax expense.
Classifications are persisted in the existing statement mapping tables, including
when setup resolves an imported-code collision. Existing active mappings are
preserved. Management reports use those retained classifications rather than
inferring UK accounting meaning from the number of an account.

## Capability boundaries

Available: general double-entry bookkeeping, governed journal workflows,
trial balance, management financial statements, bank reconciliation and the
existing generic exports.

Unavailable: UK VAT calculation and returns, automated tax-aware invoice and
bill posting, statutory invoice issuance, HMRC MTD filing, corporation-tax
computation/filing, payroll compliance, and FRS 102/105 statutory accounts.
The pack has no tax rules: even a request for `generic-exempt` is rejected rather
than assuming zero VAT. Tax and payroll nominal accounts permit manual
bookkeeping of externally determined amounts; their presence does not enable
tax calculation or filing. No UK VAT-registration or statutory-profile
attestation is collected by this bookkeeping release.

The pack's entity type and accrual method are fixed by its scope. Selecting a
statutory reporting framework and supporting other entity types remain separate
features. Historical Swedish policy definitions, BAS catalogues and statutory
profile flows are preserved.

## Implementation and verification

Owned by `VirtualCompany.Infrastructure.Finance`, registered in
`FinanceModuleRegistration`. The existing company-authorized setup endpoints and
typed Web client are reused. No new database schema or migration is required.

Optional chart reporting metadata is omitted from JSON when absent so existing
immutable policy hashes remain stable. New UK definitions include the metadata in
their hash. Tests cover persistence/replay, currency rejection with no partial
writes, import collisions, custom codes, cross-company access, capability gates,
tax rejection, and the rendered UK setup flow.

Verified on 2026-11-05: 72 focused Finance tests and 13 accounting Web tests passed;
API and Web builds completed with no errors (existing warnings remain).
The Finance set includes a balanced GBP posting with retained policy identity,
idempotent replay and Swedish accounting regressions. UI verification used
rendered component tests; a live browser and production SQL Server were not
exercised. VSTest required execution outside the workspace sandbox after its
local test-host connection timed out inside it.

References used for the design:

- [Sage: custom nominal codes and business-type charts](https://gb-kb.sage.com/portal/app/portlets/results/viewsolution.jsp?solutionid=200427112242606)
- [FRC: FRS 102](https://www.frc.org.uk/library/standards-codes-policy/accounting-and-reporting/uk-accounting-standards/frs-102/)
- [FRC: FRS 105](https://www.frc.org.uk/library/standards-codes-policy/accounting-and-reporting/uk-accounting-standards/frs-105/)
- [HMRC: MTD VAT integration requirements](https://developer.service.hmrc.gov.uk/guides/vat-mtd-end-to-end-service-guide/)
