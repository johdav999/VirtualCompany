# P02 verification commands

Implementation is in the main checkout. Concurrent P03–P06 edits required a local source checkpoint at `artifacts/r2-p02-checkpoint`; its separate outputs are at `artifacts/testcompany-r2-p02/checkpoint-build`. This is a verification copy, not a separate delivery branch. P02 source equality is checked before acceptance. Existing warnings are not represented as resolved.

From the checkpoint directory:

```powershell
dotnet test tests/VirtualCompany.Api.Tests --artifacts-path ../testcompany-r2-p02/checkpoint-build --no-restore -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter '(FullyQualifiedName~TestCompanyTemplateTests|FullyQualifiedName~TestCompanyPopulationTests|FullyQualifiedName~TestCompanyFreshTests|FullyQualifiedName~TestCompanyExecutionGenerationTests)&Category!=SqlServer' --logger 'trx;LogFileName=p02-composed.trx' --results-directory ../../docs/verification/testcompany-r2/evidence/p02
dotnet test tests/VirtualCompany.Web.Contract.Tests --artifacts-path ../testcompany-r2-p02/checkpoint-build -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~TestCompanyControlsWireContractTests' --logger 'trx;LogFileName=p02-wire.trx' --results-directory ../../docs/verification/testcompany-r2/evidence/p02
$env:VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION = 'Server=.\SQLEXPRESS;Database=master;Integrated Security=True;TrustServerCertificate=True;Encrypt=False;MultipleActiveResultSets=False'
dotnet test tests/VirtualCompany.Api.Tests --artifacts-path ../testcompany-r2-p02/checkpoint-build --no-build --no-restore --filter 'FullyQualifiedName~TestCompanyTemplateSqlServerTests' --logger 'trx;LogFileName=p02-sql.trx' --results-directory ../../docs/verification/testcompany-r2/evidence/p02
```

The Finance invariant test was run from the main checkout with its own output path:

```powershell
dotnet test tests/VirtualCompany.Finance.Tests --artifacts-path artifacts/testcompany-r2-p02/build -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~TestCompanyTemplateInvariantTests' --logger 'trx;LogFileName=p02-finance.trx' --results-directory docs/verification/testcompany-r2/evidence/p02
```

The generated P02 migration used the mandated `VirtualCompany.Persistence.Migrations` project and `VirtualCompany.Api` startup project. Its unrelated, concurrently added model operations were excluded; P04/P05/P06 own their subsequent schema integration. Do not infer schema completeness from a snapshot alone: verify the combined migration chain on SQL Server.

SQL tests create and remove only uniquely named disposable databases. The sandboxed first attempt could not obtain an SSPI context; local Windows-authenticated SQL checks require execution with the host identity. The initial isolated snapshot correctly failed the pending-model gate while other lane migrations were absent. No warning suppression was added. An initial size-case test assertion used a LINQ expression unsupported by the SQLite provider; moving the in-memory account lookup outside the query fixed the assertion. The final composed suite passes.

No live send, payment or accounting-provider operation is part of these checks. UI acceptance belongs to P09.

## Final combined checks

The final SQL filter was `(FullyQualifiedName~TestCompanyTemplateSqlServerTests|FullyQualifiedName~TestCompanyPopulationSqlServerTests|FullyQualifiedName~TestCompanyFreshSqlServerTests|FullyQualifiedName~TestCompanyExecutionGenerationSqlServerTests)` with log name `p02-sql-final.trx`. All five tests passed. The final non-SQL filter also included `DependencyInjectionArchitectureTests` and `WireContractAuthorityTests`; `p02-final-regression.trx` contains 38 passing tests.

Custom artifact paths prevented the ordinary EF wrapper from locating `GetEFProjectMetadata`. The same installed EF tool was invoked against the already built API startup and migration assemblies, with no model/warning suppression. From the repository root:

```powershell
$p02Api = Join-Path (Get-Location) 'artifacts/testcompany-r2-p02/checkpoint-build/bin/VirtualCompany.Api/debug'
$env:DataProtection__KeyRingPath = Join-Path (Get-Location) 'artifacts/testcompany-r2-p02/keys'
dotnet exec --depsfile "$p02Api/VirtualCompany.Api.deps.json" --runtimeconfig "$p02Api/VirtualCompany.Api.runtimeconfig.json" C:/Users/Johan/.dotnet/tools/.store/dotnet-ef/9.0.14/dotnet-ef/9.0.14/tools/net8.0/any/tools/netcoreapp2.0/any/ef.dll migrations has-pending-model-changes --assembly "$p02Api/VirtualCompany.Persistence.Migrations.dll" --startup-assembly "$p02Api/VirtualCompany.Api.dll" --project-dir artifacts/r2-p02-checkpoint/src/VirtualCompany.Persistence.Migrations
```

Result: no changes since the last migration. The new SQL test also asserts `HasPendingModelChanges()` is false after upgrading retained R1 data. All final P02-owned source files match the main checkout. The final combined migration history ends at `20261014065949_AddTestCompanyAccountingR2P05`.
