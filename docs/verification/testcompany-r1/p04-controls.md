# P04 — Owner controls acceptance

Implemented on 2026-10-13 in the existing `main` checkout; changes remain uncommitted.

The Settings hub links to `/test-companies/new` and owner controls at
`/settings/test-company?companyId=...`. The shell and company picker expose the
persistent test marker. Creation selects the new ordinary workspace. Controls
use typed, company-scoped clients for profile, revisioned email policy,
population and persisted runs. Session storage retains request snapshots and
keys across uncertain responses and reconnects. Permission loss clears private
controls; cancelled requests cannot project another company's result.

The existing design reference is
`../../design/references/test-company-controls-reference.png`; P05 extends its
form/card layout. Existing shell components take precedence over the generated
reference's illustrative branding. English and Swedish resources are provided.

## Verification and evidence

The disposable `TESTCOMPANY_UAT=1` adapter runs the real composed API with isolated
SQLite persistence, authenticated test subjects, controlled document storage and
the real outbox processor. It never uses an application database or an external
mailbox. `scripts/start-testcompany-uat.ps1` records owned process IDs and logs.
The browser scripts use the bundled Playwright package and installed Chrome.
The in-app browser tool was unavailable because its kernel assets could not be
written, so Playwright was the browser adapter.

Browser flows passed: creation and ordinary selection, policy save, population
with a real document-storage interruption and durable retry, refresh, completed
run inspection, and ordinary invoice navigation. Desktop (1440×1000) and mobile
(390×844) controls have no page-level horizontal overflow. The population table
retains its own horizontal scrolling on narrow screens.

Authoritative captures: `evidence/p04-created-controls.png`,
`p04-population-retry.png`, `p04-population-completed.png`,
`p04-ordinary-invoice-record.png`, `p05-final-desktop.png` and
`p05-final-mobile.png`. The current company/run references are retained in
`evidence/p05-browser-state.json`.

Focused component/client/localisation tests passed in `p05-web-final.trx`
(13 cases). The composed API-to-Web contract passed in `p05-wire.trx` (1 case).
Owner/tenant enforcement also remains covered by the P01–P03 API suites and P05
owner-removal cases. Browser coverage used an owner; permission-loss and
non-owner UI coverage used components plus authenticated API tests.

## Resolved UAT findings

| ID | Severity | Finding | Acceptance / regression | Result |
|---|---|---|---|---|
| TC-UI-01 | P2 | Creation/document labels fell back to resource keys | Real labels displayed; localisation gate | Fixed and verified |
| TC-UI-02 | P2 | Child supplier card missed the parent's scoped padding | Match existing card padding and typography | Fixed; desktop capture |
| TC-UI-03 | P1 | Run table minimum width expanded the whole mobile grid | Page width stays within 390 px; table scrolls locally | Fixed; mobile browser assertion |
| TC-UI-04 | P1 | Test record links inherited the Web client's Fortnox read default | Explicit `financeSource=operational`; actual invoice detail opens | Fixed; component assertion and browser record capture |
| TC-UI-05 | P1 | Late mutations could update controls after context cancellation | Check cancellation after mutation responses; clear private state on denial | Fixed; focused context/permission checks |

No P04 schema change is required. Provider delivery, statutory readiness and
native/mobile application acceptance are separate from these local Web checks.
