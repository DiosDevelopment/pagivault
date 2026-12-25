param(
    [string]$Version = '1.3.1',
    [ValidateSet('x64','x86')][string]$Architecture = 'x64',
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Specify a three-part MSI version.' }
$root = Split-Path -Parent $PSScriptRoot
$dist = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $root 'dist' }
$isX64 = $Architecture -eq 'x64'
$payload = Join-Path $dist $(if ($isX64) { 'windows' } else { 'windows-x86' })
$identity = if ($isX64) { '' } else { 'x86/' }
$componentAttributes = if ($isX64) { 256 } else { 0 }
$platform = if ($isX64) { 'x64' } else { 'Intel' }
$registryLocator = if ($isX64) { 18 } else { 2 }
$productName = if ($isX64) { 'Pagivault' } else { 'Pagivault (32-bit)' }
$installFolder = if ($isX64) { 'Pagivault' } else { 'PAGI86|Pagivault-x86' }
$registryKey = if ($isX64) { 'Software\Pagivault' } else { 'Software\Pagivault-x86' }
$shortcutName = if ($isX64) { 'Pagivault' } else { 'PAGI86|Pagivault (32-bit)' }
$osCheck = if ($isX64) { 'VersionNT64 AND PAGIVAULTOSBUILD >= 22000' } else { 'PAGIVAULTOSBUILD >= 19045' }
$osRequirement = if ($isX64) { 'Windows 11 x64' } else { 'Windows 10 22H2 or newer' }
$working = Join-Path $root ('artifacts\msi-build-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $working | Out-Null
$package = Join-Path $dist "Pagivault-$Version-Windows-$Architecture.msi"
$temporary = Join-Path $working 'package.msi'
$cabinet = Join-Path $working 'Pagivault.cab'

function Stable-Guid([string]$Label) {
    $digest = [Security.Cryptography.SHA256]::Create()
    try {
        [byte[]]$bytes = $digest.ComputeHash([Text.Encoding]::UTF8.GetBytes("Pagivault Windows Installer/$Label"))[0..15]
        ([guid]::new($bytes)).ToString('B').ToUpperInvariant()
    } finally { $digest.Dispose() }
}

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PagivaultMsi
{
    [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiOpenDatabase(string file, IntPtr persist, out uint database);
    [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiDatabaseOpenView(uint database, string sql, out uint view);
    [DllImport("msi.dll")] public static extern uint MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll")] public static extern uint MsiViewClose(uint view);
    [DllImport("msi.dll")] public static extern uint MsiCloseHandle(uint handle);
    [DllImport("msi.dll")] public static extern uint MsiCreateRecord(uint fields);
    [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiRecordSetString(uint record, uint field, string text);
    [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiRecordSetStream(uint record, uint field, string file);
    [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiGetSummaryInformation(uint database, string path, uint updates, out uint summary);
    [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiSummaryInfoSetProperty(uint summary, uint id, uint type, int number, IntPtr time, string text);
    [DllImport("msi.dll")] public static extern uint MsiSummaryInfoPersist(uint summary);
    [DllImport("msi.dll")] public static extern uint MsiDatabaseCommit(uint database);
}
'@

function Assert-Msi([uint32]$Result, [string]$Context) {
    if ($Result -ne 0) { throw "Windows Installer returned $Result for $Context." }
}

function Query-Msi([string]$Sql, [uint32]$Record = 0) {
    [uint32]$view = 0
    Assert-Msi ([PagivaultMsi]::MsiDatabaseOpenView($database, $Sql, [ref]$view)) $Sql
    try { Assert-Msi ([PagivaultMsi]::MsiViewExecute($view, $Record)) $Sql }
    finally {
        [PagivaultMsi]::MsiViewClose($view) | Out-Null
        [PagivaultMsi]::MsiCloseHandle($view) | Out-Null
    }
}

function Text-Msi([string]$Text) {
    "'" + $Text.Replace("'", "''") + "'"
}

$entries = @(
    @{ Key = 'DesktopExe'; Component = 'Desktop'; Name = 'Pagivault.exe'; Short = 'PAGIVLT.EXE' },
    @{ Key = 'ConsoleExe'; Component = 'Console'; Name = 'Pagivault-Cli.exe'; Short = 'PAGIVCLI.EXE' },
    @{ Key = 'SoftwareLicense'; Component = 'License'; Name = 'LICENSE.txt'; Short = 'LICENSE.TXT' },
    @{ Key = 'FontDataNotices'; Component = 'FontNotices'; Name = 'FONT_DATA_NOTICES.txt'; Short = 'FONTDATA.TXT' }
)
$cabSpec = @(
    '.OPTION EXPLICIT',
    '.Set Cabinet=ON',
    '.Set Compress=ON',
    '.Set CompressionType=MSZIP',
    '.Set CabinetNameTemplate=Pagivault.cab',
    ".Set DiskDirectoryTemplate=""$working""",
    ".Set InfFileName=""$(Join-Path $working 'payload.inf')""",
    ".Set RptFileName=""$(Join-Path $working 'payload.rpt')"""
)
foreach ($entry in $entries) {
    $source = Join-Path $payload $entry.Name
    if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "Build the standalone payload first. Missing $($entry.Name)." }
    if ($entry.Component -in 'Desktop','Console' -and [Diagnostics.FileVersionInfo]::GetVersionInfo($source).FileVersion -ne "$Version.0") {
        throw "The executable version for $($entry.Name) does not match MSI version $Version."
    }
    $cabSpec += """$source"" $($entry.Key)"
}
$directive = Join-Path $working 'cabinet.ddf'
[IO.File]::WriteAllLines($directive, [string[]]$cabSpec, [Text.Encoding]::Default)
& makecab.exe /V1 /F $directive
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $cabinet)) { throw 'Could not create embedded cabinet.' }

[uint32]$database = 0
Assert-Msi ([PagivaultMsi]::MsiOpenDatabase($temporary, [IntPtr]3, [ref]$database)) 'create database'
try {
    $tables = @(
        'CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` CHAR(0) NOT NULL LOCALIZABLE PRIMARY KEY `Property`)',
        'CREATE TABLE `Directory` (`Directory` CHAR(72) NOT NULL, `Directory_Parent` CHAR(72), `DefaultDir` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Directory`)',
        'CREATE TABLE `Component` (`Component` CHAR(72) NOT NULL, `ComponentId` CHAR(38), `Directory_` CHAR(72) NOT NULL, `Attributes` SHORT NOT NULL, `Condition` CHAR(255), `KeyPath` CHAR(72) PRIMARY KEY `Component`)',
        'CREATE TABLE `Feature` (`Feature` CHAR(38) NOT NULL, `Feature_Parent` CHAR(38), `Title` CHAR(64) LOCALIZABLE, `Description` CHAR(255) LOCALIZABLE, `Display` SHORT, `Level` SHORT NOT NULL, `Directory_` CHAR(72), `Attributes` SHORT NOT NULL PRIMARY KEY `Feature`)',
        'CREATE TABLE `FeatureComponents` (`Feature_` CHAR(38) NOT NULL, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Feature_`, `Component_`)',
        'CREATE TABLE `File` (`File` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL LOCALIZABLE, `FileSize` LONG NOT NULL, `Version` CHAR(72), `Language` CHAR(20), `Attributes` SHORT, `Sequence` SHORT NOT NULL PRIMARY KEY `File`)',
        'CREATE TABLE `Media` (`DiskId` SHORT NOT NULL, `LastSequence` LONG NOT NULL, `DiskPrompt` CHAR(64) LOCALIZABLE, `Cabinet` CHAR(255), `VolumeLabel` CHAR(32), `Source` CHAR(72) PRIMARY KEY `DiskId`)',
        'CREATE TABLE `Registry` (`Registry` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL LOCALIZABLE, `Name` CHAR(255) LOCALIZABLE, `Value` CHAR(0) LOCALIZABLE, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Registry`)',
        'CREATE TABLE `Shortcut` (`Shortcut` CHAR(72) NOT NULL, `Directory_` CHAR(72) NOT NULL, `Name` CHAR(128) NOT NULL LOCALIZABLE, `Component_` CHAR(72) NOT NULL, `Target` CHAR(72) NOT NULL, `Arguments` CHAR(255), `Description` CHAR(255) LOCALIZABLE, `Hotkey` SHORT, `Icon_` CHAR(72), `IconIndex` SHORT, `ShowCmd` SHORT, `WkDir` CHAR(72), `DisplayResourceDLL` CHAR(255), `DisplayResourceId` SHORT, `DescriptionResourceDLL` CHAR(255), `DescriptionResourceId` SHORT PRIMARY KEY `Shortcut`)',
        'CREATE TABLE `LaunchCondition` (`Condition` CHAR(255) NOT NULL, `Description` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Condition`)',
        'CREATE TABLE `AppSearch` (`Property` CHAR(72) NOT NULL, `Signature_` CHAR(72) NOT NULL PRIMARY KEY `Property`, `Signature_`)',
        'CREATE TABLE `Signature` (`Signature` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL LOCALIZABLE, `MinVersion` CHAR(20), `MaxVersion` CHAR(20), `MinSize` LONG, `MaxSize` LONG, `MinDate` LONG, `MaxDate` LONG, `Languages` CHAR(255) PRIMARY KEY `Signature`)',
        'CREATE TABLE `CompLocator` (`Signature_` CHAR(72) NOT NULL, `ComponentId` CHAR(38) NOT NULL, `Type` SHORT PRIMARY KEY `Signature_`)',
        'CREATE TABLE `RegLocator` (`Signature_` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL, `Name` CHAR(255), `Type` SHORT PRIMARY KEY `Signature_`)',
        'CREATE TABLE `IniLocator` (`Signature_` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL LOCALIZABLE, `Section` CHAR(96) NOT NULL, `Key` CHAR(128) NOT NULL, `Field` SHORT, `Type` SHORT PRIMARY KEY `Signature_`)',
        'CREATE TABLE `DrLocator` (`Signature_` CHAR(72) NOT NULL, `Parent` CHAR(72), `Path` CHAR(255), `Depth` SHORT PRIMARY KEY `Signature_`, `Parent`, `Path`)',
        'CREATE TABLE `Upgrade` (`UpgradeCode` CHAR(38) NOT NULL, `VersionMin` CHAR(20), `VersionMax` CHAR(20), `Language` CHAR(255), `Attributes` LONG NOT NULL, `Remove` CHAR(255), `ActionProperty` CHAR(72) NOT NULL PRIMARY KEY `UpgradeCode`, `VersionMin`, `VersionMax`, `Language`, `Attributes`)'
    )
    foreach ($sql in $tables) { Query-Msi $sql }
    foreach ($table in @('InstallExecuteSequence', 'AdminExecuteSequence')) {
        Query-Msi ('CREATE TABLE `{0}` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)' -f $table)
    }
    $upgrade = Stable-Guid "${identity}upgrade"
    $properties = @{
        ProductCode = (Stable-Guid "${identity}product/$Version"); ProductName = $productName; Manufacturer = 'Pagivault contributors';
        ProductVersion = $Version; ProductLanguage = '1033'; UpgradeCode = $upgrade;
        ALLUSERS = '2'; MSIINSTALLPERUSER = '1'; ARPNOMODIFY = '1'; SecureCustomProperties = 'PAGIVAULTOLD;PAGIVAULTNEW;PAGIVAULTOSBUILD'
    }
    foreach ($key in $properties.Keys) {
        Query-Msi ('INSERT INTO `Property` (`Property`,`Value`) VALUES ({0},{1})' -f (Text-Msi $key), (Text-Msi $properties[$key]))
    }
    Query-Msi "INSERT INTO Directory (Directory,DefaultDir) VALUES ('TARGETDIR','SourceDir')"
    Query-Msi "INSERT INTO Directory (Directory,Directory_Parent,DefaultDir) VALUES ('LocalAppDataFolder','TARGETDIR','.')"
    Query-Msi "INSERT INTO Directory (Directory,Directory_Parent,DefaultDir) VALUES ('UserPrograms','LocalAppDataFolder','Programs')"
    Query-Msi "INSERT INTO Directory (Directory,Directory_Parent,DefaultDir) VALUES ('INSTALLDIR','UserPrograms','$installFolder')"
    Query-Msi "INSERT INTO Directory (Directory,Directory_Parent,DefaultDir) VALUES ('ProgramMenuFolder','TARGETDIR','.')"
    Query-Msi "INSERT INTO Feature (Feature,Title,Level,Directory_,Attributes) VALUES ('Main','Pagivault',1,'INSTALLDIR',0)"
    $seq = 0
    foreach ($entry in $entries) {
        $seq++
        $id = Stable-Guid "${identity}component/$($entry.Component)"
        Query-Msi "INSERT INTO Component (Component,ComponentId,Directory_,Attributes,KeyPath) VALUES ('$($entry.Component)','$id','INSTALLDIR',$componentAttributes,'$($entry.Key)')"
        Query-Msi "INSERT INTO FeatureComponents (Feature_,Component_) VALUES ('Main','$($entry.Component)')"
        $size = (Get-Item -LiteralPath (Join-Path $payload $entry.Name)).Length
        $fileName = if ($entry.Name -ceq $entry.Short) { $entry.Name } else { "$($entry.Short)|$($entry.Name)" }
        if ($entry.Component -notin 'Desktop','Console') {
            Query-Msi "INSERT INTO File (File,Component_,FileName,FileSize,Attributes,Sequence) VALUES ('$($entry.Key)','$($entry.Component)','$fileName',$size,16384,$seq)"
        } else {
            Query-Msi "INSERT INTO File (File,Component_,FileName,FileSize,Version,Attributes,Sequence) VALUES ('$($entry.Key)','$($entry.Component)','$fileName',$size,'$Version.0',16384,$seq)"
        }
    }
    $shortcut = Stable-Guid "${identity}component/Shortcut"
    $shortcutAttributes = $componentAttributes + 4
    Query-Msi "INSERT INTO Component (Component,ComponentId,Directory_,Attributes,KeyPath) VALUES ('StartMenuLink','$shortcut','ProgramMenuFolder',$shortcutAttributes,'InstallLocation')"
    Query-Msi "INSERT INTO FeatureComponents (Feature_,Component_) VALUES ('Main','StartMenuLink')"
    Query-Msi ('INSERT INTO `Registry` (`Registry`,`Root`,`Key`,`Name`,`Value`,`Component_`) VALUES (''InstallLocation'',1,{0},''InstallLocation'',''[INSTALLDIR]'',''StartMenuLink'')' -f (Text-Msi $registryKey))
    Query-Msi ('INSERT INTO `Shortcut` (`Shortcut`,`Directory_`,`Name`,`Component_`,`Target`,`Description`,`WkDir`) VALUES (''StartMenu'',''ProgramMenuFolder'',{0},''StartMenuLink'',''[#DesktopExe]'',''Pagivault PDF workbench'',''INSTALLDIR'')' -f (Text-Msi $shortcutName))
    Query-Msi "INSERT INTO Media (DiskId,LastSequence,Cabinet) VALUES (1,$seq,'#Pagivault.cab')"
    Query-Msi ('INSERT INTO `RegLocator` (`Signature_`,`Root`,`Key`,`Name`,`Type`) VALUES (''WindowsBuild'',2,''SOFTWARE\Microsoft\Windows NT\CurrentVersion'',''CurrentBuildNumber'',{0})' -f $registryLocator)
    Query-Msi "INSERT INTO AppSearch (Property,Signature_) VALUES ('PAGIVAULTOSBUILD','WindowsBuild')"
    Query-Msi "INSERT INTO LaunchCondition (Condition,Description) VALUES ('Installed OR ($osCheck)','Pagivault requires $osRequirement.')"
    Query-Msi "INSERT INTO LaunchCondition (Condition,Description) VALUES ('Installed OR NOT PAGIVAULTNEW','A newer version of Pagivault is already installed.')"
    Query-Msi "INSERT INTO Upgrade (UpgradeCode,VersionMax,Attributes,ActionProperty) VALUES ('$upgrade','$Version',1,'PAGIVAULTOLD')"
    Query-Msi "INSERT INTO Upgrade (UpgradeCode,VersionMin,Attributes,ActionProperty) VALUES ('$upgrade','$Version',2,'PAGIVAULTNEW')"
    $execute = [ordered]@{
        FindRelatedProducts=25; AppSearch=50; LaunchConditions=100; CostInitialize=800; FileCost=900; CostFinalize=1000;
        InstallValidate=1400; InstallInitialize=1500; RemoveExistingProducts=1550; ProcessComponents=1600;
        UnpublishFeatures=1800; RemoveRegistryValues=2600; RemoveShortcuts=3200; RemoveFiles=3500;
        InstallFiles=4000; CreateShortcuts=4500; WriteRegistryValues=5000; RegisterUser=6000;
        RegisterProduct=6100; PublishFeatures=6300; PublishProduct=6400; InstallFinalize=6600
    }
    foreach ($key in $execute.Keys) {
        Query-Msi "INSERT INTO InstallExecuteSequence (Action,Sequence) VALUES ('$key',$($execute[$key]))"
    }
    $admin = [ordered]@{
        CostInitialize=800; FileCost=900; CostFinalize=1000; InstallValidate=1400; InstallInitialize=1500;
        InstallAdminPackage=3900; InstallFiles=4000; InstallFinalize=6600
    }
    foreach ($key in $admin.Keys) {
        Query-Msi "INSERT INTO AdminExecuteSequence (Action,Sequence) VALUES ('$key',$($admin[$key]))"
    }
    $stream = [PagivaultMsi]::MsiCreateRecord(2)
    if (!$stream) { throw 'Could not create the MSI cabinet record.' }
    try {
        Assert-Msi ([PagivaultMsi]::MsiRecordSetString($stream, 1, 'Pagivault.cab')) 'name the cabinet stream'
        Assert-Msi ([PagivaultMsi]::MsiRecordSetStream($stream, 2, $cabinet)) 'load cabinet data'
        Query-Msi 'INSERT INTO `_Streams` (`Name`,`Data`) VALUES (?,?)' $stream
    } finally { [PagivaultMsi]::MsiCloseHandle($stream) | Out-Null }
    [uint32]$summary = 0
    Assert-Msi ([PagivaultMsi]::MsiGetSummaryInformation($database, $null, 20, [ref]$summary)) 'open summary information'
    try {
        $metadata = @{ 2='Pagivault'; 3="Pagivault Windows $Architecture"; 4='Pagivault contributors'; 7="$platform;1033";
            9=([guid]::NewGuid().ToString('B').ToUpperInvariant()); 14=500; 15=10; 19=2 }
        foreach ($id in $metadata.Keys) {
            if ($metadata[$id] -is [int]) {
                Assert-Msi ([PagivaultMsi]::MsiSummaryInfoSetProperty($summary, $id, 3, $metadata[$id], [IntPtr]::Zero, $null)) "write summary $id"
            } else {
                Assert-Msi ([PagivaultMsi]::MsiSummaryInfoSetProperty($summary, $id, 30, 0, [IntPtr]::Zero, $metadata[$id])) "write summary $id"
            }
        }
        Assert-Msi ([PagivaultMsi]::MsiSummaryInfoPersist($summary)) 'persist summary information'
    } finally { [PagivaultMsi]::MsiCloseHandle($summary) | Out-Null }
    Assert-Msi ([PagivaultMsi]::MsiDatabaseCommit($database)) 'commit database'
} finally { [PagivaultMsi]::MsiCloseHandle($database) | Out-Null }
Copy-Item -LiteralPath $temporary -Destination $package -Force
$checksum = Get-FileHash -LiteralPath $package -Algorithm SHA256
[IO.File]::WriteAllText("$package.sha256", $checksum.Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($package) + "`n",
    [Text.Encoding]::ASCII)
$checksum
