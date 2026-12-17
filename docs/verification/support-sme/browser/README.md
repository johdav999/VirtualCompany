# Customer support browser verification

The screenshots show interactive Blazor components in Chrome against the composed API and a disposable SQLite database. Nordholm Services, its people, cases and help article are fixtures. The fixture obtains the private receipt from the production access service and records a controlled delivery. The browser then uses the normal customer and staff routes. External mail delivery and a physical mobile device were outside this run.

The operator viewport is 1440 × 960 and the desktop customer viewport is 1200 × 900. Mobile captures use 390 × 844 CSS pixels. The English queue, case conversation and customer page were exercised at both sizes. For the other three languages the driver selects the operator’s saved preference through the test API and applies the same browser culture to the customer page. Case subjects and published answers are authored tenant content and retain their original wording.

## Reproduce locally

1. Launch `tests/VirtualCompany.Workspace.Uat` on `http://localhost:5541` with `SUPPORT_CUSTOMER_UAT=1` and `ASPNETCORE_ENVIRONMENT=Development`. It creates a new fixture for each process. The composed validation build also selected `SUPPORT_DISCORD_UAT=1` to enter the shared Support test host on the baseline runner. Its loopback-only fixture endpoint supplies the private case URL directly to the automated browser.
2. Launch `src/VirtualCompany.Web` on `http://localhost:5542` in Development with `ApiBaseUrl=http://localhost:5541` and the test identity from `SupportDiscordFixture.Client`. The harness uses the existing development-header authentication path for the disposable operator.
3. Run `node scripts/support-customer-uat.cjs` from the repository root with Chrome installed. `PLAYWRIGHT_MODULE` can point at an installed Playwright module. Start a fresh fixture before repeating the entire run because the operator revokes the customer link.

`result.json` records the successful assertions and first visible mobile case position. The queue and case captures come from fully interactive components after a filter or tab change. The English and translated mobile customer screenshots show the resolved case before the rating and follow-up. The signature and satisfaction screenshots show the saved results. No public receipt URL is recorded in these artifacts.

## Build provenance

The run used the working Support sources, Shared contracts and culture settings over a repository baseline for unrelated modules under concurrent development. The browser host used the `SupportUatRelease` Web build. The API used the staged production assemblies and the existing Support test factory. The generated design reference is `docs/design/references/support-sme-workspace.png`.
