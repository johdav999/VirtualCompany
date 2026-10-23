# Release 2 integrated acceptance

Date: 2026-10-18. **P01–P12 local implementation and integrated local verification are complete. Full Release 2 acceptance is withheld** pending R1-G01, R1-G02 and R2-G03 actual external evidence below. This is the P12 decision for the combined uncommitted checkout, not an aggregation of historical lane pass counts.

## Scope and identity

Base Git commit `198bb02d0e381fb3328f9b23abcf7fbe0697872d` does not contain the uncommitted R1/R2 implementation. The [current evidence packet](evidence/p12-2026-10-18/) retains source/build manifests, test reports, browser identities and PID cleanup. Preserve the complete tested working tree. No deployment, statutory sign-off or live-provider acceptance is implied.

The [operations guide](../../testcompany-r2-operations.md) is the current setup/recovery/support authority. Earlier P01–P11 handoffs retain their historical evidence; this packet supersedes their stale integration-status statements. No schema ID, snapshot or external-provider permission is changed by P12.

## Release-plan coverage

Numbers refer to the nine Release 2 acceptance criteria in the [two-release plan](../../../testcompany-releaseplan.md). Automated and SQL results refer to the current packet; browser evidence is collected again on the current build.

| Criterion | Implemented observable behavior | Automated / SQL evidence | Browser / adapter evidence | External boundary |
|---|---|---|---|---|
| R2-1 supplier catalogue | Normal, duplicate, missing reference, high value, credit and overdue use guarded durable email ingestion, ordinary validation/review and retained PDF/message records | `TestCompanySupplierScenarioTests`, `TestCompanySupplierBillTests`, supplier SQL concurrency/restart; owning credit policy tests | P09 six scenarios, review links and seven PDFs through controlled transport | R1-G01 actual provider receipt/extraction remains open |
| R2-2 customer outcomes | Partial/full receipts use actual simulated input/feed/allocation/journal; overdue creates ordinary follow-up without sending | `TestCompanyCustomerScenarioTests` and SQL lost-commit/rollback/restart/concurrent claims, collections/settlement Finance tests | P10 native issue/approval, partial/full balance and overdue flows | Simulation, not real banking; R1-G02 recipient delivery remains open |
| R2-3 approved payments | Current binding/owner/generation and normal independent batch approval; simulated outcomes/feed/native settlement, no live route fallback | `TestCompanySimulatedBankTests`, bank SQL concurrent workers, payment/feed Finance regressions | P10 independent approval, provider completion separately from settlement and ledger evidence | No external bank sandbox claimed or required for baseline |
| R2-4 accounting | Exact operator-approved test organisation and current owner binding/metadata; approval/outbox/payload-bound voucher export; unavailable is visible | Accounting API/Finance tests, real adapter against controlled HTTP, binding-revision SQL check | P10 unavailable/foreign/revoked readiness; P12 disabled connection blocks reset | R2-G03 authorised Fortnox organisation and actual voucher/reconciliation evidence remain open |
| R2-5 schedules | Durable occurrence identity, restart recovery, timezone/DST/catch-up and finite budgets | Schedule Domain/API/SQL concurrency/restart/claim tests; receipt scheduled-key recovery | P11 create/update/start/generated run; actual processor under explicit disposable clock | Does not alter production host/provider time |
| R2-6 pause | Prevent new reservations, optionally cancel unclaimed work, retain running/queued results | Schedule API/SQL pause/drain/limits tests | P11 persisted pause and generated-run/history links | No recall of accepted mail/payment |
| R2-7 templates/restarts | Both immutable templates/sizes reproduce values, fresh companies isolate bindings; supported baseline resets restore pinned version | Template invariants/API/SQL fresh recovery; P12 both-template/all-owner reset tests | P09 both templates/fresh recovery; P11 confirmed supported reset | Completed historical samples are fixtures, not native settlements |
| R2-8 reset integrity | Six durable checkpoints, generation fence, stale-work/scan rejection, permanent mailbox identity barrier, preserved audit and same-operation recovery | Reset API/SQL interruption/concurrency, execution-generation and mailbox-identity tests; all EF save paths | P11 read-only preview, stale refusal, dropped acknowledgement/reload/recovery and retired links | Disposable baseline scope; external history is preserved |
| R2-9 unsupported dependencies | Combined participant inventory refuses manual/unknown/immutable/provider dependencies before deletion; usable fresh alternative | Reset unsupported/unmapped-SQL cases; P12 missing participant fail-closed regression | P12 same-company supplier, settled payment, receipt, accounting connection and paused schedule preview; rejected confirmation preserves records | Issued/imported/posted configurations require fresh company |

Cross-cutting R1/ordinary/legacy protection: current API test-company regressions, onboarding/demo/outbox/architecture checks, complete Web/Finance/Domain/Mailbox suites and real Web/API wire composition. Pre-R1 SQL upgrade retains ordinary and Sales demo companies/cash; separately populated R1 upgrade retains customer, supplier, invoice, bill, account, run/profile and exact migration history across a new DbContext. SQL-specific evidence uses SQL Server; browser SQLite evidence is not substituted for it.

## Integration ownership

Platform owns generation/provider-binding policies. Operations owns population/fresh/supplier orchestration, schedules, reset and outbox dispatch through Application interfaces. Finance owns customer receipts, simulated banking, accounting and their ordinary business decisions. Mailbox owns actual inbox/send/reset isolation. Registration tests resolve the actual composed services, require unique owner keys/scenario identities/provider verifiers and all nine reset participants. The facade remains module composition only.

The three completed routes are mounted: main controls at `/settings/test-company`, Finance from the existing customer card at `/settings/test-company/finance`, and Activity/reset from Settings at `/settings/test-company/activity`, each with company context. No placeholder or duplicate parent/navigation patch is needed. Wire shapes remain Shared-owned; lane-local English/Swedish resources and normal company navigation remain intact.

## Findings and results

The [UAT ledger](evidence/p12-2026-10-18/uat.md) records reproductions, fixes, evidence and final state. The [verification report](evidence/p12-2026-10-18/verification.md) records commands, source/binary checkpoints, original failures, corrected results and cleanup. Passing final selections: 217 R2/ordinary API checks, 24 authentication/tenant checks, 1,239 Web, 1,179 wire, 636 Finance, 56 Domain and 5 Mailbox tests; 18 distinct SQL Server checks across API/Finance. Focused repeat counts are not added again. API/Web/UAT builds and the EF model check pass. Existing compiler/analyzer warnings remain.

P12-01 closes a fail-open integration assumption: the reset coordinator originally required only its five initial owners. Missing supplier/bank/accounting/customer participants now make the entire preview unsupported before fencing. P12-02 updates six obsolete template assertions to the existing historical-completed-sample policy, including provenance and absence of actual receipt allocations. P12-03 repairs the old-schema accounting fixture, P12-04 includes the delivered Marketing worker in the exact DI expectation, and P12-05 corrects English/Swedish schedule-budget wording to UTC. The populated-R1 upgrade now proves exact customer/supplier/invoice/bill retention.

P12-06 fixes a first-sign-in race exposed by browser acceptance. A losing isolated user insert now recovers the committed exact provider/subject identity after a unique-key conflict; it never recovers by email or hides other pending writes. Deterministic SQLite/SQL Server tests, ordinary authentication/tenant regressions, twelve simultaneous API requests and two parallel browser pages verify the repair and unchanged owner-access refusal. R1 business approval and Finance reset constraints are not weakened.

Both templates, all six supplier scenarios and seven PDFs, native receipt/overdue/approved simulated payment flows, schedules, supported/blocked/interrupted reset, combined dependency refusal and desktop/mobile English/Swedish controls passed. All owned browser hosts are stopped; the six acceptance ports have no listeners. No in-scope product defect remains deferred. The local bank simulation is complete without live banking credentials; controlled mailbox/accounting adapters do not replace the external gates below.

## External acceptance gates

| Gate | Status and exact remaining evidence |
|---|---|
| R1-G01 live supplier receipt/extraction | Blocked by current local-only scope and absence of an authorised live acceptance environment. Supply dedicated sender/isolated Finance inbox, normal secure credentials and extraction configuration; retain sanitised actual received message, PDF/hash, extraction, review and bill correlations. Provider submission alone is insufficient. |
| R1-G02 customer recipient receipt | Blocked by the same scope. Use ordinary accounting readiness, approval, issue/render/send to an approved controlled recipient and inspect its real inbox. Retain recipient PDF/hash and native approval/issue/delivery references separately from provider acceptance. |
| R2-G03 Fortnox dedicated test organisation | Blocked until an authorised organisation/OAuth connection/operator evidence tuple is supplied. Verify an ordinarily approved committed journal at that exact database and retain the actual voucher reference and reconciliation evidence. Controlled HTTP results are adapter evidence only. |

No additional provider support is claimed. A future external bank sandbox or other accounting provider requires its own implemented adapter and separately authorised evidence. Do not fill any missing gate by resending an ambiguous action or reusing production credentials. Local implementation and unaffected verification must be complete even while these gates remain blocked; full Release 2 acceptance remains withheld until required real receipts/provider evidence pass.
