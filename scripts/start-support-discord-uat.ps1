param([switch]$WebOnly, [switch]$MemberOnly)
$ErrorActionPreference='Stop'
$taskRepo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$taskEvidence=Join-Path $taskRepo 'docs/verification/support-discord/evidence'
New-Item -ItemType Directory -Force -Path $taskEvidence | Out-Null
$env:ASPNETCORE_ENVIRONMENT='Development'
$env:DOTNET_PROCESSOR_COUNT='2'
if($WebOnly -or $MemberOnly){
    $taskPort=if($MemberOnly){5344}else{5342}
    $taskSubject=if($MemberOnly){'discord-member'}else{'discord-owner'}
    $taskPrefix=if($MemberOnly){'member'}else{'web'}
    if(Get-NetTCPConnection -State Listen -LocalPort $taskPort -ErrorAction SilentlyContinue){throw 'Discord UAT Web port is occupied'}
    $taskHosts=Get-Content (Join-Path $taskEvidence 'host-pids.json') | ConvertFrom-Json
    $taskDll=Join-Path $taskRepo 'src/VirtualCompany.Web/bin/Debug/net9.0/VirtualCompany.Web.dll'
    $taskHost=Start-Process dotnet -ArgumentList @(('"'+$taskDll+'"'),'--urls',("http://localhost:"+$taskPort),'--environment','Development','--ApiBaseUrl','http://localhost:5341','--DevelopmentAuth:Subject',$taskSubject,'--DevelopmentAuth:Email',($taskSubject+'@example.com'),'--DevelopmentAuth:DisplayName','SupportUat') -WorkingDirectory (Join-Path $taskRepo 'src/VirtualCompany.Web') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $taskEvidence ($taskPrefix+'.stdout.log')) -RedirectStandardError (Join-Path $taskEvidence ($taskPrefix+'.stderr.log'))
    $taskHosts | Add-Member -NotePropertyName $taskPrefix -NotePropertyValue $taskHost.Id -Force
    $taskHosts | ConvertTo-Json | Set-Content (Join-Path $taskEvidence 'host-pids.json')
    Write-Output "Owned Discord UAT $taskPrefix PID $($taskHost.Id)"
}else{
    if(Get-NetTCPConnection -State Listen -LocalPort 5341 -ErrorAction SilentlyContinue){throw 'Discord UAT API port is occupied'}
    $env:SUPPORT_DISCORD_UAT='1'
    $taskDll=Join-Path $taskRepo 'tests/VirtualCompany.Workspace.Uat/bin/Debug/net9.0/VirtualCompany.Workspace.Uat.dll'
    $taskHost=Start-Process dotnet -ArgumentList @(('"'+$taskDll+'"'),'--urls','http://localhost:5341') -WorkingDirectory $taskRepo -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $taskEvidence 'api.stdout.log') -RedirectStandardError (Join-Path $taskEvidence 'api.stderr.log')
    $taskHosts=if(Test-Path (Join-Path $taskEvidence 'host-pids.json')){Get-Content (Join-Path $taskEvidence 'host-pids.json') | ConvertFrom-Json}else{[pscustomobject]@{}}
    $taskHosts | Add-Member -NotePropertyName api -NotePropertyValue $taskHost.Id -Force
    $taskHosts | ConvertTo-Json | Set-Content (Join-Path $taskEvidence 'host-pids.json')
    Write-Output "Owned Discord UAT API PID $($taskHost.Id)"
}
