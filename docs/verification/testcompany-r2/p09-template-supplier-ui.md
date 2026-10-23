# R2-P09 — template, supplier scenario and fresh-company UI

Date: 2026-10-14. **Implemented and locally verified.** Scope: P09. Live mailbox receipt/provider acceptance and integrated R2 release acceptance remain separate gates.

## Delivered behavior

The existing owner-only `/settings/test-company?companyId=…` surface and `/test-companies/new` entry remain in place. Population and fresh-company forms consume the P02 catalogue through a reusable `TestCompanyTemplatePicker`. Both `fictional-services/1` and `fictional-workshop/1` are selectable. The selected size shows actual customer/supplier/product/history counts and opening cash, immutable version/hash, seed/date bounds, payment terms, starting-data limits and server capability/readiness information. Fresh-company readiness explicitly describes the **source**; resulting-company connections, permissions and accounting require separate setup. Retained runs display their own pinned version/hash/generation and inputs.

Supplier controls consume all six P03 definitions: normal, duplicate, missing-reference, high-value, credit-note and overdue. Inputs use the supported net/count bounds, positive entered credit magnitude, conditional purchase reference/original approved bill, controlled sender/receiver, explicit dates and company currency. The server retains authority over thresholds, ownership, generation, original-bill eligibility, mailbox isolation and permissions. The UI never chooses a provider route or approves a bill.

History distinguishes expected from observed outcomes, and an expected review exception from ordinary approved completion. Message, attachment, extraction, duplicate and review evidence links lead to the actual owning bill-inbox detail; native/original bills have native Finance links. Retained original and duplicate-copy PDFs are downloadable. Finance links preserve company and operational source context.

Uncertain requests retain immutable actor/company-scoped snapshots. Population keeps its template; supplier snapshots include scenario version, generation and complete inputs. Ordinary refresh/reload recovers the same identity, including legacy `supplier` requests using the original R1 route. A 503 no longer discards a population request with an uncertain outcome. Access loss removes private state and clears that actor/company's stored snapshots; changing actor resets private supplier inputs. Fresh result selection remains deliberate, with separate source/result, mailbox and accounting links.

Lane-local `TestCompanyScenariosResources` provides matching English and Swedish resources. Responsive fields and wrapping provenance retain keyboard labels/focus styles. Mobile headers wrap to avoid the longer Swedish title colliding with Refresh. Backend diagnostic/starting-data strings are displayed as returned by the owning API.

## Actual contracts and mounting

All wire shapes remain in Shared. New partials use the existing `ICompanyApiTransport`, cancellation, authentication forwarding and safe problem mapping:

| Client method | Existing authenticated route |
|---|---|
| `TemplatesAsync` | `GET /api/test-companies/{companyId}/templates` |
| `ExecutionAsync` | `GET …/execution` |
| `SupplierScenariosAsync` | `GET …/supplier-scenarios/capabilities` |
| `SupplierScenarioRunsAsync` / `SupplierScenarioRunAsync` | `GET …/supplier-scenarios` / `…/{runId}` |
| `RunSupplierScenarioAsync` | `POST …/supplier-scenarios` |

Existing population, fresh create/list/resume, supplier observation and PDF routes/constructors are preserved. No service registration, schema change or migration is required for P09.

The parent mounts supplier, existing customer and fresh controls in that order. P10 retains ownership of `TestCompanyCustomerInvoiceControls` and its Finance surface; P11 remains a separate activity/reset settings route. P12 may mount additional **completed** Finance components beside/after the existing customer control and add the activity link once ready. No schedule/reset/payment placeholders were added. The shared status file remains with the integration coordinator.

Two prerequisite compilation repairs were necessary in the current shared checkout: use the existing provider-name check instead of the unavailable SQL Server extension in Persistence, and remove a reference to a nonexistent schedule-outbox topic from reset eligibility. Schedules use their own persisted occurrence processor; unknown pending outbox topics still block reset. No reset functionality or migration was redesigned by P09.

## Reference and visual comparison

The written [reference prompt](../../design/references/test-company-r2-scenarios-reference-prompt.md) preceded built-in ImageGen generation of the [reference image](../../design/references/test-company-r2-scenarios-reference.png). The implementation follows its pale workspace, white rounded cards, labelled forms, compact count summary, prerequisite inset and wrapping provenance. Existing shell/navigation and authoritative backend counts/currency replace invented example values in the generated reference. Final desktop/mobile captures are in [evidence/p09](evidence/p09/).

## Verification

### 2026-10-18 current-checkout verification

The P09 capabilities remain implemented. A further population-page context defect (P09-09) was reproduced and repaired: a delayed request could leave the destination company busy, and its late completion could clear a newer request's busy state. The parent now resets transient state with its lifetime and only finishes mutation state for the current token. The regression verifies real query navigation, overlapping delayed responses and exact original-request replay. All 60 focused P09/localisation tests passed. The full Web run passed 1,224 tests with one unrelated Marketing fixture failure; it is not reported green. The current API/wire build is blocked by an unrelated Marketing controller calling a missing `ResumeAsync` service method. Fresh desktop/mobile Chrome and seven PDF checks passed using the current Web build against the prior verified disposable P09 API checkpoint; this is explicitly not current-checkout API integration. The [dated verification packet](evidence/p09-2026-10-18/verification.md) records the repair, build identities, results and boundaries; earlier packets below retain their original dates and scope.

The subsequent [Marketing blocker recheck](evidence/p09-2026-10-18/marketing-blocker-recheck/verification.md) clears both failures above: API build passes with zero warnings/errors, the repaired complete Web suite passes all **1,229 tests**, the focused Marketing API suite passes **50 tests**, and the previously blocked current-checkout P09 wire check passes. The publication interface correction was already present in the shared checkout; this follow-up repaired the populated Marketing workspace fixture and its action selector. The earlier browser run retains its recorded API checkpoint boundary.

### Current-checkout refresh

The current P07/P08-integrated checkout is now reverified in the isolated `artifacts/r2-p09-refresh-checkpoint` build. A further recovery defect (P09-08) was reproduced and repaired: supplier/fresh components inherited a busy flag when changing company while a request waited. Their loaders now reset that transient flag while retaining the original actor/company-scoped immutable request. Two regression cases fail before the repair and pass afterward, verifying usable destination forms and exact request replay on return.

- Full Web: **1,180 passed**; focused Web/localisation: 33 passed (a subset).
- Real Web/API composition and wire authority: **1,110 passed**.
- Backend template/supplier/fresh/generation regression: **32 passed**.
- API, Web and disposable UAT host builds passed. **2,322 distinct passing tests**, excluding focused/preliminary reruns.
- Fresh Chrome desktop/mobile session passed both templates, all six supplier cases, ordinary bill review/approval, fresh recovery with the same result-company mapping, source/result setup separation, company-change snapshot recovery, Swedish layout, keyboard focus and foreign-owner refusal.
- Seven retained PDFs passed identity/reference/amount checks and all pages were rendered and inspected. The PDF harness was corrected to match the renderer's actual mixed-case duplicate-copy label; no supplier output change was necessary.

The [current evidence packet](evidence/p09-current/verification.md) records the exact source/build hashes, current screenshots, before/after tests, browser results and runtime boundary. Original evidence below remains historical. No migration or P10/P11 UI was changed in this refresh. P12 and live mailbox/provider acceptance remain open.

### Initial implementation evidence

| Check | Final result | Evidence |
|---|---|---|
| Complete Web suite, including 30 focused test-company/localisation cases | **1,177 passed** | [TRX](evidence/p09/p09-web-full.trx) |
| Real Web/API composition and wire authority/schema cases | **1,110 passed** | [TRX](evidence/p09/p09-wire.trx) |
| Backend template, supplier scenario, fresh, generation and extra reset regression | 48 passed; one unrelated reset-fixture setup failure in the initial run | [Initial TRX](evidence/p09/p09-backend-regression.trx) |
| The failed reset fixture, after its shared-checkout correction | **1 passed** | [Targeted TRX](evidence/p09/p09-reset-fixture-recheck.trx) |
| Web/API/UAT compilation | Passed as part of the builds above | [Commands and logs](evidence/p09/commands.md) |
| Real Chrome desktop 1440×1000 / mobile 390×844 | Passed | [Browser packet](evidence/p09/browser-state.json), [UAT ledger](evidence/p09/uat.md) |
| Retained supplier PDFs and rendered inspection | Seven PDFs retained: six scenarios plus intentional duplicate copy | [PDF checks](evidence/p09/pdf-checks.json), [duplicate-copy render](evidence/p09/duplicate-copy-pdf.png) |

There are **2,336 distinct passing tests** across the final Web/wire suites and the backend regression plus targeted fixture recheck. The initial reset failure was a duplicate external-account fixture key, unrelated to these UI changes; the current P08 test already contained its correction, and P09 did not modify that test. Do not count preliminary/focused reruns again or treat this as P08/P12 release acceptance.

Browser flows used the real authenticated API, business services, outbox, scanner, extraction and ordinary review with a disposable SQLite database and declared controlled local mailbox transport. Both templates populated. Normal/overdue/credit scenarios completed after ordinary UI approval; duplicate/missing-reference/high-value remained waiting with `expected_exception_observed`. Reloaded supplier request replay kept the same run count and cleared the retained snapshot after acknowledgement. A fresh workshop with an injected storage failure resumed the original operation and completed with the same result-company ID. Fresh services selection retained separate connection readiness. Foreign access was denied; non-owner rendering and access-loss storage cleanup have focused component coverage. The duplicate copy retains invoice identity/amount and an explicit duplicate label; the credit retains its original invoice reference and negative totals.

Windows DPAPI/Event Log restrictions prevented the sandboxed Web host from rendering normally. The verification Web host ran outside that boundary in Development with the scoped CSS manifest. Only recorded P09 processes were managed; no shared database/company was reset and no real mail/payment/accounting provider was called. Browser automation locator/timing corrections and the temporary build-output lock are recorded in the command notes.

## Checkout and external gates

Branch `main`, base `198bb02d0e381fb3328f9b23abcf7fbe0697872d`, with the preexisting uncommitted R1/R2 work preserved. The base commit alone does not contain these capabilities. [Source/build hashes](evidence/p09/checkpoint.json) identify the lane files and exact compiled UI/UAT host; the shared checkout continued changing in other lanes. P09's tested UAT host consumes the delivered P02/P03 APIs and does not establish final combined P08/P12 schema acceptance.

R1 G01/G02 and any actual provider tests remain blocked under the selected local-checks-only scope. This delivery establishes P09's local implementation and controlled UAT, without asserting live receipt, SQL upgrade acceptance for other lanes, production deployment or statutory approval.
