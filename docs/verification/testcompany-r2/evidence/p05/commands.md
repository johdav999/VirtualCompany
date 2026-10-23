# P05 verification commands

Run from the repository root in PowerShell. The captured results use isolated artifacts because other R2 lanes share this checkout. Build dependencies before using `BuildProjectReferences=false`; that switch only avoids rebuilding already-built shared dependencies during focused verification.

```powershell
dotnet build src/VirtualCompany.Api --no-restore --artifacts-path artifacts/testcompany-r2-p05/build -m:1 -p:UseSharedCompilation=false
dotnet build tests/VirtualCompany.Finance.Tests --no-restore --artifacts-path artifacts/testcompany-r2-p05/build -m:1 -p:UseSharedCompilation=false
dotnet test tests/VirtualCompany.Finance.Tests --no-restore --artifacts-path artifacts/testcompany-r2-p05/build -m:1 -p:BuildProjectReferences=false -p:UseSharedCompilation=false --filter '(FullyQualifiedName~TestCompanyAccountingTests|FullyQualifiedName~AccountingAuthorityPolicyTests)&Category!=SqlServer' --logger 'trx;LogFileName=r2-p05-finance-final.trx'
dotnet test tests/VirtualCompany.Api.Tests --no-restore --artifacts-path artifacts/testcompany-r2-p05/build -m:1 -p:BuildProjectReferences=false -p:UseSharedCompilation=false --filter 'FullyQualifiedName~TestCompanyAccountingApiTests|FullyQualifiedName~FortnoxApiClientTests|FullyQualifiedName~DependencyInjectionArchitectureTests' --logger 'trx;LogFileName=r2-p05-api.trx'
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --artifacts-path artifacts/testcompany-r2-p05/build --filter '(FullyQualifiedName~TestCompanyPolicyTests|FullyQualifiedName~TestCompanyExecutionGenerationTests|FullyQualifiedName~WireContractAuthorityTests)&Category!=SqlServer' --logger 'trx;LogFileName=r2-p05-regression.trx'
dotnet build src/VirtualCompany.Web --no-restore --artifacts-path artifacts/testcompany-r2-p05/build -m:1 -p:UseSharedCompilation=false
```

On a fresh artifacts directory, restore first rather than specifying `--no-restore`. Captured final outputs are linked from the owning handoff. Existing compiler/model warnings and unavailable NuGet vulnerability metadata do not constitute a completed dependency audit.

## SQL Server upgrade and concurrency

```powershell
$env:VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION='Server=.\SQLEXPRESS;Database=master;Integrated Security=True;TrustServerCertificate=True;Encrypt=False;MultipleActiveResultSets=False'
dotnet test tests/VirtualCompany.Finance.Tests --no-build --no-restore --artifacts-path artifacts/testcompany-r2-p05/build --filter FullyQualifiedName~TestCompanyAccountingSqlServerTests --logger 'trx;LogFileName=r2-p05-sql.trx'
```

The first sandbox run failed at Windows integrated authentication (SSPI). The same test passed with approved execution outside that sandbox boundary. It uses a unique disposable database and cleans it up. It migrates from P02 through the combined P06/P04/P05 history, retains a company and financial balance, verifies restart persistence and rejects stale binding revisions. No live provider credentials are involved.

## EF model and migration

```powershell
$env:UseArtifactsOutput='true'
$env:ArtifactsPath=Join-Path (Get-Location) 'artifacts/testcompany-r2-p05/build'
$env:DataProtection__KeyRingPath=Join-Path (Get-Location) 'artifacts/testcompany-r2-p05/keys'
dotnet ef migrations has-pending-model-changes --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api --no-build
```

This EF installation initially generated its `*.csproj.EntityFrameworkCore.targets` under each project's default `obj` directory. The targets were copied to the matching isolated `artifacts/testcompany-r2-p05/build/obj/<project>/` directory for the API and Migrations projects so `GetEFProjectMetadata` could resolve. This is a build-output accommodation, not a production project change.

The new migration was generated using `dotnet ef migrations add AddTestCompanyAccountingR2P05` with the same project/startup/output configuration. P04's migration arrived concurrently. Thirteen banking statements generated into the new P05 migration were compared with P04's corresponding statements and verified identical after whitespace normalization, then removed from P05. The final P05 migration contains only the two accounting tables and their indexes. No earlier migration was edited; the combined snapshot includes all models. The final model check and actual SQL upgrade passed after reconciliation.

## Evidence scope

`finance.trx`, `api.trx`, `regression.trx` and `sql.trx` contain 38, 24, 20 and 1 passing tests respectively (83 total). `checkpoint.json` records the tested assemblies and base commit; `source-manifest.txt` identifies the P05-owned source at verification. Shared integration files are listed in the handoff. All HTTP provider responses are controlled fixtures; live Fortnox acceptance requires separately authorised credentials and an independently verified test organisation.
