# P08 verification commands and diagnostics

Run from the repository root, with owning test projects and disposable fixture state. No production/shared company is reset.

```powershell
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-restore --filter "FullyQualifiedName~TestCompanyResetTests|FullyQualifiedName~TestCompanyExecutionGenerationTests|FullyQualifiedName~TestCompanyPopulationTests|FullyQualifiedName~TestCompanyTemplateTests|FullyQualifiedName~TestCompanyScheduleTests|FullyQualifiedName~TestCompanySimulatedBankTests|FullyQualifiedName~DependencyInjectionArchitectureTests|FullyQualifiedName~WireContractAuthorityTests" --logger "trx;LogFileName=p08-regression.trx" --results-directory docs/verification/testcompany-r2/evidence/p08
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-restore --filter "FullyQualifiedName~Owner_discovers_and_recovers_interrupted_reset|FullyQualifiedName~Foreign_member_and_ordinary_company_cannot_preview" --logger "trx;LogFileName=p08-discovery.trx" --results-directory docs/verification/testcompany-r2/evidence/p08
dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --no-restore --filter FullyQualifiedName~TestCompanyControlsTests --logger "trx;LogFileName=p08-web-history.trx" --results-directory docs/verification/testcompany-r2/evidence/p08
dotnet test tests/VirtualCompany.Web.Contract.Tests/VirtualCompany.Web.Contract.Tests.csproj --no-restore --filter FullyQualifiedName~TestCompanyControlsWireContractTests --logger "trx;LogFileName=p08-web-wire.trx" --results-directory docs/verification/testcompany-r2/evidence/p08
$env:VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION = 'Server=.\SQLEXPRESS;Database=master;Integrated Security=True;TrustServerCertificate=True;Encrypt=False;MultipleActiveResultSets=False'
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --no-build --no-restore --filter FullyQualifiedName~TestCompanyResetSqlServerTests --logger "trx;LogFileName=p08-sql.trx" --results-directory docs/verification/testcompany-r2/evidence/p08
$env:DataProtection__KeyRingPath = Join-Path (Get-Location) 'artifacts/r2-p08-keys'
dotnet ef migrations has-pending-model-changes --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api --no-build
```

The normal sandbox SQL attempt failed with `Failed to generate SSPI context`. Host-identity execution was required for Windows-authenticated local SQL. Every SQL test database has a random P08 name and is removed by its fixture; only the test adds/removes a controlled unmapped table to validate inspection. Production inspection uses read-only SQL metadata and parameterized tenant predicates.

The first SQL run discovered that legacy `FinanceSimulationStepLog` is in the EF model/snapshot but its convention-named table was never created by migrations. Reset inspection now consults actual table metadata, explicitly describes absent legacy dependency tables, and checks unmodeled company-owned tables for real rows. It does not create missing tables or pretend that managed participant tables are optional. Final SQL upgrade/model/concurrency/restart checks pass against the actual combined history.

Preliminary focused runs found a case mismatch in catalogue hashes and a settings-preservation error from ordinary fixture metadata updates. Case-insensitive hex comparison and restoring the confirmed settings snapshot fixed them. All six checkpoint-interruption cases recover the same operation and baseline. A mailbox alias fixture initially violated the external-account uniqueness constraint; the final test reuses its actual OAuth account instead and checks preserved UID/cursor state.

The initial broader regression had seven payment fixture failures after the bank cutoff. Requests for today's date correctly failed ordinary policy. The fixture now obtains the policy's recommended date, and the payment/feed test advances a controlled clock to that date before asserting ingestion. This preserves ordinary approval, provider outcome, feed and settlement checks. `p08-regression-initial.trx` retains the initial failures; final regression/bank results supersede them. Preliminary TRX files are diagnostic history and must not be counted as additional passing tests.

Migration generation used the mandated migrations project and API startup project, with a repository-local Data Protection directory. The generated P08 migration/designer/snapshot were inspected; only the P08 column/tables/indexes were added. Standalone API build and owning API/Web test-project builds passed; existing repository warnings were not suppressed. The final EF model check reports no changes.
