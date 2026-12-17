#Requires -Version 5.1
<#
.SYNOPSIS
Starts the Virtual Company development API and web client.
.DESCRIPTION
Uses Docker SQL Server by default. Use -LocalSql for the existing local SQL Server setup.
Reuses an already running Virtual Company API when its database is ready.
Use -Restart to stop the tracked API and web client before starting both again.
The launchers continue in the background. Runtime copies and launcher logs use
.codex-build by default. Put a directory path in .codex-build/runtime-directory.txt
to store those files on another drive.
.EXAMPLE
.\vcstart.ps1
.EXAMPLE
.\vcstart.ps1 -LocalSql
.EXAMPLE
.\vcstart.ps1 -Restart
#>
[CmdletBinding()]
param(
    [switch]$LocalSql,
    [ValidateRange(1, 3600)]
    [int]$StartupTimeoutSeconds = 600,
    [switch]$Restart
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'local-build-common.ps1')
$apiPort = 5301
$webPort = 5062
$apiUrl = "http://localhost:$apiPort/"
$webUrl = "http://localhost:$webPort/"
$powerShell = if ($PSVersionTable.PSEdition -eq 'Core') {
    Join-Path $PSHOME 'pwsh.exe'
} else {
    Join-Path $PSHOME 'powershell.exe'
}
$serverScript = if ($LocalSql) { 'server-local-sql.ps1' } else { 'server.ps1' }
$stateDirectory = Join-Path $PSScriptRoot '.codex-build'
$runtimeStorage = Get-VcRuntimeStorageDirectory -StateDirectory $stateDirectory
$logDirectory = Join-Path $runtimeStorage ('vcstart\' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff'))
$isSwedish = [System.Globalization.CultureInfo]::CurrentUICulture.TwoLetterISOLanguageName -eq 'sv'

function Test-VcApiReady {
    Add-Type -AssemblyName System.Net.Http
    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $client = [System.Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromSeconds(5)
    try {
        $response = $client.GetAsync("http://127.0.0.1:$apiPort/health").GetAwaiter().GetResult()
        try {
            # Optional integrations can report Degraded and return 503 while the database is ready.
            if ([int]$response.StatusCode -notin 200, 503) { return $false }
            $health = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
            return ($null -ne $health.results.'finance-workers' -and
                $health.results.database.status -eq 'Healthy' -and
                $health.results.database.data.readinessCode -eq 'ready')
        } finally { $response.Dispose() }
    } catch {
        return $false
    } finally {
        $client.Dispose()
    }
}

function Start-VcLauncher {
    param([string]$ScriptName, [string]$Name)

    $scriptPath = Join-Path $PSScriptRoot $ScriptName
    $previousPortGuard = $env:VC_LOCAL_REQUIRE_FREE_PORT
    try {
        if ($Restart) { $env:VC_LOCAL_REQUIRE_FREE_PORT = '1' }
        Start-Process -FilePath $powerShell -ArgumentList @('-NoProfile', '-File', ('"{0}"' -f $scriptPath)) `
            -WorkingDirectory $PSScriptRoot -WindowStyle Hidden -PassThru `
            -RedirectStandardOutput (Join-Path $logDirectory "$Name.stdout.log") `
            -RedirectStandardError (Join-Path $logDirectory "$Name.stderr.log")
    } finally {
        $env:VC_LOCAL_REQUIRE_FREE_PORT = $previousPortGuard
    }
}

function Test-VcListener {
    param([int]$Port)

    $connection = [System.Net.Sockets.TcpClient]::new()
    try {
        return $connection.ConnectAsync([System.Net.IPAddress]::Loopback, $Port).Wait(1000) -and $connection.Connected
    } catch [System.AggregateException] {
        return $false
    } finally {
        $connection.Dispose()
    }
}

function Wait-VcListener {
    param([System.Diagnostics.Process]$Launcher, [int]$Port, [string]$Name)

    $timer = [System.Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt $StartupTimeoutSeconds) {
        $Launcher.Refresh()
        if ($Launcher.HasExited) {
            throw "$Name launcher exited with code $($Launcher.ExitCode). See $logDirectory."
        }
        if (Test-VcListener -Port $Port) {
            if (-not $Restart) { return }
            $owners = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
                Select-Object -ExpandProperty OwningProcess -Unique)
            if ($owners.Count -eq 1) {
                $listener = Get-CimInstance Win32_Process -Filter "ProcessId=$($owners[0])"
                if ($listener.ParentProcessId -eq $Launcher.Id) { return }
            }
        }
        Start-Sleep -Milliseconds 500
    }
    throw "$Name did not start listening on port $Port within $StartupTimeoutSeconds seconds. Launcher PID $($Launcher.Id) may still be starting. See $logDirectory."
}

function Get-VcRestartTarget {
    param([string]$Name, [int]$Port)

    $owners = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty OwningProcess -Unique)
    if ($owners.Count -eq 0) { return }

    $statePath = Join-Path $stateDirectory "virtualcompany-$Name.json"
    if ($owners.Count -eq 1 -and (Test-Path -LiteralPath $statePath)) {
        $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
        $process = Get-Process -Id $owners[0] -ErrorAction SilentlyContinue
        if ($null -ne $process -and $process.ProcessName -eq 'dotnet' -and
            [int]$state.ProcessId -eq $process.Id -and
            ([DateTimeOffset]$state.StartedUtc).UtcDateTime -eq $process.StartTime.ToUniversalTime()) {
            $processInfo = Get-CimInstance Win32_Process -Filter "ProcessId=$($process.Id)"
            foreach ($storage in @($runtimeStorage, $stateDirectory) | Select-Object -Unique) {
                $runsPath = Join-Path $storage "$Name-runs"
                $runtimePattern = '\s"' + [regex]::Escape($runsPath) + '\\[0-9]{17}\\VirtualCompany\.' + $Name + '\.dll"(?:\s|$)'
                if ([string]$processInfo.CommandLine -match $runtimePattern) { return $process }
            }
        }
    }

    if ($isSwedish) { throw "Port $Port används av en process som inte kunde verifieras som en Virtual Company-tjänst för det här projektet." }
    throw "Port $Port is occupied by a process that could not be verified as a Virtual Company service for this checkout."
}

if ($Restart) {
    # Verify both ports before stopping either service.
    $targets = @(
        Get-VcRestartTarget -Name 'web' -Port $webPort
        Get-VcRestartTarget -Name 'api' -Port $apiPort
    )
    foreach ($process in $targets) {
        if ($process.HasExited) { continue }
        Stop-Process -InputObject $process -ErrorAction Stop
        if (-not $process.WaitForExit(10000)) {
            if ($isSwedish) { throw "Virtual Company-processen $($process.Id) avslutades inte." }
            throw "Virtual Company process $($process.Id) did not exit."
        }
    }
    Assert-VcPortAvailable -Port $webPort
    Assert-VcPortAvailable -Port $apiPort
}

if (Test-VcListener -Port $webPort) {
    if ($isSwedish) { throw "Port $webPort används redan. Webbklientens adress är $webUrl." }
    throw "Port $webPort is already in use. The web client address is $webUrl."
}

$reuseApi = Test-VcListener -Port $apiPort
if ($reuseApi -and -not (Test-VcApiReady)) {
    if ($isSwedish) { throw "Port $apiPort används redan, men inget startklart Virtual Company-API kunde verifieras. Kontrollera $($apiUrl)health." }
    throw "Port $apiPort is in use, but a ready Virtual Company API could not be verified. Check $($apiUrl)health."
}

New-Item -ItemType Directory -Path $logDirectory -Force | Out-Null
Write-Host "Logs: $logDirectory"
if ($reuseApi) {
    if ($isSwedish) { Write-Host "Använder befintligt Virtual Company-API på $apiUrl" }
    else { Write-Host "Using the running Virtual Company API at $apiUrl" }
} else {
    Write-Host "Starting the API with $serverScript..."
    $apiLauncher = Start-VcLauncher -ScriptName $serverScript -Name 'api'
    Wait-VcListener -Launcher $apiLauncher -Port $apiPort -Name 'API'
    Write-Host "API: $apiUrl"
}

if (Test-VcListener -Port $webPort) {
    throw "Port $webPort became occupied while the API was starting. The API is running at $apiUrl."
}
Write-Host 'Starting the web client...'
$previousApiBaseUrl = $env:ApiBaseUrl
try {
    $env:ApiBaseUrl = $apiUrl
    $webLauncher = Start-VcLauncher -ScriptName 'client.ps1' -Name 'web'
} finally {
    $env:ApiBaseUrl = $previousApiBaseUrl
}
Wait-VcListener -Launcher $webLauncher -Port $webPort -Name 'Web client'
Write-Host "Web client: $webUrl"
