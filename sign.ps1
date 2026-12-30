<#
Signs what was published, so that Tooliko uses it. Run it after GitHub has finished the workflow "Release":

  pwsh sign.ps1             signs the list of tools and the version that is in App\Tooliko.csproj, as far as they are new
  pwsh sign.ps1 -NewKey     makes the key of this PC, once. Put the line it prints into Core\UpdateSignature.cs
  pwsh sign.ps1 -Exe FILE   signs a file on this PC, for trying out updates
  pwsh sign.ps1 -List FILE  signs a tools.json on this PC in the same way, as tools.list beside it

The key is in the key store of Windows and can't be copied out of it. Another PC gets a key of its own.
#>
param([switch]$NewKey, [string]$Exe, [string]$List)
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

function Save-Signature([string]$version, [long]$size, [string]$sha256, [string]$folder) {
    $signer = [Security.Cryptography.ECDsaCng]::new([Security.Cryptography.CngKey]::Open($name))
    # The same text as in Core\UpdateSignature.cs.
    $text = "Tooliko $version`nTooliko.exe $size bytes`nsha256 $($sha256.ToLower())`n"
    $signed = $signer.SignData([Text.Encoding]::UTF8.GetBytes($text), [Security.Cryptography.HashAlgorithmName]::SHA256)
    $signer.Dispose()
    $to = Join-Path $folder 'Tooliko.sig'
    [IO.File]::WriteAllText($to, [Convert]::ToBase64String($signed))
    $to
}

if ($Exe) {
    $file = Get-Item $Exe
    "Signed: $(Save-Signature $file.VersionInfo.ProductVersion $file.Length (Get-FileHash $file -Algorithm SHA256).Hash $file.DirectoryName)"
    return
}

# The first line of tools.list is the signature. The same text as in Core\ToolList.cs is signed.
function Save-List([string]$json, [string]$to) {
    $bytes = [IO.File]::ReadAllBytes($json)
    $signer = [Security.Cryptography.ECDsaCng]::new([Security.Cryptography.CngKey]::Open($name))
    $signed = $signer.SignData([byte[]]([Text.Encoding]::ASCII.GetBytes("Tooliko tools`n") + $bytes), [Security.Cryptography.HashAlgorithmName]::SHA256)
    $signer.Dispose()
    [IO.File]::WriteAllBytes($to, [byte[]]([Text.Encoding]::ASCII.GetBytes([Convert]::ToBase64String($signed) + "`n") + $bytes))
}

if ($List) {
    $file = Get-Item $List
    $to = Join-Path $file.DirectoryName 'tools.list'
    Save-List $file.FullName $to
    "Signed: $to"
    return
}

function Read-Answer([scriptblock]$command, [string]$problem) {
    $answer = & $command
    if ($LASTEXITCODE) { throw $problem }
    $answer
}
$temp = Join-Path ([IO.Path]::GetTempPath()) "tooliko-$([guid]::NewGuid())"
New-Item $temp -ItemType Directory | Out-Null

# Signs only what GitHub built from code that is on this PC, not just any file that somebody put there.
function Assert-Here([string]$commit, [string]$what) {
    git merge-base --is-ancestor $commit HEAD
    if ($LASTEXITCODE) { throw "The code of $what isn't on this PC. Get it with git pull, and look at what changed before you sign." }
}
Read-Answer { git fetch --quiet --tags --force origin } "GitHub can't be reached" | Out-Null

# ---- The tools. They come first, because a new version of the app may need them. Their list is in the newest release of the app.
$release = Read-Answer { gh release view --json tagName,assets } "The newest release can't be read" | ConvertFrom-Json
$place = $release.tagName
if ($release.assets.name -contains 'tools.json') {
    Read-Answer { gh release download $place --pattern tools.json --pattern tools.list --dir $temp } "The list of tools can't be read" | Out-Null
    $json = Join-Path $temp 'tools.json'
    $line = "tools\.json: $((Get-Item $json).Length) bytes, sha256 $((Get-FileHash $json -Algorithm SHA256).Hash.ToLower())"
    $run = Read-Answer { gh run list --workflow Release --branch main --event push --limit 15 --json databaseId,headSha,conclusion } "The builds can't be read" | ConvertFrom-Json |
        Where-Object conclusion -eq 'success' | Where-Object { gh run view $_.databaseId --log | Select-String $line -Quiet } | Select-Object -First 1
    if (-not $run) { throw "The list in the release isn't one that GitHub built, or GitHub hasn't finished yet. Don't sign it unless you know why." }
    Assert-Here $run.headSha 'the tools'
    $new = (Get-Content $json -Raw -Encoding utf8 | ConvertFrom-Json).Packages
    $list = Join-Path $temp 'tools.list'
    $old = if (Test-Path $list) { (Get-Content $list -Encoding utf8 | Select-Object -Skip 1 | Out-String | ConvertFrom-Json).Packages }
    $added = $new | Where-Object { $tool = $_; -not ($old | Where-Object { $_.Id -eq $tool.Id -and $_.Version -eq $tool.Version }) }
    foreach ($tool in $added) {
        $tag = "$($tool.Id)-v$($tool.Version)"
        $files = (Read-Answer { gh release view $tag --json assets } "There is no release $tag" | ConvertFrom-Json).assets
        foreach ($file in $tool.Files) {
            if (($files | Where-Object name -eq $file.Load).size -ne $file.LoadSize) { throw "$($file.Load) is missing in the release $tag" }
        }
        "New: $($tool.Id) $($tool.Version)"
    }
    $old | Where-Object { $tool = $_; $tool -and -not ($new | Where-Object { $_.Id -eq $tool.Id -and $_.Version -eq $tool.Version }) } | ForEach-Object { "Not offered any more: $($_.Id) $($_.Version)" }
    Save-List $json $list
    Read-Answer { gh release upload $place $list --clobber } "The list couldn't be added" | Out-Null
    Read-Answer { gh release delete-asset $place tools.json --yes } "The unsigned list couldn't be removed" | Out-Null
    "Signed the list with $(@($new.Id | Sort-Object -Unique).Count) tools in $(@($new).Count) versions. Tooliko now offers them."
}
else { 'The list of tools is already signed.' }

# ---- The app
$version = "$(([xml](Get-Content App\Tooliko.csproj -Raw)).Project.PropertyGroup.Version)".Trim()
$tag = "v$version"
$commit = Read-Answer { git rev-list -n 1 $tag } "There is no release $tag yet"
$assets = (Read-Answer { gh release view $tag --json assets } "The release can't be read" | ConvertFrom-Json).assets
if ($assets.name -contains 'Tooliko.sig') {
    Remove-Item $temp -Recurse
    "$tag is already signed."
    return
}
Assert-Here $commit $tag
$run = Read-Answer { gh run list --commit $commit --workflow Release --event push --json databaseId,conclusion } "The builds can't be read" | ConvertFrom-Json | Where-Object conclusion -eq 'success' | Select-Object -First 1
if (-not $run) { throw "GitHub hasn't finished building $tag" }
$line = Read-Answer { gh run view $run.databaseId --log } "The log of the build can't be read" | Select-String "Tooliko\.exe: version $([regex]::Escape($version)), (\d+) bytes, sha256 ([0-9a-f]{64})" | Select-Object -First 1
if (-not $line) { throw 'The log of the build has no checksum' }
$size, $sha256 = $line.Matches[0].Groups[1, 2].Value
$file = $assets | Where-Object name -eq 'Tooliko.exe'
if ($file.digest -ne "sha256:$sha256" -or $file.size -ne $size) { throw "The file in the release isn't the one that GitHub built. Don't sign it, and check who has access to the account." }

$made = Save-Signature $version $size $sha256 $temp
Read-Answer { gh release upload $tag $made --clobber } "The signature couldn't be added" | Out-Null
Remove-Item $temp -Recurse
"Signed $tag ($size bytes, sha256 $sha256). Tooliko now offers it as an update."
