<#
Signs a version, so that Meta App installs it as an update. Run it after GitHub has published the release:

  pwsh sign.ps1             signs the version that is in App\MetaApp.csproj and adds MetaApp.sig to its release
  pwsh sign.ps1 -NewKey     makes the key of this PC, once. Put the line it prints into Core\UpdateSignature.cs
  pwsh sign.ps1 -Exe FILE   signs a file on this PC, for trying out updates

The key is in the key store of Windows and can't be copied out of it. Another PC gets a key of its own.
#>
param([switch]$NewKey, [string]$Exe)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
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

function Save-Signature([string]$version, [long]$size, [string]$sha256, [string]$to) {
    $signer = [Security.Cryptography.ECDsaCng]::new([Security.Cryptography.CngKey]::Open($name))
    # The same text as in Core\UpdateSignature.cs.
    $text = "Meta App $version`nMetaApp.exe $size bytes`nsha256 $($sha256.ToLower())`n"
    $signed = $signer.SignData([Text.Encoding]::UTF8.GetBytes($text), [Security.Cryptography.HashAlgorithmName]::SHA256)
    [IO.File]::WriteAllText($to, [Convert]::ToBase64String($signed))
    $signer.Dispose()
}

if ($Exe) {
    $file = Get-Item $Exe
    $to = [IO.Path]::ChangeExtension($file.FullName, '.sig')
    Save-Signature $file.VersionInfo.ProductVersion $file.Length (Get-FileHash $file -Algorithm SHA256).Hash $to
    "Signed: $to"
    return
}

function Read-Answer([scriptblock]$command, [string]$problem) {
    $answer = & $command
    if ($LASTEXITCODE) { throw $problem }
    $answer
}
$version = "$(([xml](Get-Content App\MetaApp.csproj -Raw)).Project.PropertyGroup.Version)".Trim()
$tag = "v$version"
Read-Answer { git fetch --quiet --tags origin } "GitHub can't be reached" | Out-Null
$commit = Read-Answer { git rev-list -n 1 $tag } "There is no release $tag yet"

# Signs only what GitHub built from code that is on this PC, not just any file that somebody put there.
git merge-base --is-ancestor $commit HEAD
if ($LASTEXITCODE) { throw "The code of $tag isn't on this PC. Get it with git pull, and look at what changed before you sign." }
$run = Read-Answer { gh run list --commit $commit --workflow Release --event push --json databaseId,conclusion } "The builds can't be read" | ConvertFrom-Json | Where-Object conclusion -eq 'success' | Select-Object -First 1
if (-not $run) { throw "GitHub hasn't finished building $tag" }
$line = Read-Answer { gh run view $run.databaseId --log } "The log of the build can't be read" | Select-String "MetaApp\.exe: version $([regex]::Escape($version)), (\d+) bytes, sha256 ([0-9a-f]{64})" | Select-Object -First 1
if (-not $line) { throw 'The log of the build has no checksum' }
$size, $sha256 = $line.Matches[0].Groups[1, 2].Value
$file = (Read-Answer { gh release view $tag --json assets } "The release can't be read" | ConvertFrom-Json).assets | Where-Object name -eq 'MetaApp.exe'
if ($file.digest -ne "sha256:$sha256" -or $file.size -ne $size) { throw "The file in the release isn't the one that GitHub built. Don't sign it, and check who has access to the account." }

$to = Join-Path ([IO.Path]::GetTempPath()) 'MetaApp.sig'
Save-Signature $version $size $sha256 $to
Read-Answer { gh release upload $tag $to --clobber } "The signature couldn't be added" | Out-Null
Remove-Item $to
"Signed $tag ($size bytes, sha256 $sha256). Meta App now offers it as an update."
