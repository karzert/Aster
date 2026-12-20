#Requires -Version 7.4
param([switch]$Initialize)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$keyPath = Join-Path $env:LOCALAPPDATA 'AsterPublisher\update-key.dpapi'
$public = Join-Path $root 'Aster\UpdateKey.txt'
$key = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
$scope = [System.Security.Cryptography.DataProtectionScope]::CurrentUser
try {
    if ($Initialize) {
        if ((Test-Path $keyPath) -or (Test-Path $public)) { throw 'Existing key. Never replace a published key.' }
        $bytes = $key.ExportPkcs8PrivateKey()
        $wrapped = [System.Security.Cryptography.ProtectedData]::Protect($bytes, $null, $scope)
        [IO.Directory]::CreateDirectory((Split-Path $keyPath)) | Out-Null
        $output = [IO.File]::Open($keyPath, 'CreateNew', 'Write')
        try { $output.Write($wrapped, 0, $wrapped.Length) } finally { $output.Dispose() }
        [IO.File]::WriteAllText($public, [Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()))
        return
    }
    $bytes = [System.Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyPath), $null, $scope)
    $read = 0
    $key.ImportPkcs8PrivateKey($bytes, [ref]$read)
    if ([Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()) -cne [IO.File]::ReadAllText($public).Trim()) { throw 'Wrong publisher key' }
    $version = ([xml](Get-Content "$root\Aster\Aster.csproj" -Raw)).Project.PropertyGroup.Version
    if ($version -cnotmatch '^\d+\.\d+\.\d+(-preview\.[1-9]\d*)?$') { throw 'Unexpected version' }
    $msi = "$root\dist\Aster-x64.msi"
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $installer.OpenDatabase($msi, 0)
    function Read-MsiProperty([string]$name) {
        $view = $database.OpenView("SELECT Value FROM Property WHERE Property='$name'")
        $view.Execute()
        $view.Fetch().StringData(1)
    }
    if ((Read-MsiProperty ProductVersion) -ne $version.Split('-')[0] -or
        (Read-MsiProperty UpgradeCode) -ne '{3521A340-9799-4C7F-8204-775F98AF9EB1}' -or
        (Read-MsiProperty ProductName) -ne 'Aster') { throw 'Wrong MSI identity' }
    $digest = (Get-FileHash $msi -Algorithm SHA256).Hash.ToLowerInvariant()
    $payload = [Text.Encoding]::UTF8.GetBytes("karzert/Aster v$version Aster-x64.msi $digest")
    $signature = $key.SignData($payload, [Security.Cryptography.HashAlgorithmName]::SHA256)
    if (!$key.VerifyData($payload, $signature, [Security.Cryptography.HashAlgorithmName]::SHA256)) { throw 'Invalid signature' }
    [IO.File]::WriteAllBytes("$msi.sig", $signature)
    "Signed v$version ($digest)"
} finally {
    if ($bytes) { [Array]::Clear($bytes, 0, $bytes.Length) }
    $key.Dispose()
}
