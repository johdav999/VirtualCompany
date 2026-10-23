# P08 current verification

Verified 2026-10-14 against the P07-integrated workspace. Source/build checkpoint: `artifacts/r2-p08-refresh-checkpoint`. No shared company or production database was reset. Tests use disposable controlled state; Web component checks do not establish P11 browser reset acceptance.

97 distinct final checks passed: 88 API, one SQL Server, seven Web history, one Web/API wire composition. `p08-current-focused.trx` retains an earlier 23 passing cases; they overlap the final regression and are not additional checks. API/Web builds succeeded through their owning test projects, and `r2-p08-current-model.log` reports no pending model changes.

```powershell
$env:DOTNET_PROCESSOR_COUNT = '2'
$p08Checkpoint = 'artifacts/r2-p08-refresh-checkpoint'
$p08Results = 'docs/verification/testcompany-r2/evidence/p08-current'
dotnet test "$p08Checkpoint/tests/VirtualCompany.Api.Tests" -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~TestCompanyResetTests|FullyQualifiedName~TestCompanyResetMailboxIdentityTests|FullyQualifiedName~TestCompanyExecutionGenerationTests|FullyQualifiedName~TestCompanyPopulationTests|FullyQualifiedName~TestCompanyTemplateTests|FullyQualifiedName~TestCompanyScheduleTests|FullyQualifiedName~TestCompanySimulatedBankTests|FullyQualifiedName~TestCompanyCustomerScenarioTests|FullyQualifiedName~DependencyInjectionArchitectureTests|FullyQualifiedName~WireContractAuthorityTests' --logger 'trx;LogFileName=reproduce-p08-current-api.trx' --results-directory $p08Results
$env:VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION = 'Server=.\SQLEXPRESS;Database=master;Integrated Security=True;TrustServerCertificate=True;Encrypt=False;MultipleActiveResultSets=False'
dotnet test "$p08Checkpoint/tests/VirtualCompany.Api.Tests" --no-build --no-restore --filter FullyQualifiedName~TestCompanyResetSqlServerTests --logger 'trx;LogFileName=reproduce-p08-current-sql.trx' --results-directory $p08Results
dotnet test "$p08Checkpoint/tests/VirtualCompany.Web.Tests" -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter FullyQualifiedName~TestCompanyControlsTests --logger 'trx;LogFileName=reproduce-p08-current-web.trx' --results-directory $p08Results
dotnet test "$p08Checkpoint/tests/VirtualCompany.Web.Contract.Tests" -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter FullyQualifiedName~TestCompanyControlsWireContractTests --logger 'trx;LogFileName=reproduce-p08-current-wire.trx' --results-directory $p08Results
$env:DataProtection__KeyRingPath = Join-Path (Get-Location) 'artifacts/r2-p08-current-ef-keys'
New-Item -ItemType Directory -Force -Path $env:DataProtection__KeyRingPath | Out-Null
dotnet ef migrations has-pending-model-changes --project "$p08Checkpoint/src/VirtualCompany.Persistence.Migrations" --startup-project "$p08Checkpoint/src/VirtualCompany.Api" --no-build
```

SQL requires local database-creation permission and Windows authentication. The fixture upgrades from R1, seeds retained history, applies the combined migration chain, tests unsupported table inventory, concurrent confirmations and interrupted/restarted restoration, then deletes only `virtualcompany_r2p08_<GUID>`. The sandbox SSPI failure is preserved in `p08-current-sql-sandbox.trx`; `p08-current-sql.trx` supersedes it.

Web restore diagnostics are retained: the sandbox blocked NuGet sockets, and offline fallback produced incompatible cached dependency downgrades. The successful restore used the declared versions unchanged. Final Web history and wire reports supersede these setup failures. Existing compiler/model warnings remain.

The source manifest includes the six changed source/test files plus original P08 capability/registration/model dependencies. Its working-tree/checkpoint SHA-256 values all match. Binary hashes identify the resulting API, Web, Persistence, Mailbox and test assemblies. This is an uncommitted working-tree checkpoint on `main`; HEAD alone does not reproduce it. No new migration was generated, and the existing P08 migration was not rewritten.
