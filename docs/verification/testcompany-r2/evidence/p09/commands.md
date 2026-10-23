# P09 verification commands and environment notes

From repository root, normal workspace sandbox first:

```powershell
dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --no-restore --logger 'trx;LogFileName=p09-web-full.trx' --results-directory docs/verification/testcompany-r2/evidence/p09
dotnet test tests/VirtualCompany.Web.Contract.Tests/VirtualCompany.Web.Contract.Tests.csproj --no-restore --filter 'FullyQualifiedName~TestCompanyControlsWireContractTests|FullyQualifiedName~WireContractAuthorityTests' --logger 'trx;LogFileName=p09-wire.trx' --results-directory docs/verification/testcompany-r2/evidence/p09
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-restore --filter 'FullyQualifiedName~TestCompanyTemplateTests|FullyQualifiedName~TestCompanySupplierScenarioTests|FullyQualifiedName~TestCompanyFreshTests|FullyQualifiedName~TestCompanyResetTests|FullyQualifiedName~TestCompanyExecutionGenerationTests' --logger 'trx;LogFileName=p09-backend-regression.trx' --results-directory docs/verification/testcompany-r2/evidence/p09
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-restore --filter 'FullyQualifiedName~Mailbox_cutoff_survives_reconnect_aliases_and_blocks_old_scan' --logger 'trx;LogFileName=p09-reset-fixture-recheck.trx' --results-directory docs/verification/testcompany-r2/evidence/p09
dotnet build tests/VirtualCompany.Workspace.Uat/VirtualCompany.Workspace.Uat.csproj --no-restore
```

Web and API built through their respective test projects; UAT host build also passed. Existing compiler/analyser warnings remain. Focused Web tests preceded the full pass; their earlier 29 cases are a subset of the final suite, which adds the actor-change regression.

Browser replay, from a normal Windows user session (DPAPI access), after builds and before starting other builds:

```powershell
$env:TESTCOMPANY_UAT_EVIDENCE = 'artifacts/p09-new-session'
./scripts/start-testcompany-r2-p09-uat.ps1
node scripts/testcompany-r2-p09-uat.cjs
```

Use a new evidence directory for a new disposable API host: its company IDs are not persistent across host shutdown. The runner stores operation IDs to resume the same session. The launcher refuses occupied ports and records its process IDs. Stop only those recorded processes when finished. The acceptance session used the default lane evidence directory.

The initial sandbox Web host encountered concrete Windows DPAPI decryption and Event Log access failures. It was replaced with a tracked foreground Web host outside the sandbox. The first foreground host used Production environment and returned scoped CSS 404; the corrected command included `--environment Development` and served `VirtualCompany.Web.styles.css` successfully. The API remained disposable and controlled throughout. Incoming dev-auth headers must not be added to the owner browser context when the Development Web host already supplies that identity; direct API requests use the seeded identity headers.

One Web rebuild initially hit a locked Shared DLL in the running Web host. The recorded host was stopped, then the build and tests passed. `build-lock-attempt.log` retains this preliminary failure. Only one writer built shared dependency outputs at a time; the complete Web test run with `--no-build` could run independently from the wire build.

The first broader backend run had 48 passes and one P08 fixture failure: an attempt to create a second external account with the same company/provider/address. The current shared test had already been corrected to reuse the retained external binding for its alias; the isolated recheck passed. P09 did not change that fixture or claim full P08 acceptance.

Browser-runner corrections concerned hidden `<option>` visibility, waiting for interactive snapshot restoration rather than prerendered disabled fields, exact existing button labels, and selecting the intended result among multiple fresh operations. Swedish uses the actual saved profile preference because navigation synchronizes it to the culture cookie. These were harness corrections, separate from the product ledger.

PDF text was extracted with bundled `pypdf`; Poppler rendered representative pages for inspection. Seven retained files include the duplicate copy. Duplicate invoice number/net/total match the original, its explicit copy label is present, and credit net/VAT/total are negative with the original reference. Poppler reported missing optional Symbol/ArialUnicode display fonts; the inspected Latin text/layout rendered legibly.

The reference was generated once with built-in ImageGen from the saved prompt, then copied into `docs/design/references/`. No reference raster is embedded as application UI.
