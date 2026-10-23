$ErrorActionPreference = 'Stop'
$serverPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'server.ps1'
$tokens = $null
$parseErrors = $null
$serverAst = [System.Management.Automation.Language.Parser]::ParseFile($serverPath, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count) { throw ($parseErrors | Out-String) }
$definitions = @{}
foreach ($name in @('Invoke-DockerCommand', 'Start-DockerDesktop', 'Wait-DockerReady'))
{
    $definitions[$name] = $serverAst.Find({ param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $false).Extent.Text
}

# Load only helper definitions, never the SQL/container/API startup statements.
foreach ($case in @(
    @{ Name = 'Ready engine skips Desktop startup'; ReadyOn = 1; Starts = 0 },
    @{ Name = 'Unavailable engine requests startup despite existing processes'; ReadyOn = 2; Starts = 1 },
    @{ Name = 'Initializing engine waits for an actual server response'; ReadyOn = 4; Starts = 1 },
    @{ Name = 'Unavailable engine reports progress and fails within its deadline'; ReadyOn = 0; Starts = 1 }
))
{
    & {
        param($case, $definitions)
        Invoke-Expression $definitions['Wait-DockerReady']
        $state = @{ Probes = 0; Starts = 0; ProbeTimeouts = @() }
        function Invoke-DockerCommand
        {
            param($Arguments, $Activity, $TimeoutSeconds, [switch]$Quiet)
            if ($Arguments -ne 'version --format "{{.Server.Version}}"') { throw 'Expected an engine-only probe' }
            $state.Probes++
            $state.ProbeTimeouts += $TimeoutSeconds
            if ($case.ReadyOn -eq 0 -or $state.Probes -lt $case.ReadyOn) { throw 'simulated engine unavailable' }
        }
        function Start-DockerDesktop { param($TimeoutSeconds) $state.Starts++ }
        function Get-Process { throw 'Process presence must not control engine readiness' }
        function Start-Sleep
        {
            param($Milliseconds)
            if ($case.ReadyOn -eq 0) { [Threading.Thread]::Sleep(100) }
        }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $caught = $null
        $messages = @(& { try { Wait-DockerReady -TimeoutSeconds 1 } catch { $state.Error = $_.Exception.Message } } 6>&1)
        $caught = $state.Error
        if ($state.Starts -ne $case.Starts) { throw "Wrong startup count: $($case.Name)" }
        if ($state.ProbeTimeouts | Where-Object { $_ -gt 1 -or $_ -lt 1 }) { throw 'Probe exceeded remaining deadline' }
        if ($case.ReadyOn -gt 0)
        {
            if ($caught -or $state.Probes -ne $case.ReadyOn) { throw "Readiness failed: $caught" }
        }
        else
        {
            if ($caught -notlike '*Last Docker error: simulated engine unavailable*' -or $timer.Elapsed.TotalSeconds -gt 3)
            { throw "Unbounded or uninformative timeout: $caught" }
            if (($messages -join '\n') -notlike '*Waiting for Docker engine*') { throw 'Missing visible progress' }
        }
        Write-Output "PASS: $($case.Name)"
    } $case $definitions
}

foreach ($case in @(
    @{ Name = 'Desktop CLI requests detached bounded startup'; CliWorks = $true; Installed = $true; Launches = 0; Error = $false },
    @{ Name = 'Older Desktop falls back to its installed application'; CliWorks = $false; Installed = $true; Launches = 1; Error = $false },
    @{ Name = 'Missing Desktop gives an actionable error'; CliWorks = $false; Installed = $false; Launches = 0; Error = $true }
))
{
    & {
        param($case, $definitions)
        Invoke-Expression $definitions['Start-DockerDesktop']
        $docker = 'docker'
        $state = @{ Launches = 0 }
        function Invoke-DockerCommand
        {
            param($Arguments, $Activity, $TimeoutSeconds, [switch]$Quiet)
            if ($Arguments -ne 'desktop start --detach --timeout 2' -or $TimeoutSeconds -ne 2) { throw 'Unexpected startup command' }
            if (-not $case.CliWorks) { throw 'Desktop CLI unavailable' }
        }
        function Get-Command { param($Name, $ErrorAction) $null }
        function Test-Path { param($LiteralPath, $PathType) $case.Installed }
        function Start-Process
        {
            param($FilePath, $WindowStyle, $ErrorAction)
            if ($WindowStyle -ne 'Hidden') { throw 'Unexpected window style' }
            $state.Launches++
        }
        $caught = $null
        try { Start-DockerDesktop -TimeoutSeconds 2 6>$null } catch { $caught = $_.Exception.Message }
        if ($state.Launches -ne $case.Launches -or [bool]$caught -ne $case.Error) { throw "Unexpected startup result: $caught" }
        if ($case.Error -and $caught -notlike '*could not be found*') { throw 'Missing install diagnostic' }
        Write-Output "PASS: $($case.Name)"
    } $case $definitions
}

& {
    param($definitions)
    Invoke-Expression $definitions['Invoke-DockerCommand']
    $docker = if (Test-Path (Join-Path $PSHOME 'pwsh.exe')) { Join-Path $PSHOME 'pwsh.exe' } else { Join-Path $PSHOME 'powershell.exe' }
    $caught = $null
    try { Invoke-DockerCommand -Arguments '-NoProfile -NonInteractive -Command "[Console]::Error.WriteLine(''engine probe detail''); exit 7"' -Activity 'Controlled failure' -TimeoutSeconds 5 -Quiet }
    catch { $caught = $_.Exception.Message }
    if ($caught -notlike '*exit code 7*engine probe detail*') { throw "Lost command failure detail: $caught" }
    Write-Output 'PASS: Quiet probe retains the real failure detail'

    $timer = [Diagnostics.Stopwatch]::StartNew()
    $caught = $null
    try { Invoke-DockerCommand -Arguments '-NoProfile -NonInteractive -Command "Start-Sleep -Seconds 30"' -Activity 'Controlled hang' -TimeoutSeconds 1 -Quiet }
    catch { $caught = $_.Exception.Message }
    if ($caught -notlike '*timed out after 1 seconds*' -or $timer.Elapsed.TotalSeconds -gt 7) { throw "Command timeout failed: $caught" }
    Write-Output 'PASS: A genuinely hung child process is stopped within the command timeout'
} $definitions

Write-Output 'All nine Docker startup checks passed. No Docker engine, containers or API were started or stopped by these tests.'
