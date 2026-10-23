# P04 local verification

Verified 2026-10-14 in explicit `simulated` mode. See [the handoff](../../p04-simulated-bank.md) for results, superseded failures, source boundaries and integration contracts. No real bank credentials or external sends are required.

The retained ignored source checkpoint is `artifacts/r2-p04-checkpoint`, relative to the repository root. Run these PowerShell commands from the repository root. They reproduce the selected scopes; existing reports also retain narrower successful reruns after the changes described in the handoff. Do not run SQL tests against a production instance. The SQL test creates and deletes only its uniquely named `virtualcompany_r2_bank_<GUID>` database; it needs local database-creation permission and Windows authentication.

```powershell
$checkpoint = 'artifacts/r2-p04-checkpoint'
$results = 'docs/verification/testcompany-r2/evidence/p04'
dotnet test "$checkpoint/tests/VirtualCompany.Api.Tests" -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~TestCompanySimulatedBankTests' --logger 'trx;LogFileName=reproduce-p04-api.trx' --results-directory $results
dotnet test "$checkpoint/tests/VirtualCompany.Finance.Tests" -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~PaymentBatchServiceTests|FullyQualifiedName~PaymentExecutionDomainTests|FullyQualifiedName~BankFeedSynchronizationTests|FullyQualifiedName~EnableBankingProviderContractTests' --logger 'trx;LogFileName=reproduce-p04-finance.trx' --results-directory $results
dotnet test "$checkpoint/tests/VirtualCompany.Api.Tests" --no-build --no-restore --filter 'FullyQualifiedName~TestCompanyPolicyTests|FullyQualifiedName~TestCompanyExecutionGenerationTests|FullyQualifiedName~PaymentBatchAuthorizationTests|FullyQualifiedName~PaymentExecutionAuthorizationTests' --logger 'trx;LogFileName=reproduce-p04-regression.trx' --results-directory $results
dotnet test "$checkpoint/tests/VirtualCompany.Web.Contract.Tests" -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~TestCompanyControlsWireContractTests' --logger 'trx;LogFileName=reproduce-p04-wire.trx' --results-directory $results
$env:VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION = 'Server=.\SQLEXPRESS;Database=master;Integrated Security=True;TrustServerCertificate=True;Encrypt=False;MultipleActiveResultSets=False'
dotnet test "$checkpoint/tests/VirtualCompany.Api.Tests" --no-build --no-restore --filter 'FullyQualifiedName~TestCompanySimulatedBankSqlServerTests' --logger 'trx;LogFileName=reproduce-p04-sql.trx' --results-directory $results
dotnet ef migrations has-pending-model-changes --project "$checkpoint/src/VirtualCompany.Persistence.Migrations" --startup-project "$checkpoint/src/VirtualCompany.Api" --no-build
```

`build-wire.log` contains both successful API/Web builds and the wire result. `provider-final.log`, `policy-final.log`, `sql.log`, `api-final.log` and `model.log` retain final diagnostic output, including existing warnings and the sandbox-only SSPI failure superseded by `sql.log`. Exact assertion outcomes are in the TRX files. Source and binary manifests identify what was verified; concurrent work after their capture must be evaluated separately.
