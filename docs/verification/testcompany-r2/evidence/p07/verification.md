# P07 reproduction and evidence

Verified 2026-10-14. All payments are explicitly simulated. Source checkpoint: `artifacts/r2-p07-checkpoint`. Run commands from the repository root. These tests use controlled local transports; they do not establish live-provider acceptance.

```powershell
$env:DOTNET_PROCESSOR_COUNT = '2'
$p07Checkpoint = 'artifacts/r2-p07-checkpoint'
$p07Results = 'docs/verification/testcompany-r2/evidence/p07'
dotnet test "$p07Checkpoint/tests/VirtualCompany.Api.Tests" -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~TestCompanyCustomerScenarioTests|FullyQualifiedName~TestCompanySimulatedBankTests' --logger 'trx;LogFileName=reproduce-p07-api.trx' --results-directory $p07Results
dotnet test "$p07Checkpoint/tests/VirtualCompany.Api.Tests" --no-build --no-restore --filter 'FullyQualifiedName~TestCompanyCustomerInvoiceTests|FullyQualifiedName~TestCompanyExecutionGenerationTests|FullyQualifiedName~TestCompanyScheduleTests|FullyQualifiedName~TestCompanyResetTests|FullyQualifiedName~DependencyInjectionArchitectureTests' --logger 'trx;LogFileName=reproduce-p07-regression.trx' --results-directory $p07Results
dotnet test "$p07Checkpoint/tests/VirtualCompany.Finance.Tests" -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~CustomerCollectionsTests|FullyQualifiedName~BankFeedSynchronizationTests|FullyQualifiedName~ForeignCurrencySettlementPolicyTests' --logger 'trx;LogFileName=reproduce-p07-finance.trx' --results-directory $p07Results
$env:VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION = 'Server=.\SQLEXPRESS;Database=master;Integrated Security=True;TrustServerCertificate=True;Encrypt=False;MultipleActiveResultSets=False'
dotnet test "$p07Checkpoint/tests/VirtualCompany.Api.Tests" --no-build --no-restore --filter FullyQualifiedName~TestCompanyCustomerScenarioSqlServerTests --logger 'trx;LogFileName=reproduce-p07-sql.trx' --results-directory $p07Results
dotnet build "$p07Checkpoint/src/VirtualCompany.Web" -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false
$env:DataProtection__KeyRingPath = Join-Path (Get-Location) 'artifacts/r2-p07-ef-keys'
New-Item -ItemType Directory -Force -Path $env:DataProtection__KeyRingPath | Out-Null
dotnet ef migrations has-pending-model-changes --project "$p07Checkpoint/src/VirtualCompany.Persistence.Migrations" --startup-project "$p07Checkpoint/src/VirtualCompany.Api" --no-build
```

The SQL test requires database-creation permission and Windows authentication. It creates and deletes only `virtualcompany_r2_customer_<GUID>`, never the normal application database. Sandbox Windows authentication failed with SSPI; the final SQL run succeeded outside that boundary. Production SQL retry behavior remained enabled in the test.

Report precedence:

- `p07-final-api.trx`: final 19 passing P07/P04 cases, including the previously failing outbox recovery case.
- `p07-api-regression.trx`: 66 passing cases and one superseded outbox test failure. Together with the final API report, this establishes 67 distinct passing API cases.
- `p07-finance-final.trx`: final 20 passing Finance cases after the native feed repair.
- `p07-sql-final.trx`: final SQL scenario, with post-commit claim/page timeout injection, atomic receipt rollback, concurrent claims and restarted worker.
- `r2-p07-sql-build.log`, `r2-p07-web-build.log`, `r2-p07-model-final.log`: successful API/Web builds and clean EF model check.

Earlier TRX/logs are retained and superseded by these results. The source manifest identifies equal working-tree/checkpoint files, and the binary manifest identifies assemblies. The P07 implementation uses existing schema; neighboring lane migrations and the history-project packaging are dependencies, not P07 changes. Current warnings from existing code/model validation remain.
