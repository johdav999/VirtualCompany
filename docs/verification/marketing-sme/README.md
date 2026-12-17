# Marketing campaign workspace acceptance

The browser check uses the Blazor Web application, the composed ASP.NET Core API, and the repository's in-memory SQLite fixture. The opt-in `MARKETING_SME_UAT=1` mode extends the P01 owner and P05 renewal campaign with approved social copy and a simulated LinkedIn destination. The fixture removes hosted delivery workers.

## Acceptance cases

| Case | Expected outcome |
|---|---|
| Campaign decision | The owner can select the renewal campaign, identify the next decision, and open the relevant work on desktop and a 390-pixel viewport. |
| Publishing week | The campaign calendar displays seven dates in the company's time zone, identifies its destination and publishing state, and exposes the disabled delivery setting. |
| Prepare a post | From a date slot, select the destination and an approved variant. The preview shows the selected copy and the channel limit. Preparing creates a proposed action. |
| Change a time | Changing the time cancels the previous slot and creates a replacement requiring its own publishing approval. |
| Campaign results and journeys | Results remain scoped to the selected campaign. The specialist menu opens the lifecycle workspace. |

## Reproduce the browser check

Build the Web and Workspace.Uat projects from the same checkout. Start the UAT host from the repository root with `MARKETING_SME_UAT=1` and a dedicated loopback URL. Start Web from its project folder with its API base URL pointing at that fixture and development identity `p01-owner` / `p01-owner@example.com`. Use the Web host instructions in `src/VirtualCompany.Web/AGENTS.md`.

Run `node docs/verification/marketing-sme/check-workspace.cjs http://localhost:5562` with a local Playwright installation and Edge. `PLAYWRIGHT_MODULE` may point to the installed Playwright module. The script writes the screenshots and a JSON record of headings, visible actions, errors and viewport dimensions next to this file.

## Public inquiry and welcome editor

The acquisition captures use production Razor components with isolated synthetic company data. The component tests exercise the edit action, submit an inquiry with the optional email checkbox clear, and verify the receipt. Edge renders the exported components with the Web application's Bootstrap, application and scoped styles at 1440 × 960 and 390 × 844. These screenshots cover the form and editor without the surrounding authenticated navigation. No provider credentials or email delivery are involved.

```powershell
$env:MARKETING_ACQUISITION_UAT_OUTPUT = Join-Path (Get-Location) '.codex-build/acquisition-render/markup'
dotnet test tests/VirtualCompany.Web.Tests --filter FullyQualifiedName~MarketingAcquisitionPanelTests
node docs/verification/marketing-sme/check-acquisition.cjs
```

The public form distinguishes the approved offer heading from the action “Send inquiry”. The editor renders the selected offer version, draft subject and message. The browser check verifies the unchecked consent control, required email and absence of horizontal overflow. Evidence is recorded in [the acquisition browser results](acquisition-browser-results.json), the [desktop form](offer-desktop.png), [mobile form](offer-mobile.png), [desktop editor](welcome-editor-desktop.png) and [mobile editor](welcome-editor-mobile.png).

## Regression coverage

The API and Web test classes named `MarketingPublishingCalendarTests` cover approved-copy and destination selection, cross-tenant scope, manager permissions, stale versions, repeated requests, uncertain delivery, accessible readiness actions, and both daylight-saving transitions.

## Defect found by the composed browser check

The first seeded marketing page took 180 seconds to return from server rendering. The calendar also timed out when called directly with the fixture owner's identity. Managed thread stacks from the disposable API showed repeated resolution of the campaign inquiry capture registration. The dependency chain ran from marketing operations through agent analysis, campaign acquisition and website lead capture back to marketing operations. The agent's acquisition evidence requires a read-only query.

After agent analysis switched to the independent acquisition read, the same owner's request returned HTTP 200 in 0.18 seconds against the seeded fixture.

## Browser results on 1 December 2026

The final Edge run passed all five acceptance cases against the composed API and Web application. The selected campaign was **P05 renewal launch**. Its description, five-lead goal, recovery explanation and **Review delivery issue** action were visible on both screens. The decision panel began 451 pixels from the top on desktop and 634 pixels from the top on mobile. The action's lower edge was at 513 and 813 pixels respectively, inside both viewports. Nine interactive states produced no page exceptions, visible error alerts or horizontal page overflow.

| Evidence | Observed outcome |
|---|---|
| [Desktop campaign](campaign-desktop.png) and [mobile campaign](campaign-mobile.png) | The desktop campaign list became a labelled selector on mobile. Both displays kept the campaign goal and next action together. |
| [Desktop week](calendar-desktop.png) and [mobile agenda](calendar-mobile.png) | Seven company-local dates, the approved invitation's proposed post, publishing controls and the disabled-delivery explanation were visible. |
| [Post editor](calendar-prepare.png), [prepared post](calendar-prepared.png) and [replacement](calendar-rescheduled.png) | The owner chose the LinkedIn destination and reviewed the exact 93-character invitation before saving. Moving the post produced a grey cancelled original and a selected, proposed replacement with its own approval action. |
| [Campaign results](campaign-results.png) and [customer journeys](journeys-desktop.png) | The initial results page showed four recorded acquisition measures. The specialist journey page showed the offer, welcome setup and mailbox requirements for the same campaign. |

[Machine-readable browser observations](browser-results.json) record the route, headings, viewport, visible actions and any alerts for each screenshot. The test used an in-memory tenant with simulated accounts. Live delivery and real-provider credentials require separate deployment verification.

The captures preceded a final CSS spacing adjustment between the objective and deadline. Both disposable hosts were stopped after verification, and both loopback ports were released.
