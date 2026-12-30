<#
The app and its tools are updated separately. This checks that they still fit together, before something is published:

  pwsh Pack/check.ps1 -App -List tools.list    does the app in this folder work with the tools that people already have?
  pwsh Pack/check.ps1 -Tools -Newest v0.3.0    do the tools in artifacts\publish work with the app that people already have?
                                               With -List, also: do all versions of the tools work with the newest libraries that they share?
#>
param([switch]$App, [switch]$Tools, [string]$List, [string]$Newest)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
$place = 'artifacts/check'
if (Test-Path $place) { Remove-Item $place -Recurse -Force }
New-Item $place -ItemType Directory | Out-Null

function Start-Step([scriptblock]$command) {
    & $command
    if ($LASTEXITCODE) { throw 'The check failed.' }
}
function Get-Api([string]$code) { if ($code -match 'Newest = (\d+), Oldest = (\d+)') { [int]$Matches[1], [int]$Matches[2] } else { 0, 0 } }
function Get-Styles([string]$xaml) { [regex]::Matches($xaml, 'x:Key="(\w+)"') | ForEach-Object { $_.Groups[1].Value } }
$now = Get-Api (Get-Content Core/ToolModule.cs -Raw)
$styles = Get-Styles (Get-Content App/App.xaml -Raw)
# The app of the newest release. Until 0.2.19 there were no separate tools.
$before = if ($Newest) { Get-Api ((git show "${Newest}:Core/ToolModule.cs") -join "`n") } else { 0, 0 }

if ($List) {
    Start-Step { dotnet build Web/Tooliko.Web.csproj -c Release -v q --nologo -o "$place/app" }
    Start-Step { dotnet run --project Pack -c Release -- fetch $List "$place/published" }
}
if ($Tools -and $List) {
    'All tools with the newest libraries that they share:'
    Start-Step { dotnet run --project Pack -c Release --no-build -- check "$place/app" "$place/published" artifacts/publish }
}
if ($App -and $List) {
    'The new app with the tools that are published:'
    Start-Step { dotnet run --project Pack -c Release --no-build -- check "$place/app" "$place/published" }
    if ($before[0] -and $now[1] -le $before[0]) {
        $gone = Get-Styles ((git show "${Newest}:App/App.xaml") -join "`n") | Where-Object { $_ -notin $styles }
        if ($gone) { throw "Tools may use these styles, which are no longer in App.xaml: $($gone -join ', ')" }
    }
}
if ($Tools -and $before[0]) {
    if ($now[0] -gt $before[0]) { "The new tools need an app newer than $Newest, which they say with their number."; $global:LASTEXITCODE = 0; return }
    "The new tools with the app ${Newest}:"
    Start-Step { git worktree add --detach --quiet "$place/before" $Newest }
    try {
        Start-Step { dotnet build "$place/before/Web/Tooliko.Web.csproj" -c Release -v q --nologo -o "$place/app-before" }
        Start-Step { dotnet run --project Pack -c Release -- check "$place/app-before" artifacts/publish }
        $known = Get-Styles (Get-Content "$place/before/App/App.xaml" -Raw)
        $used = Get-ChildItem Tools, Shared -Recurse -Filter *.xaml | ForEach-Object { [regex]::Matches((Get-Content $_ -Raw), 'Resource (\w+)\}') | ForEach-Object { $_.Groups[1].Value } } | Sort-Object -Unique
        $missing = $used | Where-Object { $_ -in $styles -and $_ -notin $known }
        if ($missing) { throw "$Newest doesn't have these styles that the tools use: $($missing -join ', '). Raise Newest in ToolApi." }
    }
    finally { git worktree remove --force "$place/before" }
}
'They fit together.'
$global:LASTEXITCODE = 0
