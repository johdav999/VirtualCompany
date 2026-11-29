# Great Britain domestic VAT candidate

The `uk-domestic-vat-candidate` policy pack, version `1.0.0`, extends the UK starter chart with domestic VAT accounting and reviewable draft returns. The original `uk-limited-company-bookkeeping` version remains available and unchanged. No statutory validation or HMRC submission is claimed.

## Supported scope

- VAT-registered private limited companies established in Great Britain, GBP accounting and documents, accrual accounting.
- Domestic standard-rate 20% sales invoices and credit notes; domestic purchases with full business input-tax recovery.
- Eight-digit company numbers or Scottish `SC` numbers, and nine-digit GB VAT registrations. Format checks are not Companies House or HMRC verification.
- Invoice tax point, no advance payment, supply on or up to 14 days before issue. Supplier posting currently requires the recorded bill date to match the original invoice/accounting date. Other tax points are rejected rather than guessed.
- Explicit transaction evidence confirming domestic scope, entity/scheme eligibility and tax point. Purchases additionally require a valid supplier VAT invoice and full-recovery evidence.

Northern Ireland, cross-border transactions, reduced/zero/exempt rates, reverse charge, partial exemption, branch VAT registrations and special schemes are outside this version. Entity and transaction classification remain user-attested facts. A qualified UK reviewer must review this candidate and its evidence before production tax use.

## Configuration and documents

Select **Great Britain · domestic VAT candidate** in Finance → Accounting setup. Complete the legal identity, registration dates and VAT registration steps. The legal profile retains a separate `companyRegistrationNumber`; Swedish organisation-number fields are not repurposed. Setup adds the existing 45-account UK starter chart plus output VAT account 2201 and recoverable VAT account 1103, assigning `tax_output_20` and `tax_input` roles. User account codes remain configurable.

Existing bookkeeping companies can use the [UK VAT pilot's guided upgrade](uk-vat-pilot.md), backed by the preview/apply policy-upgrade APIs: create or select the two tax accounts, save the GB legal profile and preview the target pack before applying an effective date. Historical selections and posted evidence are preserved. Changing the selected pack never rewrites historical postings.

The invoice draft editor offers the UK 20% treatment and an explicit scope/tax-point confirmation. Existing approval, numbering, immutable issue snapshots and posting workflows are reused. Evidence and exact policy/rule versions remain attached to accounting lines.

Supplier bills use the authenticated statutory-document registration API before accounting submission, now available through the [pilot's supplier invoice panel](uk-vat-pilot.md). Register the original document with authority `imported`, type `supplier_invoice`, its existing source bill ID, actual supplier identity/address/GB VAT number, invoice/supply/accounting dates, original number and line totals. Set `ukDomesticVatAttested` only after reviewing the declared scope. Attach the original source file through the existing document workflow; a snapshot does not replace the source-file requirement. The bill accounting form accepts the UK classification confirmation and source reference.

The posting guards require the retained invoice date, currency and totals to match the proposed posting. Missing snapshots, expired registrations, unsupported jurisdictions, incomplete evidence and out-of-scope treatments block posting. Source references are retained evidence, not an assertion that the software externally verified them.

For a full supplier reversal, the existing native-credit-note command additionally accepts `creditDocument` and `sourceDocumentId`. For this UK pack both are required: provide the actual supplier credit note, its attachment and `originalIssuedDocumentId`. The service registers and validates the credit inside the accounting transaction and retains the original bill link. It does not manufacture a supplier's credit document. Partial corrections and prior-filed-return error adjustments are outside this milestone.

## Draft VAT returns

Create non-overlapping GBP filing periods starting on or after UK VAT policy activation for the selected UK VAT configuration using the existing VAT-period API. Periods may span several accounting months; omit the optional single-fiscal-period link for a quarter. The reports page can calculate a draft and inspect source vouchers. The existing report-page shortcut creates a period for the selected accounting month; it does not infer HMRC obligations.

The calculation reads posted, immutable tax facts and resolves each retained policy and rule version. It reconciles output/input VAT to the control-account movements and marks returns stale when posted sources change. Recalculation creates another retained version.

| Box | Domestic scope |
| --- | --- |
| 1 | Output VAT, including credit-note offsets |
| 2 | Zero; acquisitions outside this scope |
| 3 | Box 1 + box 2 |
| 4 | Recoverable input VAT, including credit-note offsets |
| 5 | Absolute difference between boxes 3 and 4; signed settlement is also retained |
| 6 | Sales excluding VAT, with pence omitted after aggregation |
| 7 | Purchases excluding VAT, with pence omitted after aggregation |
| 8–9 | Zero; EU goods movements outside this scope |

Boxes 1–5 retain pence. VAT calculations use the versioned pack's line-level nearest-penny rounding. The source contributions keep exact values, voucher/date, source identity/version, policy/rule identity and source checksum. A £1,000 net sale and £100 net fully recoverable purchase yield £200 output VAT, £20 input VAT and £180 payable. Credits create reversing contributions without rewriting the original entries.

Approval/finalization and live HMRC submission are unavailable for GBP returns, enforced in the service and its allowed-action responses. The separate [HMRC sandbox pilot](uk-vat-pilot.md) can submit a reviewed test copy and retain test receipts without changing that boundary. Swedish filing workflows are preserved.

## Persistence and wire compatibility

Migration `20261105162251_AddUnitedKingdomVatDraftSupport` adds the nullable company-registration field and changes persisted return/box filing amounts to `decimal(19,2)`. It uses the existing SQL Server migrations project and applies equally to local and Docker SQL Server deployments. Review before normal deployment; no running database was migrated during implementation. Downgrading after entering UK data would lose the new registration field and fractional filing values.

Existing API integer `filingAmount` and `settlementFilingAmount` fields and positional constructors are preserved. UK clients use the additive nullable `filingAmountWithPence` and `settlementAmountWithPence` fields. The Web UI uses these values when supplied. Legacy values for GBP contain only the whole-pound portion and must not be used to file UK VAT. Five affected existing wire-schema baselines explicitly record the additive fields; no existing field was removed or retyped.

## Sources and review

Implementation source checks performed 5 November 2026:

- [HMRC VAT rates and charging](https://www.gov.uk/charge-reclaim-record-vat): standard-rate scope.
- [HMRC VAT guide, Notice 700](https://www.gov.uk/guidance/vat-guide-notice-700): tax points, invoice information and rounding.
- [HMRC keeping VAT records](https://www.gov.uk/charge-reclaim-record-vat/keeping-vat-records): tax-point distinctions and retained records.
- [HMRC VAT return, Notice 700/12](https://www.gov.uk/guidance/how-to-fill-in-and-submit-your-vat-return-vat-notice-70012): box definitions, pence and settlement presentation.
- [HMRC company-registration glossary](https://www.gov.uk/hmrc-internal-manuals/cotax-manual/com100) and [VAT-number guidance](https://www.gov.uk/hmrc-internal-manuals/enquiry-manual/em3058): bounded identifier formats.

These sources inform the implemented candidate; they are not a professional sign-off.

Validation evidence is recorded in `uk-vat-uat.md`. The UI reference and its written prompt are in `docs/design/references/uk-draft-vat-return-reference.png` and `uk-draft-vat-return-prompt.txt`.
