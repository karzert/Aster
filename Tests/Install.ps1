$ErrorActionPreference='Stop'
$dist = (Resolve-Path "$PSScriptRoot/../dist").Path
$msi = Join-Path $dist 'Aster-x64.msi'
$source = Join-Path $dist 'Aster'
$installed = Join-Path $env:LOCALAPPDATA 'Programs\Aster'
$shortcut = Join-Path ([Environment]::GetFolderPath("Programs")) 'Aster.lnk'
$reg = 'HKCU:\Software\Aster'
$installer = New-Object -ComObject WindowsInstaller.Installer
$existing = $installer.RelatedProducts('{3521A340-9799-4C7F-8204-775F98AF9EB1}')
if ($existing.Count -gt 0 -or (Test-Path $installed) -or (Test-Path $shortcut) -or (Test-Path $reg)) { throw '发现现有安装，跳过测试。' }
function Invoke-TestInstaller([string]$mode){
    $log = Join-Path $PSScriptRoot "..\.tools\msi-$mode.log"
    $p = Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -WindowStyle Hidden -ArgumentList "/$mode ""$msi"" /qn /norestart /L*v ""$log""" -Wait -PassThru
    if($p.ExitCode -ne 0){throw "MSI exit code $($p.ExitCode) ($mode)"}
}
Invoke-TestInstaller 'i'
try {
    $files=Get-ChildItem $source -Recurse -File
    foreach($file in $files){
        $dest = Join-Path $installed ([IO.Path]::GetRelativePath($source,$file.FullName))
        if((Get-FileHash -LiteralPath $dest).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash){throw "Mismatch $dest"}
    }
    if(!(Test-Path $shortcut)){throw 'Missing shortcut'}
    "PASS $($files.Count) installed files, SHA256 and Start Menu shortcut"
}
finally { Invoke-TestInstaller 'x' }
if((Test-Path "$installed\Aster.exe") -or (Test-Path $shortcut)){throw 'Uninstall incomplete'}
'PASS uninstall'
