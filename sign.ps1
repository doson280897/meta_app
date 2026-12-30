<#
Signs a version, so that Tooliko installs it as an update. Run it after GitHub has published the release:

  pwsh sign.ps1             signs the version that is in App\Tooliko.csproj and adds the signatures to its release
  pwsh sign.ps1 -NewKey     makes the key of this PC, once. Put the line it prints into Core\UpdateSignature.cs
  pwsh sign.ps1 -Exe FILE   signs a file on this PC, for trying out updates

The key is in the key store of Windows and can't be copied out of it. Another PC gets a key of its own.
#>
param([switch]$NewKey, [string]$Exe)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
# The app was called Meta App until 0.2.18, and the name of a key can't be changed.
$name = 'Meta App updates'

if ($NewKey) {
    if (-not [Security.Cryptography.CngKey]::Exists($name)) {
        $how = [Security.Cryptography.CngKeyCreationParameters]::new()
        $how.ExportPolicy = [Security.Cryptography.CngExportPolicies]::None
        [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, $name, $how).Dispose()
    }
    $key = [Security.Cryptography.CngKey]::Open($name)
    # The first 8 bytes only say what kind of key it is.
    $public = $key.Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)[8..71]
    $key.Dispose()
    'Add this line to the keys in Core\UpdateSignature.cs:'
    "        `"$([Convert]::ToBase64String($public))`","
    return
}

if (-not [Security.Cryptography.CngKey]::Exists($name)) { throw 'This PC has no key yet. Make one with: pwsh sign.ps1 -NewKey' }

function Save-Signature([string]$version, [long]$size, [string]$sha256, [string]$to, [string]$app, [string]$exeName) {
    $signer = [Security.Cryptography.ECDsaCng]::new([Security.Cryptography.CngKey]::Open($name))
    # The same text as in Core\UpdateSignature.cs.
    $text = "$app $version`n$exeName $size bytes`nsha256 $($sha256.ToLower())`n"
    $signed = $signer.SignData([Text.Encoding]::UTF8.GetBytes($text), [Security.Cryptography.HashAlgorithmName]::SHA256)
    [IO.File]::WriteAllText($to, [Convert]::ToBase64String($signed))
    $signer.Dispose()
    $to
}

# MetaApp.sig is for versions from before the app got its new name. They look for the same file as MetaApp.exe.
function Save-Signatures([string]$version, [long]$size, [string]$sha256, [string]$folder) {
    Save-Signature $version $size $sha256 (Join-Path $folder 'Tooliko.sig') 'Tooliko' 'Tooliko.exe'
    Save-Signature $version $size $sha256 (Join-Path $folder 'MetaApp.sig') 'Meta App' 'MetaApp.exe'
}

if ($Exe) {
    $file = Get-Item $Exe
    $made = Save-Signatures $file.VersionInfo.ProductVersion $file.Length (Get-FileHash $file -Algorithm SHA256).Hash $file.DirectoryName
    "Signed: $($made -join ', ')"
    return
}

function Read-Answer([scriptblock]$command, [string]$problem) {
    $answer = & $command
    if ($LASTEXITCODE) { throw $problem }
    $answer
}
$version = "$(([xml](Get-Content App\Tooliko.csproj -Raw)).Project.PropertyGroup.Version)".Trim()
$tag = "v$version"
Read-Answer { git fetch --quiet --tags origin } "GitHub can't be reached" | Out-Null
$commit = Read-Answer { git rev-list -n 1 $tag } "There is no release $tag yet"

# Signs only what GitHub built from code that is on this PC, not just any file that somebody put there.
git merge-base --is-ancestor $commit HEAD
if ($LASTEXITCODE) { throw "The code of $tag isn't on this PC. Get it with git pull, and look at what changed before you sign." }
$run = Read-Answer { gh run list --commit $commit --workflow Release --event push --json databaseId,conclusion } "The builds can't be read" | ConvertFrom-Json | Where-Object conclusion -eq 'success' | Select-Object -First 1
if (-not $run) { throw "GitHub hasn't finished building $tag" }
$line = Read-Answer { gh run view $run.databaseId --log } "The log of the build can't be read" | Select-String "Tooliko\.exe: version $([regex]::Escape($version)), (\d+) bytes, sha256 ([0-9a-f]{64})" | Select-Object -First 1
if (-not $line) { throw 'The log of the build has no checksum' }
$size, $sha256 = $line.Matches[0].Groups[1, 2].Value
$assets = (Read-Answer { gh release view $tag --json assets } "The release can't be read" | ConvertFrom-Json).assets
$wrong = 'Tooliko.exe', 'MetaApp.exe' | Where-Object { $file = $assets | Where-Object name -eq $_; $file.digest -ne "sha256:$sha256" -or $file.size -ne $size }
if ($wrong) { throw "The file in the release isn't the one that GitHub built. Don't sign it, and check who has access to the account." }

$made = Save-Signatures $version $size $sha256 ([IO.Path]::GetTempPath())
Read-Answer { gh release upload $tag $made --clobber } "The signatures couldn't be added" | Out-Null
Remove-Item $made
"Signed $tag ($size bytes, sha256 $sha256). Tooliko now offers it as an update."
