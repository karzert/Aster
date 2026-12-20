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
    if(!(Test-Path .tools/wix/wix.exe)){
        dotnet tool install wix --version 5.0.2 --tool-path .tools/wix
        Assert-Step WiX
    }
    if(!(Test-Path .tools/wixext5/WixToolset.UI.wixext.dll)){
        Invoke-WebRequest https://api.nuget.org/v3-flatcontainer/wixtoolset.ui.wixext/5.0.2/wixtoolset.ui.wixext.5.0.2.nupkg -OutFile .tools/wixui.nupkg
        if((Get-FileHash .tools/wixui.nupkg).Hash -ne '5EF2C707614B9F70B6BBADD2D4ABCB4124EFEE215E9B16BFBC80113079A604C7'){throw 'WiX UI hash mismatch'}
        tar -xf .tools/wixui.nupkg -C .tools wixext5
        Assert-Step Extension
    }
    .\.tools\wix\wix.exe build -ext .tools/wixext5/WixToolset.UI.wixext.dll -culture zh-CN Packaging/Aster.wxs -arch x64 -pdbtype none -out dist/Aster-x64.msi
    Assert-Step MSI
    if((Get-Item dist/Aster-x64.msi).Length -lt 10000000){throw 'Incomplete MSI'}
    [IO.Compression.ZipFile]::CreateFromDirectory((Resolve-Path dist/Aster).Path, "$PWD\dist\Aster-win-x64.zip", 'Optimal', $true)
}
if($Test){
    dotnet build Tests -c Release
    Assert-Step Tests
    dotnet Tests/bin/Release/net10.0/Tests.dll --updates
    Assert-Step Updates
    if(Test-Path .tools/python){$env:PYTHONPATH="$PWD\.tools\python"}
    python Tests/loopback.py
    Assert-Step Loopback
}
