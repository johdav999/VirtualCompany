# P01 local verification commands

Run from the repository root. SQL tests create and delete unique disposable databases on the specified SQL Server. No live mailbox, payment or accounting provider was used.

```powershell
dotnet build tests/VirtualCompany.Api.Tests --no-restore -t:Rebuild -m:1 -p:UseSharedCompilation=false -v quiet
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --filter 'FullyQualifiedName~TestCompany&Category!=SqlServer' --logger 'trx;LogFileName=r2-p01-r1-final.trx'
$env:VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION = 'Server=.\SQLEXPRESS;Database=master;Integrated Security=True;TrustServerCertificate=True;Encrypt=False;MultipleActiveResultSets=False'
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --filter 'FullyQualifiedName~TestCompany&Category=SqlServer' --logger 'console;verbosity=normal' --logger 'trx;LogFileName=r2-p01-sql-final.trx'
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --filter '(FullyQualifiedName~DemoScenario|FullyQualifiedName~CompanyOnboarding|FullyQualifiedName~CompanySelection|FullyQualifiedName~DependencyInjectionArchitecture|FullyQualifiedName~WireContractAuthority|FullyQualifiedName~GmailMailboxProviderClientTests|FullyQualifiedName~StandardMailboxInfrastructureTests|FullyQualifiedName~MailboxConnectionFlowTests)&Category!=SqlServer' --logger 'trx;LogFileName=r2-p01-regression.trx'
dotnet test tests/VirtualCompany.Api.Tests --no-build --no-restore --filter '(FullyQualifiedName~GmailMailboxProviderClientTests|FullyQualifiedName~StandardMailboxInfrastructureTests)&Category!=SqlServer' --logger 'trx;LogFileName=r2-p01-provider-final.trx'
dotnet test tests/VirtualCompany.Finance.Tests --no-build --no-restore --filter '(FullyQualifiedName~CustomerInvoice|FullyQualifiedName~StatutoryDocument|FullyQualifiedName~AccountingPosting)&Category!=SqlServer' --logger 'trx;LogFileName=r2-p01-finance.trx'
dotnet test tests/VirtualCompany.Infrastructure.Mailbox.Tests --no-build --no-restore --logger 'trx;LogFileName=r2-p01-mailbox.trx'
dotnet test tests/VirtualCompany.Web.Contract.Tests --no-build --no-restore --filter 'FullyQualifiedName~TestCompanyControlsWireContractTests' --logger 'trx;LogFileName=r2-p01-wire.trx'
dotnet build src/VirtualCompany.Web --no-restore -m:1 -p:UseSharedCompilation=false
$env:DataProtection__KeyRingPath = Join-Path (Get-Location) 'artifacts/testcompany-r2-p01/keys'
dotnet ef migrations has-pending-model-changes --project src/VirtualCompany.Persistence.Migrations --startup-project src/VirtualCompany.Api --no-build
git diff --check
```

The first SQL pass found an old-schema seed fixture inserting policy before its profile. The fixture now saves the old profile first. An interrupted build also left invalid intermediate assemblies; a clean serial rebuild repaired those outputs. Final TRX files are the acceptance evidence, not these earlier failed attempts.
