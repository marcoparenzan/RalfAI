<#
.SYNOPSIS
  Packs the ralf (CLI) and ralfs (Studio window) tools into the local NuGet feed and installs or updates them (global by default).

.DESCRIPTION
  - The packages go to the local feed (the source named NuGetLocalFeed in %APPDATA%\NuGet\NuGet.Config, or -Feed), never into the
    repository, and no feed is ever created.
  - A version that is already in the feed is reused, but only if nothing it is made of changed afterwards: NuGet caches a version
    by its number, so the same number with new content would silently install the old copy. In that case the script stops for that tool
    and asks for a new <Version> in its project file.
  - Windows cannot replace a global tool while one of its processes runs: the script says which, and skips that tool (the other one
    is still done). It never stops a process.
  - After installing it checks that `ralf --version` / `ralfs --version` report the version it installed.
  - ralf  = package RalfAI, project src\RalfAI\RalfAI.csproj.
    ralfs = package RalfAI.Studio, project src\RalfAI.Studio.Tool: a console launcher that carries the published Studio window and starts it.

.PARAMETER Tool
  ralf (default), ralfs, or all.
.PARAMETER Local
  Install in the tool manifest under src instead of globally.
.PARAMETER Feed
  Folder of the local feed (default: the NuGetLocalFeed source of NuGet.Config).
.PARAMETER DryRun
  Print what would be done and change nothing.
#>
param([ValidateSet('ralf', 'ralfs', 'all')][string]$Tool = 'ralf', [switch]$Local, [string]$Feed, [switch]$DryRun)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$src = Join-Path $root 'src'

$engineFolders = @('RalfAI', 'RalfAI.Core', 'RalfAI.Abstractions', 'RalfAI.Providers', 'RalfAI.Contexts.DotNet', 'RalfAI.Contexts.Markdown', 'RalfAI.Contexts.HtmlApps')
$tools = [ordered]@{
  ralf  = @{ Package = 'RalfAI';        Project = 'RalfAI\RalfAI.csproj';                                   Processes = @('ralf');
             Folders = $engineFolders }
  ralfs = @{ Package = 'RalfAI.Studio'; Project = 'RalfAI.Studio.Tool\RalfAI.Studio.Tool\RalfAI.Studio.Tool.csproj'; Processes = @('ralfs', 'RalfAI.Studio');
             Folders = @('RalfAI.Studio.Tool', 'RalfAI.Studio') + $engineFolders }
}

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
function Get-NewestSource($spec) {
  $folders = $spec.Folders | ForEach-Object { Join-Path $src $_ }
  $folders += Join-Path $root 'config\contexts'
  Get-ChildItem -Path $folders -Recurse -File -Include *.cs, *.csproj, *.props, *.json, *.yaml, *.razor, *.css, *.js, *.html -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } |
    Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
}

# Windows cannot replace a global tool while one of its processes is running; say which ones.
function Assert-NotRunning([string[]]$names) {
  $running = @(foreach ($name in $names) { Get-Process -Name $name -ErrorAction SilentlyContinue })
  if ($running.Count -eq 0) { return }
  $lines = foreach ($p in $running) {
    $started = try { $p.StartTime.ToString('yyyy-MM-dd HH:mm') } catch { 'unknown start' }
    "  $($p.ProcessName) PID $($p.Id) (started $started)"
  }
  throw "Cannot update the tool while it is running. Close these and run the script again:`n$($lines -join "`n")"
}

function Install-One([string]$command, $spec, [string]$feedDir) {
  $project = Join-Path $src $spec.Project
  $version = @(([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ })[0]
  if (-not $version) { throw "No <Version> in $project" }
  $package = Join-Path $feedDir "$($spec.Package).$version.nupkg"
  $packed = Test-Path $package
  $newest = Get-NewestSource $spec
  if ($packed -and $newest -and $newest.LastWriteTimeUtc -gt (Get-Item $package).LastWriteTimeUtc) {
    throw ("$($spec.Package) $version is already in the feed, but $($newest.FullName.Substring($root.Length + 1)) changed after it was packed " +
           "($($newest.LastWriteTime.ToString('yyyy-MM-dd HH:mm'))). The same version number would install the old copy: raise <Version> in $($spec.Project) and run again.")
  }

  $installed = $null
  if (-not $Local) {
    $match = dotnet tool list --global | Select-String ('^' + [regex]::Escape($spec.Package.ToLowerInvariant()) + '\s+(\S+)')
    if ($match) { $installed = $match.Matches[0].Groups[1].Value }
  }

  Write-Host "$command | $($spec.Package) $version | feed: $feedDir | package: $(if ($packed) { 'already in the feed' } else { 'to be packed' }) | installed: $(if ($installed) { $installed } else { 'none' }) | mode: $(if ($Local) { 'local manifest' } else { 'global' })"
  if (-not $Local -and $installed -eq $version) {
    Write-Host "$($spec.Package) $version is already the installed global tool - nothing to update. Verify with: $command --version"
    return
  }
  if ($DryRun) {
    Write-Host "Dry run: would $(if ($packed) { 'reuse the package' } else { 'pack' }) and $(if ($installed) { 'update' } else { 'install' }) $command. Nothing was changed."
    return
  }

  if (-not $Local) { Assert-NotRunning $spec.Processes }
  if (-not $packed) { Invoke-Dotnet pack $project -c Release -o $feedDir }

  if ($Local) {
    Push-Location $src
    try {
      if (Test-Path '.config\dotnet-tools.json') {
        Invoke-Dotnet tool update $spec.Package --add-source $feedDir --version $version
      } else {
        Invoke-Dotnet new tool-manifest
        Invoke-Dotnet tool install $spec.Package --add-source $feedDir --version $version
      }
    } finally { Pop-Location }
  } else {
    if ($installed) { Invoke-Dotnet tool update --global $spec.Package --add-source $feedDir --version $version }
    else { Invoke-Dotnet tool install --global $spec.Package --add-source $feedDir --version $version }

    $cmd = Get-Command $command -ErrorAction SilentlyContinue
    if ($cmd) {
      $reported = (& $cmd.Source --version 2>&1 | Select-Object -First 1)
      if ("$reported" -notmatch [regex]::Escape($version)) { throw "Installed $($spec.Package) $version, but '$command --version' says: $reported" }
    } else {
      Write-Warning "'$command' is not on the PATH of this session: open a new terminal to check '$command --version'."
    }
  }
  Write-Host "$($spec.Package) $version installed. Verify with: $command --version"
}

$feedDir = Get-LocalFeed
$wanted = if ($Tool -eq 'all') { @('ralf', 'ralfs') } else { @($Tool) }
$failed = @()
foreach ($command in $wanted) {
  try { Install-One $command $tools[$command] $feedDir }
  catch { $failed += "${command}: $($_.Exception.Message)"; Write-Host "SKIPPED $command - $($_.Exception.Message)" -ForegroundColor Yellow }
}
if ($failed.Count -gt 0) { throw "Not done:`n$($failed -join "`n")" }
