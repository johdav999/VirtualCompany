$sqlPassword = if ([string]::IsNullOrWhiteSpace($env:VC_SQL_SA_PASSWORD)) { "YourStrong!Passw0rd" } else { $env:VC_SQL_SA_PASSWORD }
$env:VC_SQL_SA_PASSWORD = $sqlPassword
$composeFile = Join-Path $PSScriptRoot "docker-compose.yml"
$docker = "docker"
$dockerCommandTimeoutSeconds = 15

function Invoke-DockerCommand
{
    param(
        [Parameter(Mandatory = $true)]
        [string]$Arguments,

        [Parameter(Mandatory = $true)]
        [string]$Activity,

        [int]$TimeoutSeconds = $dockerCommandTimeoutSeconds,

        [switch]$Quiet
    )

    if (-not $Quiet) { Write-Host "$Activity..." }
    $standardOutputPath = [System.IO.Path]::GetTempFileName()
    $standardErrorPath = [System.IO.Path]::GetTempFileName()
    $process = $null

    try
    {
        $process = Start-Process `
            -FilePath $docker `
            -ArgumentList $Arguments `
            -NoNewWindow `
            -PassThru `
            -RedirectStandardOutput $standardOutputPath `
            -RedirectStandardError $standardErrorPath `
            -ErrorAction Stop

        if (-not $process.WaitForExit([Math]::Max(1, $TimeoutSeconds) * 1000))
        {
            Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
            $process.WaitForExit(5000) | Out-Null
            throw "$Activity timed out after $TimeoutSeconds seconds. Docker Desktop is not responding; restart Docker Desktop and try again."
        }

        $standardOutput = Get-Content -LiteralPath $standardOutputPath -Raw -ErrorAction SilentlyContinue
        $standardError = Get-Content -LiteralPath $standardErrorPath -Raw -ErrorAction SilentlyContinue
        if (-not $Quiet -and -not [string]::IsNullOrWhiteSpace($standardOutput))
        {
            Write-Host $standardOutput.TrimEnd()
        }

        if (-not $Quiet -and -not [string]::IsNullOrWhiteSpace($standardError))
        {
            Write-Host $standardError.TrimEnd()
        }

        if ($process.ExitCode -ne 0)
        {
            $detail = if ([string]::IsNullOrWhiteSpace($standardError)) { $standardOutput } else { $standardError }
            if (-not [string]::IsNullOrWhiteSpace($detail)) { $detail = $detail.Trim() }
            throw "$Activity failed with exit code $($process.ExitCode). $detail"
        }
    }
    finally
    {
        if ($null -ne $process) { $process.Dispose() }
        Remove-Item -LiteralPath $standardOutputPath, $standardErrorPath -Force -ErrorAction SilentlyContinue
    }
}

function Start-DockerDesktop
{
    param([int]$TimeoutSeconds = 10)

    try
    {
        # Request startup even if GUI/backend processes exist: they may still be
        # initializing, or Desktop may be stopped while its background helpers remain.
        Invoke-DockerCommand -Arguments "desktop start --detach --timeout $TimeoutSeconds" `
            -Activity "Requesting Docker Desktop startup" -TimeoutSeconds $TimeoutSeconds -Quiet
        return
    }
    catch
    {
        Write-Host "Docker Desktop startup command was unavailable or failed; trying the installed application. $($_.Exception.Message)"
    }

    $desktopPaths = @(
        "${env:ProgramFiles}\Docker\Docker\Docker Desktop.exe"
        "${env:LOCALAPPDATA}\Programs\DockerDesktop\Docker Desktop.exe"
    )
    $cliCommand = Get-Command $docker -ErrorAction SilentlyContinue
    if ($cliCommand -and $cliCommand.Source)
    {
        $desktopPaths += Join-Path (Split-Path $cliCommand.Source) "..\..\Docker Desktop.exe"
    }

    $desktopPath = $desktopPaths | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (-not $desktopPath)
    {
        throw "Docker is not ready and Docker Desktop could not be found. Install or start Docker Desktop, then run server.ps1 again."
    }

    Start-Process -FilePath $desktopPath -WindowStyle Hidden -ErrorAction Stop | Out-Null
}

function Wait-DockerReady
{
    param([ValidateRange(1, 3600)][int]$TimeoutSeconds = 300)

    Write-Host "Checking Docker engine readiness (up to $TimeoutSeconds seconds)..."
    $timer = [System.Diagnostics.Stopwatch]::StartNew()
    $startupRequested = $false
    $lastDockerError = "Docker engine did not respond."
    while ($timer.Elapsed.TotalSeconds -lt $TimeoutSeconds)
    {
        $remainingSeconds = [int][Math]::Ceiling($TimeoutSeconds - $timer.Elapsed.TotalSeconds)
        try
        {
            # Server.Version requires a response from the engine. Unlike full
            # docker info, it doesn't collect client plugin diagnostics on every poll.
            Invoke-DockerCommand -Arguments 'version --format "{{.Server.Version}}"' -Activity "Checking Docker engine" `
                -TimeoutSeconds ([Math]::Min(3, $remainingSeconds)) -Quiet
            Write-Host "Docker is ready. Continuing server startup."
            return
        }
        catch
        {
            $lastDockerError = $_.Exception.Message
        }

        $remainingSeconds = [int][Math]::Ceiling($TimeoutSeconds - $timer.Elapsed.TotalSeconds)
        if (-not $startupRequested -and $remainingSeconds -gt 0)
        {
            Write-Host "Docker engine is unavailable. Requesting Docker Desktop startup..."
            Start-DockerDesktop -TimeoutSeconds ([Math]::Min(10, $remainingSeconds))
            $startupRequested = $true
        }

        $remainingMilliseconds = [int][Math]::Max(0, ($TimeoutSeconds * 1000) - $timer.ElapsedMilliseconds)
        if ($remainingMilliseconds -gt 0)
        {
            Write-Host ("Waiting for Docker engine: {0:N0}/{1} seconds. Desktop processes alone do not indicate readiness." -f $timer.Elapsed.TotalSeconds, $TimeoutSeconds)
            Start-Sleep -Milliseconds ([Math]::Min(2000, $remainingMilliseconds))
        }
    }

    throw "Docker engine did not become ready within $TimeoutSeconds seconds. Open Docker Desktop and check its engine/WSL status. Server startup was stopped. Last Docker error: $lastDockerError"
}

function Test-VcSqlReady
{
    param([string]$ConnectionString)

    $connection = [System.Data.SqlClient.SqlConnection]::new("$ConnectionString;Connect Timeout=3;Pooling=False")
    try
    {
        $connection.Open()
        return $true
    }
    catch [System.Data.SqlClient.SqlException]
    {
        return $false
    }
    finally
    {
        $connection.Dispose()
    }
}

$connectionString = "Server=localhost,1433;Database=virtualcompany;User Id=sa;Password=$sqlPassword;TrustServerCertificate=True;Encrypt=False;MultipleActiveResultSets=True"
if (Test-VcSqlReady -ConnectionString $connectionString)
{
    if ((Get-UICulture).TwoLetterISOLanguageName -eq 'sv')
    {
        Write-Host "Använder den befintliga SQL Server-anslutningen till virtualcompany."
    }
    else
    {
        Write-Host "Using the existing SQL Server connection to virtualcompany."
    }
}
else
{
    if (-not (Get-Command docker -ErrorAction SilentlyContinue))
    {
        $defaultDockerPath = "C:\Program Files\Docker\Docker\resources\bin\docker.exe"
        if (Test-Path $defaultDockerPath)
        {
            $docker = $defaultDockerPath
        }
        else
        {
            throw "Docker CLI is not installed or not available on PATH."
        }
    }

    Wait-DockerReady

    $escapedComposeFile = '"' + $composeFile.Replace('"', '\"') + '"'
    Invoke-DockerCommand `
        -Arguments "compose -f $escapedComposeFile up -d sqlserver" `
        -Activity "Starting the Virtual Company SQL Server container" `
        -TimeoutSeconds 60
}

$maxAttempts = 30
Write-Host "Waiting for SQL Server on localhost:1433..."
for ($attempt = 1; $attempt -le $maxAttempts; $attempt++)
{
    $tcpClient = $null
    try
    {
        $tcpClient = [System.Net.Sockets.TcpClient]::new()
        $connectTask = $tcpClient.ConnectAsync("127.0.0.1", 1433)
        if ($connectTask.Wait(1000) -and $tcpClient.Connected)
        {
            Write-Host "SQL Server is accepting TCP connections."
            break
        }
    }
    catch
    {
    }
    finally
    {
        if ($null -ne $tcpClient)
        {
            $tcpClient.Dispose()
        }
    }

    if ($attempt -eq $maxAttempts)
    {
        throw "SQL Server container did not become reachable on localhost:1433 within 30 seconds."
    }

    Start-Sleep -Seconds 1
}

Write-Host "Development startup applies pending EF Core migrations before hosted workers start."
Write-Host "Building and starting the API on http://localhost:5301..."
& (Join-Path $PSScriptRoot "run-api.ps1") -ConnectionString $connectionString
exit $LASTEXITCODE
