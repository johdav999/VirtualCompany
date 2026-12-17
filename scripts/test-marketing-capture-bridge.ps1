# Run built VC applications with a separate renderer store and a seeded local test company.
# PowerShell 7, .NET 9 and the workstation VideoAIAgent checkout are required.
param(
    [Parameter(Mandatory)][string]$ArtifactParent,
    [string]$Renderer = (Join-Path $PSScriptRoot '../../VideoAIAgent'),
    [switch]$WithNativeFixture
)
$ErrorActionPreference = 'Stop'
$vc = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$rendererRoot = (Resolve-Path $Renderer).Path
$parent = (Resolve-Path $ArtifactParent).Path
$run = Join-Path $parent ('marketing-capture-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($run)
$tenant = '11111111-1111-1111-1111-111111111111'
$agent = '564ad531-8fc7-4d33-a276-765d5af77412'
$processes = [Collections.Generic.List[Diagnostics.Process]]::new()
$logs = [Collections.Generic.List[object]]::new()
function Start-Fixture($exe, $arguments, $variables, $cwd) {
    $info = [Diagnostics.ProcessStartInfo]::new($exe)
    $info.WorkingDirectory = $cwd
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardError = $true
    $info.RedirectStandardOutput = $true
    foreach ($arg in $arguments) { $info.ArgumentList.Add($arg) }
    foreach ($pair in $variables.GetEnumerator()) { $info.Environment[$pair.Key] = $pair.Value }
    $process = [Diagnostics.Process]::Start($info)
    $processes.Add($process)
    foreach ($channel in @('StandardError','StandardOutput')) {
        $file = [IO.File]::Create((Join-Path $run "$($process.Id)-$channel.log"))
        $logs.Add(@{File=$file; Copy=$process.$channel.BaseStream.CopyToAsync($file)})
    }
}
function Free-Port {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try { return $listener.LocalEndpoint.Port } finally { $listener.Stop() }
}
function Wait-Ready($uri, $headers) {
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        foreach ($process in $processes) {
            if ($process.HasExited) { throw "Fixture process $($process.Id) exited ($($process.ExitCode)). See $run." }
        }
        try {
            $response = Invoke-WebRequest $uri -Headers $headers -TimeoutSec 2 -SkipHttpErrorCheck
            if ($response.StatusCode -eq 200) { return }
        } catch { }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Readiness check timed out at $uri"
}
function Assert-Equal($value, $expected, $description) {
    if ($value -ne $expected) { throw "$description (expected $expected, observed $value)" }
}
$bridgeSecret = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$captureSecret = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$bridgeHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($bridgeSecret)))
$port = Free-Port
$apiPort = Free-Port
while ($apiPort -eq $port) { $apiPort = Free-Port }
$hostUrl = "http://127.0.0.1:$apiPort"
$serviceUrl = "http://127.0.0.1:$port"
$captureWorker = if ($WithNativeFixture) {
    (Resolve-Path -LiteralPath (Join-Path $rendererRoot 'build/capture/Release/capture-fixture.exe')).Path
} else { '' }
$headers = @{'X-Company-Id'=$tenant;'X-Dev-Auth-Subject'='p01-owner';'X-Dev-Auth-Email'='p01-owner@example.com'}
$base = "$hostUrl/api/marketing/capture/agents/$agent"
try {
    Start-Fixture 'node' @('src/api/main.mjs') @{
        PORT="$port"; VIDEO_DATA_DIR=(Join-Path $run 'service'); VIDEO_CAPTURE_TOKEN=$captureSecret;
        VIDEO_CAPTURE_COMPANY=$tenant; VIDEO_CAPTURE_WORKER=$captureWorker; VIDEO_CAPTURE_ALLOW_MUSIC='false'
    } $rendererRoot
    Wait-Ready "$serviceUrl/health" @{}
    Start-Fixture 'dotnet' @((Join-Path $vc 'tests/VirtualCompany.Workspace.Uat/bin/Debug/net9.0/VirtualCompany.Workspace.Uat.dll'), '--urls', $hostUrl) @{
        MARKETING_SME_UAT='1'; MARKETING_CAPTURE_UAT='1'; ASPNETCORE_ENVIRONMENT='Development';
        "MarketingCapture__Workstations__${tenant}__TokenSha256"=$bridgeHash
    } $vc
    Wait-Ready "$hostUrl/_uat/health" @{}
    Start-Fixture 'dotnet' @((Join-Path $vc 'src/VirtualCompany.CaptureBridge/bin/Debug/net9.0/VirtualCompany.CaptureBridge.dll')) @{
        VIDEO_CAPTURE_TOKEN=$captureSecret; VIDEO_CAPTURE_SERVICE_URL=$serviceUrl; VC_CAPTURE_BRIDGE_TOKEN=$bridgeSecret;
        VC_CAPTURE_BRIDGE_URL="ws://127.0.0.1:$apiPort/api/marketing/capture-bridge/$tenant"
    } $vc
    Wait-Ready "$base/capabilities" $headers
    $wrongHeaders = $headers.Clone()
    $wrongHeaders['X-Company-Id']='22222222-2222-2222-2222-222222222222'
    $wrong = Invoke-WebRequest "$base/library" -Headers $wrongHeaders -SkipHttpErrorCheck
    if ($wrong.StatusCode -notin @(403,404)) { throw "Cross-company read was not rejected ($($wrong.StatusCode))." }
    $wrong = Invoke-WebRequest "$base/render/$([Guid]::NewGuid())" -Headers $wrongHeaders -Method Post -Body '{}' -ContentType 'application/json' -SkipHttpErrorCheck
    if ($wrong.StatusCode -notin @(403,404)) { throw "Cross-company write was not rejected ($($wrong.StatusCode))." }

    $video = Join-Path $run 'fixture.mp4'
    $audio = Join-Path $run 'fixture.wav'
    & ffmpeg -hide_banner -loglevel error -nostdin -f lavfi -i testsrc2=size=320x180:rate=30 -t 2 -c:v libx264 $video
    if ($LASTEXITCODE) { throw 'Video fixture encoding failed.' }
    & ffmpeg -hide_banner -loglevel error -nostdin -f lavfi -i sine=frequency=880:sample_rate=48000 -t 2 -c:a pcm_s16le $audio
    if ($LASTEXITCODE) { throw 'Audio fixture encoding failed.' }
    $picture = Invoke-RestMethod "$base/import/$([Guid]::NewGuid())?name=Gameplay.mp4" -Method Post -InFile $video -Headers $headers -ContentType application/octet-stream
    $sound = Invoke-RestMethod "$base/import/$([Guid]::NewGuid())?name=Voice.wav" -Method Post -InFile $audio -Headers $headers -ContentType application/octet-stream
    Assert-Equal $picture.sha256 (Get-FileHash $video).Hash 'Imported video checksum'
    Assert-Equal $sound.sha256 (Get-FileHash $audio).Hash 'Imported audio checksum'
    Assert-Equal $picture.displayName 'Gameplay.mp4' 'Durable video label'
    Assert-Equal $sound.displayName 'Voice.wav' 'Durable audio label'
    $preview = Invoke-RestMethod "$base/preview/$($picture.assetId)" -Headers $headers
    if ($preview.sourceTimeUs -lt 1 -or $preview.jpegBase64.Length -lt 50) { throw 'Missing time-bound evidence frame.' }
    $library = Invoke-RestMethod "$base/library" -Headers $headers
    Assert-Equal $library.assets.Count 2 'Company library size'
    $clips = @(
        @{assetId=$picture.assetId;sha256=$picture.sha256;kind='video';sourceInUs=100000;timelineStartUs=0;durationUs=1000000;layer=0},
        @{assetId=$sound.assetId;sha256=$sound.sha256;kind='audio';sourceInUs=0;timelineStartUs=100000;durationUs=900000;layer=1;gainDb=-6}
    )
    $sessionId = $null
    if ($WithNativeFixture) {
        $sources = (Invoke-RestMethod "$base/capabilities" -Headers $headers).sources
        Assert-Equal (($sources.sourceId | Sort-Object) -join ',') 'fixture-process,fixture-window' 'Synthetic workstation sources'
        $configuration = @{
            schemaVersion=1; fps=30; width=640; height=360; maxDurationSeconds=20
            tracks=@($sources | ForEach-Object { @{trackId=[Guid]::NewGuid(); role=$_.role; sourceId=$_.sourceId; required=$true} })
        } | ConvertTo-Json -Depth 4
        $session = Invoke-RestMethod "$base/create/$([Guid]::NewGuid())" -Headers $headers -Method Post -Body $configuration -ContentType application/json
        $sessionId = $session.id
        $start = "$base/start/$([Guid]::NewGuid())/$sessionId"
        [void](Invoke-RestMethod $start -Headers $headers -Method Post)
        $deadline = [DateTime]::UtcNow.AddSeconds(25)
        do {
            $session = Invoke-RestMethod "$base/session/$sessionId" -Headers $headers
            if ($session.state -ne 'starting') { break }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $deadline)
        Assert-Equal $session.state 'recording' 'Started native capture through the bridge'
        Start-Sleep -Seconds 4
        [void](Invoke-RestMethod "$base/stop/$([Guid]::NewGuid())/$sessionId" -Headers $headers -Method Post)
        $deadline = [DateTime]::UtcNow.AddSeconds(25)
        do {
            $session = Invoke-RestMethod "$base/session/$sessionId" -Headers $headers
            if ($session.state -ne 'stopping') { break }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $deadline)
        Assert-Equal $session.state 'completed' 'Finalized native capture through the bridge'
        $manifest = Invoke-RestMethod "$base/manifest/$sessionId" -Headers $headers
        $nativeClips = foreach ($track in $manifest.tracks) {
            $segment = $track.segments[0]
            if (!$segment -or $segment.durationUs -lt 1000000) { throw "Missing native $($track.kind) segment." }
            @{assetId=$segment.assetId; sha256=$segment.sha256; kind=$track.kind; sourceInUs=0; timelineStartUs=0; durationUs=1000000; layer=0}
        }
        Assert-Equal (($nativeClips.kind | Sort-Object) -join ',') 'audio,video' 'Native capture track types'
        $clips = @($nativeClips) + @($clips[1])
    }
    $spec = @{schemaVersion=2;template='media-timeline';width=320;height=180;fps=30;durationUs=1000000;clips=$clips} | ConvertTo-Json -Depth 6
    $submit = "$base/render/$([Guid]::NewGuid())"
    $job = Invoke-RestMethod $submit -Method Post -Body $spec -ContentType application/json -Headers $headers
    $replay = Invoke-RestMethod $submit -Method Post -Body $spec -ContentType application/json -Headers $headers
    Assert-Equal $job.id $replay.id 'Idempotent render'
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    do {
        $job = Invoke-RestMethod "$base/job/$($job.id)" -Headers $headers
        if ($job.state -in @('succeeded','failed','cancelled')) { break }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    Assert-Equal $job.state 'succeeded' 'Timeline render'
    Assert-Equal $job.result.technicalQaPassed $true 'Technical QA'
    $samples = Invoke-RestMethod "$base/job-preview/$($job.id)" -Headers $headers
    Assert-Equal $samples.sha256 $job.result.sha256 'Review evidence checksum'
    Assert-Equal $samples.frames.Count 3 'Rendered opening, middle and closing frames'
    $output = Join-Path $run 'review.mp4'
    Invoke-WebRequest "$base/video/$($job.id)" -OutFile $output -Headers $headers
    Assert-Equal (Get-FileHash $output).Hash $job.result.sha256 'Bridged download checksum'
    $rangedHeaders = $headers.Clone()
    $rangedHeaders['Range'] = 'bytes=8-23'
    $partial = Invoke-WebRequest "$base/video/$($job.id)" -Headers $rangedHeaders
    Assert-Equal $partial.StatusCode 206 'Range status'
    Assert-Equal $partial.RawContentLength 16 'Range length'
    Assert-Equal ([Convert]::ToHexString([byte[]]$partial.Content)) ([Convert]::ToHexString([byte[]]([IO.File]::ReadAllBytes($output)[8..23]))) 'Range bytes'
    $pending = Invoke-RestMethod "$base/review/$($job.id)" -Headers $headers
    if ($null -ne $pending.approved) { throw 'The render bypassed editorial review.' }
    # Exercise a rejection, so the automated run never grants creative approval.
    $decision = Invoke-RestMethod "$base/review/$([Guid]::NewGuid())/$($job.id)" -Method Post -Headers $headers -ContentType application/json -Body (@{approved=$false;sha256=$job.result.sha256}|ConvertTo-Json)
    Assert-Equal $decision.approved $false 'Checksum-bound review decision'
    $result = @{sessionId=$sessionId;nativeFixture=[bool]$WithNativeFixture;jobId=$job.id;output=$output;sha256=$job.result.sha256;technicalQa=$true;review='rejected-test';importedAssets=2;reviewFrames=$samples.frames.Count;rangeStatus=$partial.StatusCode;crossTenantReadAndWriteDenied=$true}
    $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'acceptance.json')
    $result | ConvertTo-Json
} finally {
    foreach ($process in $processes) {
        if (!$process.HasExited) { $process.Kill($true); [void]$process.WaitForExit(5000) }
        $process.Dispose()
    }
    foreach ($log in $logs) {
        try { [void]$log.Copy.Wait(2000) } finally { $log.File.Dispose() }
    }
}
