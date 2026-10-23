# Test company R2 status

Updated: 2026-10-18. **P01–P12 implementation and integrated local verification are complete. Full Release 2 acceptance remains withheld for the three external gates below.** The current [acceptance decision](acceptance.md), [P12 evidence](evidence/p12-2026-10-18/verification.md) and [operations guide](../../testcompany-r2-operations.md) supersede earlier lane-level integration-status statements.

| Prompt | Implementation and current acceptance |
|---|---|
| [P01 execution foundation](p01-execution-foundation.md) | Complete; current generation/lease/policy/old-job and SQL upgrade/concurrency regressions pass |
| [P02 immutable templates and fresh companies](p02-templates.md) | Complete; both templates/sizes, historical-sample policy, fresh recovery and populated-R1 SQL retention pass |
| [P03 supplier scenarios](p03-supplier-scenarios.md) | Complete; all six ordinary intake/review scenarios, seven PDFs and restart/ambiguity/duplicate SQL checks pass locally |
| [P04 simulated banking and approved payments](p04-simulated-bank.md) | Complete; native independent approval, simulated execution/feed, reconciliation/posting and settlement pass; no live banking claim |
| [P05 accounting test organisation](p05-accounting-test-organisations.md) | Complete; exact guarded Fortnox binding/export adapter, controlled HTTP and SQL revision checks pass; actual provider evidence remains gated |
| [P06 bounded schedules](p06-schedules.md) | Complete; durable claims/restart/DST/limits/pause, local cadence and UTC budget behavior verified |
| [P07 customer outcomes](p07-customer-receipts.md) | Complete; native-issued invoice partial/full receipt and overdue follow-up, concurrency/rollback/restart verified |
| [P08 supported reset](p08-supported-reset.md) | Complete; all nine owners required, six durable stages, generation/mailbox barriers, supported baseline restoration and combined unsupported dependencies verified |
| [P09 template/supplier UI](p09-template-supplier-ui.md) | Complete; fresh current browser template/scenario/recovery/access/English/Swedish/mobile acceptance |
| [P10 Finance UI](p10-finance-customer-ui.md) | Complete; current browser native invoice/receipt/overdue/approved payment/settlement/recovery and unavailable/revoked/foreign binding acceptance |
| [P11 activity/reset UI](p11-activity-reset-ui.md) | Complete; current browser schedule/pause, pure/stale preview, blocked/fresh alternative, interrupted/reset recovery, history, access and mobile acceptance; UTC budget labels corrected |
| P12 integration and release decision | Complete locally; missing-owner reset guard and first-sign-in race repaired, stale template/SQL/Marketing expectations corrected, operations/evidence delivered, all owned hosts stopped |

Final passing selections: 217 R2/ordinary API tests, 24 authentication/tenant tests, 1,239 Web, 1,179 Web/API wire, 636 Finance, 56 Domain and 5 Mailbox tests. Eighteen distinct SQL Server cases cover upgrades, preserved ordinary/demo/populated-R1 records, concurrency, restart, fencing and identity recovery. Focused reruns are not added again. API/Web/UAT builds and the EF pending-model check pass. Existing compiler/analyzer warnings remain.

The combined reset acceptance uses one company containing native supplier, receipt, settled simulated-payment, disabled accounting-connection and paused-schedule state. The preview includes all nine owners plus dependency inventory. Unsupported confirmation returns 409 before fencing/deletion, with native state unchanged and a usable fresh-company alternative. Both eligible template baselines restore through all six stages. This is a bounded reset, not erasure of issued/posted/provider history.

| External gate | Current decision |
|---|---|
| R1-G01 actual supplier receipt/extraction | Blocked under the local-only scope; authorised isolated sender/inbox, real received PDF/hash and extraction/review correlations required |
| R1-G02 actual customer recipient receipt | Blocked under the local-only scope; ordinary issue/approval/send and inspected controlled recipient PDF/hash required |
| R2-G03 actual Fortnox test-organisation operation | Blocked pending authorised dedicated organisation/OAuth/operator evidence; actual voucher reference and reconciliation required |

No live send, live payment, accounting-provider write, shared-data reset, deployment or statutory approval was performed. Local simulation and controlled-adapter evidence do not close these gates. All planned R2 capabilities are accounted for; no in-scope product defect is deferred.

Changes remain uncommitted alongside unrelated work on dirty `main`; base commit `198bb02d0e381fb3328f9b23abcf7fbe0697872d` alone is not the delivered implementation. The P12 source/binary manifests identify the tested checkpoints and their precise changes. Preserve the complete working tree and original migration IDs. Historical lane handoffs retain their original evidence; use the current P12 packet for the integrated decision.
