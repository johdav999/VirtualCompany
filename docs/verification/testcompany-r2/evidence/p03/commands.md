# P03 verification commands

The source checkpoint is `artifacts/r2-p03-checkpoint`; outputs are `artifacts/r2-p03-build`. Both directories contain task-local ignore files. Run commands from the checkpoint with the absolute output/results paths shown below. NuGet packages came from the local cache; no live provider was used.

```powershell
$build = 'C:\Users\Johan\source\repos\Virtual Company\artifacts\r2-p03-build'
$results = 'C:\Users\Johan\source\repos\Virtual Company\docs\verification\testcompany-r2\evidence\p03'
$env:VIRTUALCOMPANY_SUPPLIER_PDF_EVIDENCE = Join-Path $results 'pdfs'
dotnet test tests/VirtualCompany.Api.Tests --artifacts-path $build -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~TestCompanySupplierScenarioTests' --logger 'trx;LogFileName=r2-p03-scenarios.trx' --results-directory $results
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --artifacts-path $build --filter '(FullyQualifiedName~TestCompanySupplierBillTests|FullyQualifiedName~TestCompanyExecutionGenerationTests|FullyQualifiedName~DocumentExtractionServiceTests|FullyQualifiedName~FinanceBillInboxPromotionIntegrationTests|FullyQualifiedName~FinanceBillInboxReviewStateTests|FullyQualifiedName~StandardMailboxInfrastructureTests|FullyQualifiedName~WireContractAuthority)&Category!=SqlServer' --logger 'trx;LogFileName=r2-p03-regression.trx' --results-directory $results
dotnet test tests/VirtualCompany.Finance.Tests --artifacts-path $build -m:1 -p:BuildProjectReferences=false -p:UseSharedCompilation=false -p:NuGetAudit=false --filter '(FullyQualifiedName~SupplierCreditExtractionTests|FullyQualifiedName~SupplierBillAccountingPolicyTests|FullyQualifiedName~PaidSupplierBillExpensePostingEligibilityTests)&Category!=SqlServer' --logger 'trx;LogFileName=r2-p03-finance.trx' --results-directory $results
dotnet build src/VirtualCompany.Web --artifacts-path $build -m:1 -p:BuildProjectReferences=false -p:UseSharedCompilation=false -p:NuGetAudit=false
dotnet test tests/VirtualCompany.Web.Contract.Tests --artifacts-path $build -m:1 -p:BuildProjectReferences=false -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~TestCompanyControlsWireContractTests' --logger 'trx;LogFileName=r2-p03-wire.trx' --results-directory $results
dotnet test tests/VirtualCompany.Infrastructure.Mailbox.Tests --artifacts-path $build -m:1 -p:BuildProjectReferences=false -p:UseSharedCompilation=false -p:NuGetAudit=false --logger 'trx;LogFileName=r2-p03-mailbox.trx' --results-directory $results
$env:VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION = 'Server=.\SQLEXPRESS;Database=master;Integrated Security=True;TrustServerCertificate=True;Encrypt=False;MultipleActiveResultSets=False'
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --artifacts-path $build --filter '(FullyQualifiedName~TestCompanySupplierScenarioSqlServerTests|FullyQualifiedName~TestCompanySupplierBillSqlServerTests)&Category=SqlServer' --logger 'trx;LogFileName=r2-p03-sql.trx' --results-directory $results
```

The SQL tests use uniquely named disposable databases, with cleanup in `finally`. They were run outside the sandbox after a concrete SSPI failure. The initial result was blocked by pending model changes; the final integrated rerun passed both tests (`r2-p03-sql-accepted.trx`). No migration warning was suppressed.

The initial shared checkout's `dotnet ef migrations has-pending-model-changes --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api --no-build` also reported pending changes. This is a separate current-checkout diagnostic, not proof that the private checkpoint is schema-consistent.

Each captured PDF was rendered with `pdftoppm -scale-to 1000 -png -singlefile`. All six PNGs were inspected. Poppler emitted missing Symbol/ArialUnicode fallback-font warnings; the ASCII invoice content rendered legibly without clipping.


After the owning lanes integrated their schema, the unchanged P03 supplier/generation subset was rebuilt and rerun: 28 passed (`r2-p03-integrated-regression.trx`). The corrected P05 migration was then rebuilt with `-t:Rebuild -p:BuildProjectReferences=false` and its assembly copied to the existing API/test runtime outputs. All three copies had SHA-256 `c9158ac64d03397f7ce884bb5413098bd965f22b0f780cf8edfb3c498ab10cee`. This refresh changed only the owning lane's migration code; P03 does not alter migration history.

The final pending-model check used the private checkpoint's compiled assemblies by setting `ArtifactsPath` to the build path and `UseArtifactsOutput=true`, passing `--msbuildprojectextensionspath` for the migrations project's artifact `obj` directory. The EF-generated `VirtualCompany.Api.csproj.EntityFrameworkCore.targets` was copied into the API's corresponding artifact `obj` directory so metadata discovery resolved the actual compiled startup assembly. `model-integrated.log` confirms no pending model changes.

The SQL fixture's first host originally disposed (and deleted) its database before fresh-host recovery. It now retains both fixture lifetimes through verification, matching the existing R1 SQL fixture convention. This correction changes test cleanup timing only, not production behavior or assertions.

Final SQL command: use the same two-test filter above, with `LogFileName=r2-p03-sql-accepted.trx`. Both tests passed after the integrated migration and fixture corrections. Final selected coverage is 125 distinct passing tests; the 28-test integrated rerun repeats part of that coverage.
