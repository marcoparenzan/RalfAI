# Publishes the "ralf" kernel for JupyterSharp into %LOCALAPPDATA%\Programs\JupyterSharp\kernels\ralf and adds that
# folder to the user's JUPYTERSHARP_KERNEL_PATHS, so that both "jupytersharp run" and VS Code find it.
# Run it again to update. What is replaced is moved to D:\Dev\BuildArtifacts\trash, never deleted.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$target = Join-Path $env:LOCALAPPDATA "Programs\JupyterSharp\kernels\ralf"
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$published = "D:\Dev\BuildArtifacts\RalfAI\publish\ralf-kernel-$stamp"

dotnet publish (Join-Path $root "src\JupyterSharp.Kernels.Ralf") -c Release --artifacts-path D:\Dev\BuildArtifacts\RalfAI -o $published --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "The kernel did not build. Nothing was installed." }

if (Test-Path $target) {
    $trash = "D:\Dev\BuildArtifacts\trash\ralf-kernel-$stamp"
    New-Item -ItemType Directory -Force (Split-Path $trash) | Out-Null
    Move-Item $target $trash
}
New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
Move-Item $published $target

$paths = @([Environment]::GetEnvironmentVariable("JUPYTERSHARP_KERNEL_PATHS", "User") -split ";" | Where-Object { $_ })
if ($paths -notcontains $target) {
    [Environment]::SetEnvironmentVariable("JUPYTERSHARP_KERNEL_PATHS", (($paths + $target) -join ";"), "User")
}
Write-Host "Installed in $target. New terminals and a restarted VS Code see it."
