# P09 current-checkout verification

Date: 2026-10-14. Branch `main`, base `198bb02d0e381fb3328f9b23abcf7fbe0697872d`, with preexisting uncommitted R1/R2 work preserved. This packet refreshes the [P09 handoff](../../p09-template-supplier-ui.md); earlier evidence remains intact.

## Product profile

Virtual Company: Blazor Web and authenticated API. Isolated source/build checkpoint: `artifacts/r2-p09-refresh-checkpoint`. Owner `p04-owner`, foreign actor `p04-member`; disposable SQLite and controlled local mailbox transport. Web port 5259, API port 5260. No live sends or provider writes. Existing written prompt and generated `docs/design/references/test-company-r2-scenarios-reference.png` remain the visual target; no significant redesign was needed.

Flows: F01 template selection/population; F02 ordinary supplier approval and retained PDFs; F03 duplicate/missing-reference/high-value review exceptions; F04 actor/company-scoped immutable request recovery; F05 fresh-company recovery and separate target setup; F06 desktop/mobile, Swedish, keyboard and foreign-access refusal. Browser harness: `scripts/testcompany-r2-p09-uat.cjs`.

## Current defect ledger

| ID | Severity | Flow / owner | Observed versus expected | Acceptance and status |
|---|---|---|---|---|
| P09-08 | P2 | F04; supplier/fresh Web components | Changing a component's company while a POST waits cancels its token, but the cancelled mutation correctly skips its final state update. The next context inherited `busy=true`, disabling the form permanently. | Reset busy when replacing the lifetime. Two regression cases failed before repair in `p09-recovery-before.trx`; after repair, both destination scopes are usable and returning to the source replays identical body/company/key. Included in the passing focused/full Web suites. Browser company-change snapshot replay is also exercised. |

The supplier and fresh loaders now reset only their transient busy flag; stored pending identities stay in the original actor/company scope. Existing cancellation guards prevent obsolete mutations from changing the new context. No Shared shape, API route, migration, provider routing, business approval or visual design change.

## Commands and results

All compilation uses `DOTNET_PROCESSOR_COUNT=2`, `-m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false` against the isolated checkpoint. Focused tests use `FullyQualifiedName~TestCompany|FullyQualifiedName~LocalizationQualityGateTests`.

- Focused Web: 33 passed (`p09-web-focused.trx`).
- Full Web: 1,180 passed (`p09-web-full-final.trx`).
- Real Web/API composition and wire authority: 1,110 passed (`p09-wire.trx`).
- Backend template/supplier/fresh/generation regression: 32 passed (`p09-backend.trx`).
- API/Web builds passed through the test projects; disposable UAT host build passed (`uat-build.log`).

There are **2,322 distinct passing tests**, without recounting focused or preliminary runs.

The first full Web run passed 1,153 cases and failed 27 assertions because the isolated checkpoint lacked the existing design references/runbook files. Copying the repository's `docs` tree (excluding accumulated verification evidence) resolved every failure; no assertions or production behavior were weakened. `p09-web-full.trx` retains that initial run. Existing unrelated compiler/analyser warnings remain.

```powershell
$env:DOTNET_PROCESSOR_COUNT='2'
$env:TESTCOMPANY_UAT_EVIDENCE='docs/verification/testcompany-r2/evidence/p09-current'
./scripts/start-testcompany-r2-p09-uat.ps1 -CheckpointPath artifacts/r2-p09-refresh-checkpoint
node scripts/testcompany-r2-p09-uat.cjs
```

The launcher records only its own process IDs. Runtime health checks and shutdown remain separate operations. Fresh evidence directories are required for new disposable hosts because their data does not persist between sessions.

## Browser and PDF acceptance

Fresh real Chrome session at 1440×1000 and 390×844: `browser-run.log`, `browser-state.json`, desktop/mobile captures and ordinary `review-*.png`. Both template populations completed. Supplier normal, overdue and credit-note reached ordinary approved Finance bills; duplicate, missing-reference and high-value remained `waiting` with `expected_exception_observed`. No UI scenario bypassed ordinary approval. Fresh storage-failure recovery resumed the same operation and result company. Selecting the new company exposed empty target email readiness. Changing company preserved the source supplier snapshot; returning and replaying kept the same run count and cleared only the acknowledged snapshot. Swedish rendering, keyboard focus, narrow-page overflow and actual foreign API 403 checks passed. The in-flight cancellation race itself is verified by the two rendered-component regression cases, rather than claimed as a browser-injected lost response.

The visual review compared the generated reference with the current desktop, fresh and Swedish mobile captures: pale background, rounded white panels, labelled stacked fields, compact counts, wrapping provenance and separate setup links remain coherent with the existing shell. There is no open in-scope layout defect after this session.

Seven PDFs were downloaded through the real owner UI. `scripts/testcompany-r2-p09-pdf-check.py` extracted all pages and verified fictional/no-payment labels, reconciled totals, duplicate number/amount identity and its explicit copy warning, credit original invoice and negative amounts, high value and overdue date. `pdf-checks.json` retains hashes. All seven pages were rendered and visually inspected (`*-pdf.png`): legible text and no clipping/overlap. The first harness assertion assumed an uppercase duplicate warning; it was corrected to the renderer's existing exact label, then passed. Existing optional-font notices are in `pdf-render.log`.

The normal sandbox Web host failed DPAPI/Event Log access during real rendering (`web-sandbox-failure.log`). Only its recorded Web PID was stopped and replaced with the same checkpoint build outside that boundary; health and scoped CSS returned 200. The disposable API stayed in the sandbox. All recorded API/Web hosts were stopped after acceptance; no other process or shared database was touched. `host-pids.json` retains ownership evidence.

`checkpoint.json` records source/build input and compiled binary hashes, with any concurrent source drift reported explicitly. The launcher now accepts `-CheckpointPath` so verification does not lock the shared checkout's outputs. This refresh adds two small production state repairs, owning regression coverage and reusable UAT/PDF harness checks. Routes, Shared contracts, registration, schema and final mounting reservations remain as specified in the P09 handoff.

Live receipt/provider tests, production deployment, P10/P11 completion and final P12 release/SQL acceptance are outside this packet. The R1 local-checks-only boundary is preserved.
