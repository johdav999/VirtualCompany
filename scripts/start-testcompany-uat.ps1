$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$logs = Join-Path $repo 'artifacts/testcompany-p05'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
if (Get-NetTCPConnection -State Listen -LocalPort 5153,5154,5224 -ErrorAction SilentlyContinue) { throw 'A requested UAT port is already occupied.' }
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:DataProtection__KeyRingPath = Join-Path $logs 'keys'
$env:TESTCOMPANY_UAT = '1'
$apiDll = Join-Path $repo 'tests/VirtualCompany.Workspace.Uat/bin/Debug/net9.0/VirtualCompany.Workspace.Uat.dll'
$api = Start-Process dotnet -ArgumentList @(('"' + $apiDll + '"'), '--urls', 'http://localhost:5224') -WorkingDirectory $repo -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $logs 'api.stdout.log') -RedirectStandardError (Join-Path $logs 'api.stderr.log')
@{ api = $api.Id } | ConvertTo-Json | Set-Content (Join-Path $logs 'host-pids.json')
$webDll = Join-Path $repo 'src/VirtualCompany.Web/bin/Debug/net9.0/VirtualCompany.Web.dll'
$web = Start-Process dotnet -ArgumentList @(('"' + $webDll + '"'), '--urls', 'http://localhost:5153', '--ApiBaseUrl', 'http://localhost:5224', '--DevelopmentAuth:Subject', 'p04-owner', '--DevelopmentAuth:Email', 'p04-owner@example.invalid', '--DevelopmentAuth:DisplayName', 'TestOwner') -WorkingDirectory (Join-Path $repo 'src/VirtualCompany.Web') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $logs 'web.stdout.log') -RedirectStandardError (Join-Path $logs 'web.stderr.log')
@{ api = $api.Id; web = $web.Id } | ConvertTo-Json | Set-Content (Join-Path $logs 'host-pids.json')
Write-Output "Owned UAT API PID $($api.Id), Web PID $($web.Id)"
