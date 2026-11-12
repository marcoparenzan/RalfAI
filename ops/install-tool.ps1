<#
.SYNOPSIS
  Packs the ralf tool into the local NuGet feed and installs or updates it (global by default).

.DESCRIPTION
  - The package goes to the local feed (the source named NuGetLocalFeed in %APPDATA%\NuGet\NuGet.Config, or -Feed), never into the
    repository, and no feed is ever created.
  - A version that is already in the feed is reused, but only if nothing it is made of changed afterwards: NuGet caches a version
    by its number, so the same number with new content would silently install the old copy. In that case the script stops and
    asks for a new <Version> in src\RalfAI\RalfAI.csproj.
  - Windows cannot replace a global tool while one of its processes runs: the script says which, and stops.
  - After installing it checks that `ralf --version` reports the version it installed.

.PARAMETER Local
  Install in the tool manifest under src instead of globally.
.PARAMETER Feed
  Folder of the local feed (default: the NuGetLocalFeed source of NuGet.Config).
.PARAMETER DryRun
  Print what would be done and change nothing.
#>
param([switch]$Local, [string]$Feed, [switch]$DryRun)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$src = Join-Path $root 'src'
$project = Join-Path $src 'RalfAI\RalfAI.csproj'
$version = @(([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ })[0]
if (-not $version) { throw "No <Version> in $project" }

# Native commands do not stop the script on failure by themselves: check the exit code.
function Invoke-Dotnet {
  & dotnet @args
  if ($LASTEXITCODE -ne 0) { throw "dotnet $($args -join ' ') failed with exit code $LASTEXITCODE" }
}

function Get-LocalFeed {
  if ($Feed) { return [IO.Path]::GetFullPath($Feed) }
  $config = Join-Path $env:APPDATA 'NuGet\NuGet.Config'
  if (Test-Path $config) {
    $source = @(([xml](Get-Content $config)).configuration.packageSources.add | Where-Object { $_.key -eq 'NuGetLocalFeed' })[0]
    if ($source -and (Test-Path $source.value)) { return $source.value }
  }
  throw "Local NuGet feed not found: add a source named NuGetLocalFeed to $config or pass -Feed <folder>. No feed is created."
}

# The newest file the tool package is made of (the tool, the engine, the providers, the contexts it ships).
function Get-NewestSource {
  $folders = @('RalfAI', 'RalfAI.Core', 'RalfAI.Abstractions', 'RalfAI.Providers', 'RalfAI.Contexts.DotNet', 'RalfAI.Contexts.Markdown', 'RalfAI.Contexts.HtmlApps') |
    ForEach-Object { Join-Path $src $_ }
  $folders += Join-Path $root 'config\contexts'
  Get-ChildItem -Path $folders -Recurse -File -Include *.cs, *.csproj, *.props, *.json, *.yaml -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } |
    Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
}

# Windows cannot replace a global tool while one of its processes is running; say which ones.
function Assert-NotRunning([string]$name) {
  $running = @(Get-Process -Name $name -ErrorAction SilentlyContinue)
  if ($running.Count -eq 0) { return }
  $lines = foreach ($p in $running) {
    $started = try { $p.StartTime.ToString('yyyy-MM-dd HH:mm') } catch { 'unknown start' }
    "  PID $($p.Id) (started $started)"
  }
  throw "Cannot update the tool while '$name' is running. Close these and run the script again:`n$($lines -join "`n")"
}

$feedDir = Get-LocalFeed
$package = Join-Path $feedDir "RalfAI.$version.nupkg"
$packed = Test-Path $package
$newest = Get-NewestSource
if ($packed -and $newest -and $newest.LastWriteTimeUtc -gt (Get-Item $package).LastWriteTimeUtc) {
  throw ("RalfAI $version is already in the feed, but $($newest.FullName.Substring($root.Length + 1)) changed after it was packed " +
         "($($newest.LastWriteTime.ToString('yyyy-MM-dd HH:mm'))). The same version number would install the old copy: raise <Version> in src\RalfAI\RalfAI.csproj and run again.")
}

$installed = $null
if (-not $Local) {
  $match = dotnet tool list --global | Select-String '^ralfai\s+(\S+)'
  if ($match) { $installed = $match.Matches[0].Groups[1].Value }
}

Write-Host "RalfAI $version | feed: $feedDir | package: $(if ($packed) { 'already in the feed' } else { 'to be packed' }) | installed: $(if ($installed) { $installed } else { 'none' }) | mode: $(if ($Local) { 'local manifest' } else { 'global' })"
if (-not $Local -and $installed -eq $version) {
  Write-Host "RalfAI $version is already the installed global tool - nothing to update. Verify with: ralf --version"
  return
}
if ($DryRun) {
  Write-Host "Dry run: would $(if ($packed) { 'reuse the package' } else { 'pack' }) and $(if ($installed) { 'update' } else { 'install' }) the tool. Nothing was changed."
  return
}

if (-not $Local) { Assert-NotRunning 'ralf' }
if (-not $packed) { Invoke-Dotnet pack $project -c Release -o $feedDir }

if ($Local) {
  Push-Location $src
  try {
    if (Test-Path '.config\dotnet-tools.json') {
      Invoke-Dotnet tool update RalfAI --add-source $feedDir --version $version
    } else {
      Invoke-Dotnet new tool-manifest
      Invoke-Dotnet tool install RalfAI --add-source $feedDir --version $version
    }
  } finally { Pop-Location }
} else {
  if ($installed) { Invoke-Dotnet tool update --global RalfAI --add-source $feedDir --version $version }
  else { Invoke-Dotnet tool install --global RalfAI --add-source $feedDir --version $version }

  $ralf = Get-Command ralf -ErrorAction SilentlyContinue
  if ($ralf) {
    $reported = (& $ralf.Source --version 2>&1 | Select-Object -First 1)
    if ("$reported" -notmatch [regex]::Escape($version)) { throw "Installed RalfAI $version, but 'ralf --version' says: $reported" }
  } else {
    Write-Warning "'ralf' is not on the PATH of this session: open a new terminal to check 'ralf --version'."
  }
}
Write-Host "RalfAI $version installed. Verify with: ralf --version"
