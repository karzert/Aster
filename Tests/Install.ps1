#Requires -Version 7.4
param([string]$Parent = $env:TEMP, [string]$PreviousInstaller)
$ErrorActionPreference = 'Stop'
$dist = (Resolve-Path "$PSScriptRoot/../dist").Path
$setup = Join-Path $dist 'Aster-Setup-x64.exe'
$source = Join-Path $dist 'Aster'
$version = (Get-Item "$source\Aster.exe").VersionInfo.ProductVersion.Split('+')[0]
$target = Join-Path (Resolve-Path -LiteralPath $Parent).Path "Aster 测试 $([guid]::NewGuid().ToString('N'))"
$start = Join-Path ([Environment]::GetFolderPath('Programs')) 'Aster.lnk'
$desktop = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Aster.lnk'
$reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\karzert.Aster_is1'
foreach ($path in $reg,'HKCU:\Software\Aster',$start,$desktop,$target) {
    if (Test-Path -LiteralPath $path) { throw "Existing installation or shortcut. Skipping test ($path)" }
}
if (Get-Process Aster -ErrorAction SilentlyContinue) { throw 'Close Aster before testing' }
if (!$PreviousInstaller) { $PreviousInstaller = $setup }
$previous = (Get-Item -LiteralPath $PreviousInstaller).VersionInfo.ProductVersion.Trim()
$drive = [IO.Path]::GetPathRoot($target)
$logDir = Join-Path $PSScriptRoot "../.tools/logs/$([IO.Path]::GetFileName($target))"
New-Item -ItemType Directory -Path $logDir | Out-Null

function Assert-X64([string]$File) {
    $pe = [IO.BinaryReader]::new([IO.File]::OpenRead($File))
    try {
        $pe.BaseStream.Position = 60
        $pe.BaseStream.Position = $pe.ReadInt32()
        if ($pe.ReadUInt32() -ne 0x4550 -or $pe.ReadUInt16() -ne 0x8664) { throw "Not x64 PE $File" }
    } finally { $pe.Dispose() }
}
function Invoke-Wizard([string]$File, [string]$Step, [string]$Options = '') {
    Assert-X64 $File
    $log = Join-Path $logDir "$Step.log"
    $arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=""$log"" $Options"
    $process = Start-Process -FilePath $File -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "$Step exit $($process.ExitCode). See $log" }
    if (Select-String -LiteralPath $log -Pattern 'msiexec|Config\.Msi|\.msi\b') { throw "Unexpected MSI activity in $log" }
    "PASS $drive $Step x64, exit 0"
}
function Assert-Registration([string]$Expected) {
    $record = Get-ItemProperty -LiteralPath $reg
    if ($record.InstallLocation.TrimEnd('\') -ne $target -or $record.DisplayVersion -ne $Expected) {
        throw 'Wrong installation directory or version'
    }
    if ((Get-Item "$target\Aster.exe").VersionInfo.ProductVersion.Split('+')[0] -ne $Expected) { throw 'Wrong application version' }
    $shell = New-Object -ComObject WScript.Shell
    foreach ($link in $start,$desktop) {
        if (!(Test-Path -LiteralPath $link) -or $shell.CreateShortcut($link).TargetPath -ne "$target\Aster.exe") {
            throw "Incorrect shortcut $link"
        }
    }
    "PASS $drive $Expected HKCU, correct directory and shortcuts"
}

$uninstall = "$target\unins000.exe"
$marker = "$target\keep.txt"
try {
    Invoke-Wizard $PreviousInstaller 'install' "/DIR=""$target"" /TASKS=desktopicon"
    Assert-Registration $previous
    Set-Content -LiteralPath $marker 'keep'
    if ($previous -ne $version) {
        # Block an upgrade after the installer starts preserving files, then verify the old payload.
        $oldFiles = Get-ChildItem -LiteralPath $target -File -Recurse |
            Where-Object Name -notlike 'unins*' | Get-FileHash
        $log = Join-Path $logDir 'locked.log'
        $locked = [IO.File]::Open("$target\Microsoft.ui.xaml.dll", 'Open', 'Read', 'None')
        try {
            $arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=""$log"""
            $process = Start-Process -FilePath $setup -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
        } finally { $locked.Dispose() }
        if ($process.ExitCode -eq 0 -or
            !(Select-String -LiteralPath $log -SimpleMatch 'Upgrade blocked:') -or
            !(Select-String -LiteralPath $log -SimpleMatch 'Restoring previous Aster files')) {
            throw "Expected rollback on file in use. See $log"
        }
        Assert-Registration $previous
        foreach ($file in $oldFiles) {
            if ((Get-FileHash -LiteralPath $file.Path).Hash -ne $file.Hash) { throw "Rollback mismatch $($file.Path)" }
        }
        if (Test-Path -LiteralPath "$target\.aster-rollback") { throw 'Rollback folder not cleaned up' }
        "PASS $drive blocked upgrade (exit $($process.ExitCode)) restored $($oldFiles.Count) files including marker"
    }
    Invoke-Wizard $setup 'upgrade'
    Assert-Registration $version
    $files = Get-ChildItem $source -File -Recurse
    foreach ($file in $files) {
        $dest = Join-Path $target ([IO.Path]::GetRelativePath($source, $file.FullName))
        if ((Get-FileHash -LiteralPath $dest).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
            throw "Installed file mismatch $dest"
        }
    }
    "PASS $drive $($files.Count) installed file hashes"
} finally {
    if ((Test-Path -LiteralPath $uninstall) -and (Get-ItemPropertyValue $reg InstallLocation).TrimEnd('\') -eq $target) {
        Invoke-Wizard $uninstall 'uninstall'
    }
}
foreach ($path in $reg,$desktop,$start) {
    if (Test-Path -LiteralPath $path) { throw "Incomplete uninstall $path" }
}
if ((Get-Content -LiteralPath $marker) -ne 'keep') { throw 'Unrelated file was modified' }
Remove-Item -LiteralPath $marker
[IO.Directory]::Delete($target, $false)
"PASS $drive no registered installation, shortcuts or program files left, unrelated file preserved"
