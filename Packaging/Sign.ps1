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
    $installer = "$root\dist\Aster-Setup-x64.exe"
    $info = (Get-Item -LiteralPath $installer).VersionInfo
    if ($info.ProductName.Trim() -cne 'Aster' -or $info.ProductVersion.Trim() -cne $version) {
        throw 'Wrong installer identity or version'
    }
    $digest = (Get-FileHash $installer -Algorithm SHA256).Hash.ToLowerInvariant()
    $payload = [Text.Encoding]::UTF8.GetBytes("karzert/Aster v$version Aster-Setup-x64.exe $digest")
    $signature = $key.SignData($payload, [Security.Cryptography.HashAlgorithmName]::SHA256)
    if (!$key.VerifyData($payload, $signature, [Security.Cryptography.HashAlgorithmName]::SHA256)) { throw 'Invalid signature' }
    [IO.File]::WriteAllBytes("$installer.sig", $signature)
    "Signed v$version ($digest)"
} finally {
    if ($bytes) { [Array]::Clear($bytes, 0, $bytes.Length) }
    $key.Dispose()
}
