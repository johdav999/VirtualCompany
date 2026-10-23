# Marketing blocker recheck — 2026-10-18

Both blockers from the preceding P09 verification are cleared in the current shared checkout.

The publication contract already contained `IMarketingVideoPublicationService.ResumeAsync` when this follow-up began, matching its controller and implementation. The API build now succeeds with zero warnings and zero errors; no additional production change was needed in this pass.

`FeatureWorkspaceComponentTests.Content_deep_link_keeps_company_and_return_context_and_reviews_the_selected_record` rendered a populated content workspace without registering the API client required by its new video child. Its fixture now registers the real `MarketingApiClient` with fixed company-scoped video responses. It verifies the panel's company, selected brief and version, and both read requests. Because the panel adds another primary button, the test explicitly selects the brief's Approve action and retains the original review and return-route assertions.

| Check | Result | Evidence |
|---|---|---|
| API build | Passed, 0 warnings/errors | `marketing-blockers-api-build.log` |
| Focused feature workspace/video Web checks | 49 passed | `marketing-web-focused.trx` |
| Complete Web suite | 1,229 passed, 0 failed/skipped | `marketing-web-full.trx` |
| Marketing video production/publication/recovery and Facebook publisher API checks | 50 passed, 0 failed/skipped | `marketing-api-focused.trx` |
| Previously blocked P09 controls wire integration | 1 passed | `p09-wire-recheck.trx` |

The focused Web checks are a subset of the complete suite. Existing unrelated test compiler/analyzer warnings remain in the test build logs. The shared checkout contains additional concurrent tests, accounting for the full Web total increasing from the preceding packet's 1,225 to 1,229.

Commands ran from the repository root with `DOTNET_PROCESSOR_COUNT=2`, `--no-restore -m:1 -p:NuGetAudit=false`; compiling commands also used `-p:UseSharedCompilation=false`:

```powershell
dotnet build src/VirtualCompany.Api/VirtualCompany.Api.csproj
dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --filter 'FullyQualifiedName~FeatureWorkspaceComponentTests|FullyQualifiedName~MarketingVideo'
dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --no-build
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --filter 'FullyQualifiedName~MarketingVideoProductionTests|FullyQualifiedName~MarketingFacebookVideoPublisherTests'
dotnet test tests/VirtualCompany.Web.Contract.Tests/VirtualCompany.Web.Contract.Tests.csproj --filter 'FullyQualifiedName~TestCompanyControlsWireContractTests'
```

`source-hashes.json` identifies the fixture and the verified publication contract/controller/implementation. `test-results.json` summarizes the retained TRX counters. Only the owning Web fixture and verification documentation were edited in this follow-up. No runtime host or live provider was required. The wire check now verifies current Web/API composition for that test; this does not replace the preceding browser packet's explicitly recorded API checkpoint or establish a full contract-suite, SQL Server, live-provider or P12 acceptance result.
