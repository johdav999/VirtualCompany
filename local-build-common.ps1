$script:VcLocalConfiguration = "LocalRun"
$script:VcSnapshotRetentionCount = 5

function Get-VcLocalConfiguration
{
    return $script:VcLocalConfiguration
}

function Get-VcRuntimeStorageDirectory
{
    param([Parameter(Mandatory = $true)][string]$StateDirectory)

    $runtimeSetting = Join-Path $StateDirectory "runtime-directory.txt"
    if (-not (Test-Path -LiteralPath $runtimeSetting -PathType Leaf))
    {
        return $StateDirectory
    }

    $runtimeDirectory = ([string](Get-Content -LiteralPath $runtimeSetting -Raw)).Trim()
    if ([string]::IsNullOrWhiteSpace($runtimeDirectory))
    {
        return $StateDirectory
    }

    if (-not [System.IO.Path]::IsPathRooted($runtimeDirectory))
    {
        $runtimeDirectory = Join-Path $StateDirectory $runtimeDirectory
    }
    return [System.IO.Path]::GetFullPath($runtimeDirectory)
}

function Get-VcLocalBuildArtifactsPath
{
    param([string]$StateDirectory, [string]$RuntimeStorage)

    # Keep MSBuild's incremental output separate for checkouts that share runtime storage.
    $checkoutPath = [System.IO.Path]::GetFullPath($StateDirectory).ToUpperInvariant()
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    try
    {
        $hash = $sha256.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($checkoutPath))
        $checkoutKey = [BitConverter]::ToString($hash, 0, 8).Replace('-', '').ToLowerInvariant()
    }
    finally
    {
        $sha256.Dispose()
    }

    return Join-Path $RuntimeStorage "build-artifacts\$checkoutKey"
}

function Assert-VcPortAvailable
{
    param([Parameter(Mandatory = $true)][int]$Port)

    if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue)
    {
        if ([System.Globalization.CultureInfo]::CurrentUICulture.TwoLetterISOLanguageName -eq 'sv')
        {
            throw "Port $Port är redan upptagen."
        }
        throw "Port $Port is already in use."
    }
}

function Enter-VcBuildLock
{
    param(
        [Parameter(Mandatory = $true)]
        [string]$StateDirectory,

        [string]$Operation = "local build",

        [int]$TimeoutSeconds = 300
    )

    New-Item -ItemType Directory -Path $StateDirectory -Force | Out-Null
    $lockPath = Join-Path $StateDirectory "local-build.lock"
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $waitStartedUtc = [DateTime]::UtcNow
    $reportedWait = $false
    $nextProgressUtc = $waitStartedUtc

    while ([DateTime]::UtcNow -lt $deadline)
    {
        try
        {
            $stream = $null
            $stream = [System.IO.File]::Open(
                $lockPath,
                [System.IO.FileMode]::OpenOrCreate,
                [System.IO.FileAccess]::ReadWrite,
                [System.IO.FileShare]::Read)
            $stream.SetLength(0)
            $writer = [System.IO.StreamWriter]::new($stream, [System.Text.Encoding]::UTF8, 1024, $true)
            $metadata = "PID={0};AcquiredUtc={1};Operation={2}" -f $PID, [DateTime]::UtcNow.ToString("O"), $Operation
            $writer.Write($metadata)
            $writer.Flush()
            $writer.Dispose()
            return $stream
        }
        catch [System.IO.IOException]
        {
            $nowUtc = [DateTime]::UtcNow
            if (-not $reportedWait -or $nowUtc -ge $nextProgressUtc)
            {
                $owner = $null
                try
                {
                    $owner = Get-Content -LiteralPath $lockPath -Raw -ErrorAction Stop
                }
                catch
                {
                    # Older script versions opened the lock without read sharing.
                }

                $elapsedSeconds = [Math]::Floor(($nowUtc - $waitStartedUtc).TotalSeconds)
                if ([string]::IsNullOrWhiteSpace($owner))
                {
                    Write-Host "Another Virtual Company build is running. Waiting for the shared build lock ($elapsedSeconds seconds elapsed)..."
                }
                else
                {
                    Write-Host "Another Virtual Company build is running [$owner]. Waiting for the shared build lock ($elapsedSeconds seconds elapsed)..."
                }
                $reportedWait = $true
                $nextProgressUtc = $nowUtc.AddSeconds(15)
            }
            Start-Sleep -Milliseconds 500
        }
        catch
        {
            if ($null -ne $stream)
            {
                $stream.Dispose()
            }
            throw
        }
    }

    throw "Timed out after $TimeoutSeconds seconds waiting for '$lockPath'. Stop the other local build or wait for it to finish."
}

function Stop-VcProcessesRunningFromBuildDirectory
{
    param(
        [Parameter(Mandatory = $true)]
        [string]$BuildDirectory,

        [Parameter(Mandatory = $true)]
        [string]$EntryAssembly
    )

    $resolvedBuildDirectory = [System.IO.Path]::GetFullPath($BuildDirectory).TrimEnd('\')
    $entryAssemblyPath = Join-Path $resolvedBuildDirectory $EntryAssembly
    $entryExecutablePath = [System.IO.Path]::ChangeExtension($entryAssemblyPath, ".exe")
    $entryAssemblyPathLower = $entryAssemblyPath.ToLowerInvariant()
    $entryExecutablePathLower = $entryExecutablePath.ToLowerInvariant()

    $candidates = Get-CimInstance Win32_Process -ErrorAction SilentlyContinue |
        Where-Object {
            $commandLine = [string]$_.CommandLine
            $commandLineLower = $commandLine.ToLowerInvariant()
            $_.ProcessId -ne $PID -and
            ($_.Name -eq "dotnet.exe" -or $_.Name -eq ([System.IO.Path]::GetFileName($entryExecutablePath))) -and
            -not [string]::IsNullOrWhiteSpace($commandLine) -and
            ($commandLineLower.Contains($entryAssemblyPathLower) -or
             $commandLineLower.Contains($entryExecutablePathLower))
        }

    foreach ($candidate in @($candidates))
    {
        $process = Get-Process -Id ([int]$candidate.ProcessId) -ErrorAction SilentlyContinue
        if ($null -eq $process)
        {
            continue
        }

        Write-Host "Stopping process $($process.Id) running from the stable build directory..."
        Stop-Process -Id $process.Id -Force -ErrorAction Stop
        $process.WaitForExit(10000) | Out-Null
    }
}

function Copy-VcBuildSnapshot
{
    param(
        [Parameter(Mandatory = $true)]
        [string]$BuildDirectory,

        [Parameter(Mandatory = $true)]
        [string]$RunDirectory,

        [Parameter(Mandatory = $true)]
        [string]$EntryAssembly
    )

    $entryAssemblyPath = Join-Path $BuildDirectory $EntryAssembly
    if (-not (Test-Path -LiteralPath $entryAssemblyPath))
    {
        throw "The build completed without producing '$entryAssemblyPath'."
    }

    New-Item -ItemType Directory -Path $RunDirectory -Force | Out-Null
    Copy-Item -Path (Join-Path $BuildDirectory "*") -Destination $RunDirectory -Recurse -Force
}

function Remove-VcOldRunSnapshots
{
    param(
        [Parameter(Mandatory = $true)]
        [string]$RunsDirectory,

        [string]$ProtectedDirectory,

        [int]$Keep = $script:VcSnapshotRetentionCount
    )

    if (-not (Test-Path -LiteralPath $RunsDirectory))
    {
        return
    }

    $resolvedRunsDirectory = [System.IO.Path]::GetFullPath($RunsDirectory).TrimEnd('\')
    $resolvedProtectedDirectory = if ([string]::IsNullOrWhiteSpace($ProtectedDirectory)) {
        $null
    } else {
        [System.IO.Path]::GetFullPath($ProtectedDirectory).TrimEnd('\')
    }
    $directories = @(Get-ChildItem -LiteralPath $resolvedRunsDirectory -Directory |
        Where-Object { $_.Name -match '^\d{17}$' -and -not ($_.Attributes -band [System.IO.FileAttributes]::ReparsePoint) } |
        Sort-Object LastWriteTimeUtc -Descending)
    $retained = 0

    foreach ($directory in $directories)
    {
        $resolvedCandidate = [System.IO.Path]::GetFullPath($directory.FullName).TrimEnd('\')
        $isChild = $resolvedCandidate.StartsWith(
            "$resolvedRunsDirectory\",
            [System.StringComparison]::OrdinalIgnoreCase)
        if (-not $isChild)
        {
            throw "Refusing to remove snapshot outside '$resolvedRunsDirectory': '$resolvedCandidate'."
        }

        if ($resolvedCandidate -eq $resolvedProtectedDirectory -or $retained -lt $Keep)
        {
            $retained++
            continue
        }

        try
        {
            Remove-Item -LiteralPath $resolvedCandidate -Recurse -Force -ErrorAction Stop
        }
        catch [System.UnauthorizedAccessException]
        {
            Write-Warning "Could not remove old runtime snapshot '$resolvedCandidate' because one or more files are still in use. The snapshot was retained and startup will continue."
        }
        catch [System.IO.IOException]
        {
            Write-Warning "Could not remove old runtime snapshot '$resolvedCandidate' because one or more files are still in use. The snapshot was retained and startup will continue."
        }
    }
}
