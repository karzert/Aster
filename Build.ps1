param([switch]$Installer,[switch]$Test)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
if(Test-Path .tools/sdk10/dotnet.exe) {
    $env:DOTNET_ROOT="$PWD\.tools\sdk10"
    $env:Path="$env:DOTNET_ROOT;$env:Path"
    $env:DOTNET_CLI_HOME="$PWD\.tools"
    $env:NUGET_PACKAGES="$PWD\.tools\packages"
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
function Assert-Step([string]$name){
    if($LASTEXITCODE -ne 0){throw "$name failed ($LASTEXITCODE)"}
}
if ($Installer -and (Test-Path dist/Aster) -and (Get-ChildItem -Force dist/Aster | Select-Object -First 1)) {
    throw 'Use a fresh checkout or move the previous dist/Aster aside before packaging.'
}
dotnet restore Aster --locked-mode
Assert-Step Restore
dotnet publish Aster --no-restore -c Release -p:Platform=x64 -p:DebugType=None -o dist/Aster
Assert-Step Publish
foreach($file in 'App.xbf','MainWindow.xbf','Aster.pri','Aster.exe','Assets/app.ico','NOTICE.txt','OpenConsole.exe'){
    if(!(Test-Path "dist/Aster/$file")){throw "Missing $file"}
}
if($Installer){
    $compiler = @('.tools/inno7/ISCC.exe', "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 7\ISCC.exe",
        ("{0}\Inno Setup 7\ISCC.exe" -f [Environment]::GetFolderPath('ProgramFilesX86'))) |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (!$compiler) { $compiler = (Get-Command ISCC.exe).Source }
    $version = ([xml](Get-Content Aster/Aster.csproj -Raw)).Project.PropertyGroup.Version
    $payload = (Resolve-Path dist/Aster).Path
    Get-ChildItem -LiteralPath $payload -Recurse -File | ForEach-Object {
        [IO.Path]::GetRelativePath($payload, $_.FullName)
    } | Set-Content -Encoding utf8BOM dist/upgrade-files.txt
    & $compiler /Q "/DAppVersion=$version" "/DNumericVersion=$($version.Split('-')[0]).0" Packaging/Aster.iss
    Assert-Step ISCC
    Remove-Item -LiteralPath dist/upgrade-files.txt
    if ((Get-Item dist/Aster-Setup-x64.exe).VersionInfo.ProductVersion.Trim() -cne $version) { throw 'Incorrect installer version' }
    [IO.Compression.ZipFile]::CreateFromDirectory((Resolve-Path dist/Aster).Path, "$PWD\dist\Aster-win-x64.zip", 'Optimal', $true)
}
if($Test){
    dotnet build Tests -c Release
    Assert-Step Tests
    dotnet Tests/bin/Release/net10.0/Tests.dll --updates
    Assert-Step Updates
    dotnet Tests/bin/Release/net10.0/Tests.dll --zmodem
    Assert-Step Zmodem
    if(Test-Path .tools/python){$env:PYTHONPATH="$PWD\.tools\python"}
    python Tests/loopback.py
    Assert-Step Loopback
}
