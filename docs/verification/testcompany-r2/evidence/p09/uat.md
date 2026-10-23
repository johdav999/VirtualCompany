# P09 product profile and UAT ledger

Product: Virtual Company, Blazor Web + authenticated ASP.NET API. Role: seeded disposable owner; foreign actor for refusal. Web `http://localhost:5259`, API `http://localhost:5260`. SQLite and a controlled `SupplierBillTransport`; external sends are not configured. Build identity: `checkpoint.json`.

Reference: `docs/design/references/test-company-r2-scenarios-reference.png`. Browser automation: `scripts/testcompany-r2-p09-uat.cjs`. Local capture sizes: desktop 1440×1000, mobile 390×844. Screenshots use real forms/records. Tall early component captures can include the shell's sticky-header overlay; final viewport captures are the visual acceptance evidence.

| Flow | Steps and expected outcome | Observed / artifacts |
|---|---|---|
| F01 templates | Create test company; select workshop; inspect counts/limits; populate; inspect pinned run. Create fresh services company with explicit confirmation. | Both real populations completed; `desktop-final.png`, `fresh-recovery.png`, `browser-state.json` |
| F02 supplier approval | Submit normal invoice, inspect retained PDF and ordinary inbox; approve with rationale; observe. Repeat overdue and credit against approved original. | `approved_bill`, `approved_overdue_bill`, `approved_credit_note`; `review-*.png`, `scenario-*.png`, PDFs |
| F03 exceptions | Submit duplicate, missing-reference and high-value through same controls; inspect ordinary findings and evidence. | All retain `waiting` / `expected_exception_observed`; duplicate has two input messages, no automatic approval |
| F04 request recovery | Restore a persisted snapshot from the actual duplicate run; reload; retry through UI. | Exact scenario restored; same run count; stored request clears after acknowledgement; `recovered-request.png`. Component tests also inject actual HTTP response loss and verify identical replay bodies/version/generation. |
| F05 fresh recovery | Inject one disposable storage failure, create fresh workshop, inspect failed step, click Resume original operation. | Same operation and new-company mapping complete; `browser-state.json` retains IDs. Source approval/history and new-company empty email policy remain distinct. |
| F06 layout/access | Inspect labelled controls, keyboard focus, 390px viewport and saved Swedish UI preference; attempt foreign actor access. | No horizontal page overflow; `mobile-supplier.png`, `mobile-fresh.png`, `mobile-swedish.png`, `non-owner.png`; real foreign API returns 403. |

## Issue ledger

| ID | Severity | Flow | Defect / acceptance | Final status / regression |
|---|---|---|---|---|
| P09-01 | P1 | F01 | R1 hardcoded template prevents selecting delivered P02 templates. Both forms must post the selected version and show real bounds. | Verified: forms, real populations, wire and Web tests |
| P09-02 | P1 | F02/F03 | R1 supplier control exposes none of P03's six scenarios. Supported inputs and ordinary review/approval results must be accessible. | Verified: all six through browser/API/services and retained PDFs |
| P09-03 | P1 | F04 | An uncertain 503 could discard pending population identity. Retry must retain immutable inputs, including version and supplier generation. | Verified: typed-client/component recovery and real retained-request replay |
| P09-04 | P1 | F06 | Revoked access retained private storage; actor changes could retain supplier name/reference. Clear only the lost actor/company scope and reset private inputs. | Verified: focused permission/actor tests; ordinary refresh and other scopes remain recoverable |
| P09-05 | P2 | F01 | New template picker initially received literal `size`, hiding its count summary. Bind the actual size. | Verified: rendered counts, parent/fresh component regression, `fresh-recovery.png` |
| P09-06 | P2 | F03/F06 | Count label still advertised 1–5 for one-invoice duplicate/credit; Swedish header could collide with Refresh. | Verified: capability-derived count label; mobile wrapping and translated Refresh capture |
| P09-07 | P2 | F05 | Source-company readiness inside fresh form could imply inherited target connections. | Verified: explicit source-readiness explanation and separate target setup links |

No open in-scope product defect was found after these rechecks. Live mailbox/provider acceptance and the final R2 integration/SQL/reset release gate are outside this local UAT packet.
