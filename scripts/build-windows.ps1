param([switch]$Console, [string]$OutputDirectory, [ValidateSet('x64','x86')][string]$Architecture = 'x64')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$frameworkFolder = if ($Architecture -eq 'x64') { 'Framework64' } else { 'Framework' }
$framework = Join-Path $env:WINDIR "Microsoft.NET\$frameworkFolder\v4.0.30319"
$compiler = Join-Path $framework 'csc.exe'
$sdkRoot = if (${env:ProgramFiles(x86)}) { ${env:ProgramFiles(x86)} } else { $env:ProgramFiles }
$sdkMetadata = Join-Path $sdkRoot 'Windows Kits\10\UnionMetadata'
$winmd = Get-ChildItem $sdkMetadata -Recurse -Filter Windows.winmd |
    Where-Object { $_.Directory.Name -ne 'Facade' } |
    Sort-Object { [version]$_.Directory.Name } -Descending |
    Select-Object -First 1 -ExpandProperty FullName
$projection = Get-ChildItem (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Runtime.WindowsRuntime') -Recurse -Filter System.Runtime.WindowsRuntime.dll |
    Select-Object -First 1 -ExpandProperty FullName
$speech = Get-ChildItem (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Speech') -Recurse -Filter System.Speech.dll -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty FullName
if (!(Test-Path -LiteralPath $compiler) -or !$projection -or !$winmd -or !$speech) {
    throw 'The Windows .NET Framework compiler and speech assembly, WinRT projection, and Windows SDK metadata are required to build.'
}

$packageDirectory = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $root 'dist' }
$binaryDirectory = if ($Architecture -eq 'x64') { 'windows' } else { 'windows-x86' }
$toolDirectory = if ($Architecture -eq 'x64') { 'windows-tools' } else { 'windows-tools-x86' }
$outDir = if ($OutputDirectory -or !$Console) { Join-Path $packageDirectory $binaryDirectory } else { Join-Path $root "artifacts\$toolDirectory" }
New-Item -ItemType Directory -Force $outDir | Out-Null
$output = Join-Path $outDir 'Pagivault.exe'
$target = if ($Console) { '/target:exe' } else { '/target:winexe' }
$sources = Get-ChildItem (Join-Path $root 'src\Pagivault.Windows') -Filter *.cs | Select-Object -ExpandProperty FullName
$license = Join-Path $root 'LICENSE'
$manifest = Join-Path $root 'src\Pagivault.Windows\app.manifest'
$references = @("/reference:$projection", "/reference:$speech", "/reference:$framework\System.Runtime.dll",
                "/reference:$framework\System.Web.Extensions.dll", "/reference:$framework\System.IO.Compression.dll", "/reference:$winmd")
& $compiler /nologo /optimize+ /warnaserror+ "/platform:$Architecture" $target "/out:$output" @references "/win32manifest:$manifest" "/resource:$license,Pagivault.License" @sources
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if (!$Console) {
    $cli = Join-Path $outDir 'Pagivault-Cli.exe'
    & $compiler /nologo /optimize+ /warnaserror+ "/platform:$Architecture" /target:exe /define:PAGIVAULT_CLI "/out:$cli" @references "/win32manifest:$manifest" "/resource:$license,Pagivault.License" @sources
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $copy = Join-Path $outDir 'LICENSE.txt'
    Copy-Item $license $copy -Force
    $notices = Join-Path $outDir 'FONT_DATA_NOTICES.txt'
    Copy-Item -LiteralPath (Join-Path $root 'FONT_DATA_NOTICES.txt') -Destination $notices -Force
    $package = Join-Path $packageDirectory "Pagivault-Windows-$Architecture.zip"
    Compress-Archive -LiteralPath @($output, $cli, $copy, $notices) -DestinationPath $package -Force
    $checksum = Get-FileHash -LiteralPath $package -Algorithm SHA256
    [IO.File]::WriteAllText("$package.sha256", $checksum.Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($package) + "`n",
        [Text.Encoding]::ASCII)
    $checksum
}
Get-FileHash -LiteralPath $output -Algorithm SHA256
