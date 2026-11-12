param([ValidateRange(1024,65535)][int]$Port = 5004)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$projectDir = Join-Path $root 'src/RalfAI.PortalApp/RalfAI.PortalApp'
$project = Join-Path $projectDir 'RalfAI.PortalApp.csproj'
$portalHome = Join-Path $root 'ops/portal'
$users = Join-Path $portalHome 'portal.users.json'
if (!(Test-Path $users)) { throw "File utenti non trovato: $users" }
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $Port)
try { $listener.Start() } catch { throw "Porta $Port occupata. Usa -Port 5005 (o altra porta libera). Nessun processo e' stato terminato." } finally { $listener.Stop() }
$artifacts = Join-Path $root '.ralfai/portal-start-artifacts'
& dotnet build $project --artifacts-path $artifacts
if ($LASTEXITCODE -ne 0) { throw 'Build fallita: consulta gli errori sopra.' }
$dll = Join-Path $artifacts 'bin/RalfAI.PortalApp/debug/RalfAI.PortalApp.dll'
if (!(Test-Path $dll)) { throw "Assembly non trovato: $dll" }
$env:Portal__Home = $portalHome
$env:ASPNETCORE_ENVIRONMENT = 'Development'
Write-Host "File utenti: $users"
Write-Host "Apri http://localhost:$Port/login dopo il messaggio 'Now listening on'. Ctrl+C per arrestare."
& dotnet $dll --contentRoot $projectDir --urls "http://localhost:$Port"
if ($LASTEXITCODE -ne 0) { throw "PortalApp terminato con codice $LASTEXITCODE" }
