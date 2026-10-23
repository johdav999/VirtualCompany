param([string]$CheckpointPath)
$ErrorActionPreference = 'Stop'
$workspace = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$repo = if ($CheckpointPath) { (Resolve-Path -LiteralPath $CheckpointPath).Path } else { $workspace }
$logs = if ($env:TESTCOMPANY_UAT_EVIDENCE) { [IO.Path]::GetFullPath($env:TESTCOMPANY_UAT_EVIDENCE) } else { Join-Path $workspace 'docs/verification/testcompany-r2/evidence/p09' }
New-Item -ItemType Directory -Force -Path $logs | Out-Null
if (Get-NetTCPConnection -State Listen -LocalPort 5259,5260 -ErrorAction SilentlyContinue) { throw 'P09 UAT ports are occupied.' }
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:TESTCOMPANY_UAT = '1'
$apiDll = Join-Path $repo 'tests/VirtualCompany.Workspace.Uat/bin/Debug/net9.0/VirtualCompany.Workspace.Uat.dll'
$api = Start-Process dotnet -ArgumentList @(('"' + $apiDll + '"'), '--urls', 'http://localhost:5260') -WorkingDirectory $repo -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $logs 'api.stdout.log') -RedirectStandardError (Join-Path $logs 'api.stderr.log')
@{ api = $api.Id } | ConvertTo-Json | Set-Content (Join-Path $logs 'host-pids.json')
$webDll = Join-Path $repo 'src/VirtualCompany.Web/bin/Debug/net9.0/VirtualCompany.Web.dll'
$web = Start-Process dotnet -ArgumentList @(('"' + $webDll + '"'), '--urls', 'http://localhost:5259', '--ApiBaseUrl', 'http://localhost:5260', '--DevelopmentAuth:Subject', 'p04-owner', '--DevelopmentAuth:Email', 'p04-owner@example.invalid', '--DevelopmentAuth:DisplayName', 'TestOwner') -WorkingDirectory (Join-Path $repo 'src/VirtualCompany.Web') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $logs 'web.stdout.log') -RedirectStandardError (Join-Path $logs 'web.stderr.log')
@{ api = $api.Id; web = $web.Id } | ConvertTo-Json | Set-Content (Join-Path $logs 'host-pids.json')
Write-Output "Owned P09 UAT API PID $($api.Id), Web PID $($web.Id)"
