[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $Destination = (Join-Path $env:LOCALAPPDATA 'Virtual Company\Recorder'),
    [switch] $SkipBrowserLink,
    [switch] $FrameworkDependent
)

$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
    throw 'Windows is required / Windows krävs.'
}
$destinationPath = [IO.Path]::GetFullPath($Destination)
$projectPath = Join-Path $PSScriptRoot '..\src\VirtualCompany.Recorder\VirtualCompany.Recorder.csproj'
if (-not $PSCmdlet.ShouldProcess($destinationPath, 'Publish Virtual Company Recorder')) { return }

$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
dotnet publish $projectPath --configuration Release --runtime win-x64 --self-contained $selfContained --output $destinationPath
if ($LASTEXITCODE -ne 0) { throw 'Recorder publish failed / Publiceringen av inspelaren misslyckades.' }
$executable = Join-Path $destinationPath 'VirtualCompany.Recorder.exe'
if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) { throw 'Recorder executable missing / Inspelarens programfil saknas.' }

if (-not $SkipBrowserLink -and $PSCmdlet.ShouldProcess('virtualcompany-recorder', 'Register the browser link for the current Windows user')) {
    $scheme = 'HKCU:\Software\Classes\virtualcompany-recorder'
    New-Item -Path $scheme -Force | Out-Null
    Set-Item -LiteralPath $scheme -Value 'URL:Virtual Company Recorder'
    New-ItemProperty -LiteralPath $scheme -Name 'URL Protocol' -Value '' -PropertyType String -Force | Out-Null
    $command = Join-Path $scheme 'shell\open\command'
    New-Item -Path $command -Force | Out-Null
    Set-Item -LiteralPath $command -Value ('"{0}" "%1"' -f $executable)
}
Get-Item -LiteralPath $executable
