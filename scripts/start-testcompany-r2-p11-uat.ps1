param([switch]$WebOnly,[switch]$ApproverOnly)
$ErrorActionPreference='Stop'
$taskRepo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$taskLogs=if($env:TESTCOMPANY_UAT_EVIDENCE){[IO.Path]::GetFullPath($env:TESTCOMPANY_UAT_EVIDENCE)}else{Join-Path $taskRepo 'docs/verification/testcompany-r2/evidence/p11'}
New-Item -ItemType Directory -Force -Path $taskLogs | Out-Null
$env:ASPNETCORE_ENVIRONMENT='Development'
$env:DOTNET_PROCESSOR_COUNT='2'
$env:TESTCOMPANY_UAT='1'
$env:TESTCOMPANY_ACTIVITY_UAT='1'
$env:FinanceDocumentOcr__Enabled='false'
if($WebOnly -or $ApproverOnly){
    $taskPort=if($ApproverOnly){5264}else{5262}
    $taskSubject=if($ApproverOnly){'p04-member'}else{'p04-owner'}
    $taskLogPrefix=if($ApproverOnly){'approver'}else{'web'}
    if(Get-NetTCPConnection -State Listen -LocalPort $taskPort -ErrorAction SilentlyContinue){throw 'P11 Web port is occupied'}
    $taskHosts=Get-Content (Join-Path $taskLogs 'host-pids.json') | ConvertFrom-Json
    $taskDll=Join-Path $taskRepo 'src/VirtualCompany.Web/bin/Debug/net9.0/VirtualCompany.Web.dll'
    $taskWeb=Start-Process dotnet -ArgumentList @(('"'+$taskDll+'"'),'--urls',("http://localhost:"+$taskPort),'--environment','Development','--ApiBaseUrl','http://localhost:5263','--DevelopmentAuth:Subject',$taskSubject,'--DevelopmentAuth:Email',($taskSubject+'@example.invalid'),'--DevelopmentAuth:DisplayName','TestOwner') -WorkingDirectory (Join-Path $taskRepo 'src/VirtualCompany.Web') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $taskLogs ($taskLogPrefix+'.stdout.log')) -RedirectStandardError (Join-Path $taskLogs ($taskLogPrefix+'.stderr.log'))
    $taskProperty=if($ApproverOnly){'approver'}else{'web'}
    $taskHosts | Add-Member -NotePropertyName $taskProperty -NotePropertyValue $taskWeb.Id -Force
    $taskHosts | ConvertTo-Json | Set-Content (Join-Path $taskLogs 'host-pids.json')
    Write-Output "Owned P11 Web PID $($taskWeb.Id)"
}else{
    if(Get-NetTCPConnection -State Listen -LocalPort 5262,5263 -ErrorAction SilentlyContinue){throw 'P11 UAT ports are occupied'}
    $taskDll=Join-Path $taskRepo 'tests/VirtualCompany.Workspace.Uat/bin/Debug/net9.0/VirtualCompany.Workspace.Uat.dll'
    $taskApi=Start-Process dotnet -ArgumentList @(('"'+$taskDll+'"'),'--urls','http://localhost:5263') -WorkingDirectory $taskRepo -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $taskLogs 'api.stdout.log') -RedirectStandardError (Join-Path $taskLogs 'api.stderr.log')
    @{api=$taskApi.Id} | ConvertTo-Json | Set-Content (Join-Path $taskLogs 'host-pids.json')
    Write-Output "Owned P11 API PID $($taskApi.Id); launch Web separately with -WebOnly"
}

