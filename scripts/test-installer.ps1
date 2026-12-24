param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet('x64','x86')][string]$Architecture = 'x64',
    [string]$PayloadDirectory,
    [switch]$InstallCycle
)

$ErrorActionPreference = 'Stop'
$packagePath = (Resolve-Path -LiteralPath $Package).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
$binaryDirectory = if ($Architecture -eq 'x64') { 'windows' } else { 'windows-x86' }
$reference = if ($PayloadDirectory) { (Resolve-Path -LiteralPath $PayloadDirectory).Path } else {
    Join-Path (Split-Path -Parent $PSScriptRoot) "dist\$binaryDirectory"
}
if (Test-Path -LiteralPath $output) { throw 'Choose a new installer validation directory.' }
New-Item -ItemType Directory -Path $output | Out-Null

function Run-Msi([string[]]$Options, [string]$Log) {
    $quotedPackage = '"' + $packagePath + '"'
    $flags = @($Options[0], $quotedPackage) + @($Options | Select-Object -Skip 1) +
        @('/qn', '/norestart', '/l*v', ('"' + $Log + '"'))
    $run = Start-Process -FilePath (Join-Path $env:WINDIR 'System32\msiexec.exe') -ArgumentList $flags -WindowStyle Hidden -Wait -PassThru
    if ($run.ExitCode -ne 0) {
        if (Test-Path -LiteralPath $Log) { Get-Content -LiteralPath $Log -Tail 30 | Write-Host }
        throw "Windows Installer exited with $($run.ExitCode)."
    }
}

function Test-InstalledPayload([string]$Directory) {
    $desktop = Get-ChildItem -LiteralPath $Directory -Recurse -Filter Pagivault.exe | Select-Object -First 1
    $console = Get-ChildItem -LiteralPath $Directory -Recurse -Filter Pagivault-Cli.exe | Select-Object -First 1
    $license = Get-ChildItem -LiteralPath $Directory -Recurse -Filter LICENSE.txt | Select-Object -First 1
    $notices = Get-ChildItem -LiteralPath $Directory -Recurse -Filter FONT_DATA_NOTICES.txt | Select-Object -First 1
    if ($null -eq $desktop -or $null -eq $console -or $null -eq $license -or $null -eq $notices) { throw 'Incomplete MSI payload.' }
    foreach ($file in @($desktop, $console, $license, $notices)) {
        $expected = Get-FileHash -LiteralPath (Join-Path $reference $file.Name) -Algorithm SHA256
        if ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $expected.Hash) {
            throw "MSI payload hash differs for $($file.Name)."
        }
    }
    & $console.FullName --version
    if ($LASTEXITCODE -ne 0) { throw 'Packaged CLI version command failed.' }
    & $console.FullName --probe-worker
    if ($LASTEXITCODE -ne 0) { throw 'Packaged worker probe failed.' }
}

$extraction = Join-Path $output 'extracted'
Run-Msi @('/a', ('TARGETDIR="' + $extraction + '"')) (Join-Path $output 'admin-extract.log')
Test-InstalledPayload $extraction
Write-Output 'Windows Installer administrative extraction verified.'

if ($InstallCycle) {
    $shortcut = if ($Architecture -eq 'x64') { 'Pagivault.lnk' } else { 'Pagivault (32-bit).lnk' }
    $registration = if ($Architecture -eq 'x64') { 'HKCU:\Software\Pagivault' } else { 'HKCU:\Software\Pagivault-x86' }
    $startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) $shortcut
    if ((Test-Path -LiteralPath $registration) -or (Test-Path -LiteralPath $startMenu)) {
        throw 'An existing Pagivault registration or shortcut is present; leaving it untouched.'
    }
    $installation = Join-Path $output 'installed'
    $registered = $false
    try {
        Run-Msi @('/i', ('INSTALLDIR="' + $installation + '"')) (Join-Path $output 'install.log')
        $registered = $true
        if (!(Test-Path -LiteralPath $startMenu)) { throw 'Expected per-user Start menu shortcut was not created.' }
        Test-InstalledPayload $installation
    } finally {
        if ($registered) { Run-Msi @('/x') (Join-Path $output 'uninstall.log') }
    }
    $leftovers = @()
    if (Test-Path -LiteralPath $installation) {
        $leftovers = @(Get-ChildItem -LiteralPath $installation -Recurse -File)
    }
    if ((Test-Path -LiteralPath $startMenu) -or (Test-Path -LiteralPath $registration) -or $leftovers.Count -gt 0) {
        throw 'The installer left application files, registry state or a shortcut after removal.'
    }
    Write-Output 'Per-user install, launch and uninstall verified.'
}
