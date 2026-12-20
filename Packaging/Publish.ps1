#Requires -Version 7.4
param([Parameter(Mandatory)][string]$Notes, [switch]$Stable)
$ErrorActionPreference = 'Stop'
$notesPath = (Resolve-Path -LiteralPath $Notes).Path
Set-Location (Split-Path $PSScriptRoot)
$gh = if (Test-Path .tools/gh/bin/gh.exe) { (Resolve-Path .tools/gh/bin/gh.exe).Path } else { (Get-Command gh).Source }
$repo = 'karzert/Aster'
if ((& $gh api user --jq .login) -cne 'karzert') { throw 'Check GitHub account.' }
$dirty = git status --porcelain
if ($LASTEXITCODE -or $dirty) { throw 'Commit the tested source before publishing.' }
$commit = git rev-parse HEAD
if ($LASTEXITCODE -or !$commit -or (& $gh api "repos/$repo/commits/main" --jq .sha) -ne $commit) {
    throw 'Push the tested commit to main before publishing.'
}
$version = ([xml](Get-Content Aster/Aster.csproj -Raw)).Project.PropertyGroup.Version
if ($Stable.IsPresent -ne ($version -notmatch '-preview\.')) { throw 'Stable releases require a stable version and -Stable.' }
$tag = "v$version"
if ((Get-Item dist/Aster/Aster.exe).VersionInfo.ProductVersion.Split('+')[0] -ne $version) { throw 'Unexpected application version' }
$latest = & $gh api "repos/$repo/releases?per_page=100" --jq '.[] | select(.draft == false) | .tag_name'
if ($LASTEXITCODE) { throw 'Cannot check existing tags.' }
foreach ($old in $latest) {
    if ($old -match '^v(\d+\.\d+\.\d+)' -and [version]$Matches[1] -ge [version]$version.Split('-')[0]) {
        throw "Release version must be higher than $old"
    }
}
& "$PSScriptRoot/Sign.ps1"
$files = 'Aster-Setup-x64.exe','Aster-Setup-x64.exe.sig','Aster-win-x64.zip'
$digests = foreach ($file in $files) { "$((Get-FileHash -LiteralPath "dist/$file").Hash.ToLowerInvariant())  $file" }
$digests | Set-Content -Encoding ascii dist/SHA256SUMS.txt
$assets = @($files + 'SHA256SUMS.txt' | ForEach-Object { "dist/$_" })
$options = if ($Stable) { @('--latest') } else { @('--prerelease','--latest=false') }
& $gh release create $tag --repo $repo --target $commit --title "Aster $version" --notes-file $notesPath @options @assets
if ($LASTEXITCODE) { throw 'Release incomplete. Inspect GitHub before retrying.' }
& $gh release view $tag --repo $repo --json url,isDraft,isPrerelease,assets --jq '{url,isDraft,isPrerelease,assets:[.assets[].name]}'
if ($LASTEXITCODE) { throw 'Verify the new release manually.' }
