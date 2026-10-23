# P06 verification commands

Run from the repository root. `R2P06`, `R2P06Domain` and `R2P06Web` isolate compiler outputs from concurrently active R2 lanes. Packages use the existing restore cache. No live email, bank, payment or accounting provider is used.

```powershell
dotnet test tests/VirtualCompany.Domain.Tests -c R2P06Domain --no-restore -m:1 -p:UseSharedCompilation=false --filter 'FullyQualifiedName~TestCompanyScheduleCadenceTests' --logger 'trx;LogFileName=p06-domain.trx' --results-directory docs/verification/testcompany-r2/evidence/p06

dotnet test tests/VirtualCompany.Api.Tests -c R2P06 --no-restore -m:1 -p:UseSharedCompilation=false --filter '(FullyQualifiedName~TestCompanyScheduleTests|FullyQualifiedName~TestCompanyCustomerInvoiceTests|FullyQualifiedName~TestCompanySupplierBillTests|FullyQualifiedName~TestCompanyPolicyTests|FullyQualifiedName~TestCompanyExecutionGenerationTests|FullyQualifiedName~CompanyContextResolutionMiddlewareTests|FullyQualifiedName~DependencyInjectionArchitectureTests)&Category!=SqlServer' --logger 'trx;LogFileName=p06-api-regression-final.trx' --results-directory docs/verification/testcompany-r2/evidence/p06

$env:VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION = 'Server=.\SQLEXPRESS;Database=master;Integrated Security=True;TrustServerCertificate=True;Encrypt=False;MultipleActiveResultSets=False'
dotnet test tests/VirtualCompany.Api.Tests -c R2P06 --no-build --no-restore --filter 'FullyQualifiedName~TestCompanyScheduleSqlServerTests' --logger 'trx;LogFileName=p06-sql.trx' --results-directory docs/verification/testcompany-r2/evidence/p06

dotnet build src/VirtualCompany.Web -c R2P06Web --no-restore -m:1 -p:UseSharedCompilation=false -v quiet

$env:DataProtection__KeyRingPath = Join-Path (Get-Location) 'artifacts/testcompany-r2-p06/keys'
dotnet ef migrations has-pending-model-changes --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api --configuration R2P06 --no-build
```

SQL tests create/drop only unique `virtualcompany_r2_schedules_<guid>` databases on local SQL Server Express. Integrated authentication failed inside the sandbox with SSPI context failure; the SQL-only retry uses the normal Windows account. Docker SQL Server uses the same migration history/test and an explicitly supplied SQL-auth test connection instead.

Generated P06 migration: `20261014064954_AddTestCompanySchedulesR2P06`, via `dotnet ef migrations add AddTestCompanySchedulesR2P06 --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api --configuration R2P06 --no-build`. The generated pending model also contained concurrent P04/P05 entities. Their five entity mappings, relationships and table/index operations were excluded from the P06 migration/designer/snapshot before any test deployment. The P06 snapshot delta was inspected: only 214 lines for the two schedule entities and relationships. P04/P05 retain their independent later migration ownership; earlier migration IDs were preserved.

Early failures are diagnostic history, not acceptance: concurrent P05 code was temporarily uncompilable, simultaneous Debug builds locked shared DLL outputs, a revoked mailbox policy initially surfaced as recovery-required instead of failed, sandbox SSPI blocked SQL login, and an intermediate combined model lacked the other lanes' pending migrations. Final SQL/model evidence includes P06 `20261014064954`, P04 `20261014065411` and P05 `20261014065949` in that order after P02. The full final API regression packet has 55 passing tests; the five Domain cases and one SQL integration test bring the distinct selected total to 61. The separate eight-case schedule packet is a subset, not eight additional tests.
