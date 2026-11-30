# Genera el certificado TLS de DESARROLLO para docker-compose.tls.yml (tarea 6.1).
# Material dev-only: autofirmado, password fija. NO commitear el pfx resultante (ver deploy/.gitignore).
$ErrorActionPreference = 'Stop'

$certsDir = Join-Path $PSScriptRoot 'certs'
New-Item -ItemType Directory -Force -Path $certsDir | Out-Null
$pfx = Join-Path $certsDir 'fixedfy-dev.pfx'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error 'dotnet SDK no disponible en PATH (necesario para dotnet dev-certs).'
}

# Exporta el certificado de desarrollo (lo crea si no existe). Contraseña = contrato con compose.
dotnet dev-certs https -ep $pfx -p 'fixedfy-dev'
if ($LASTEXITCODE -ne 0) { Write-Error "dotnet dev-certs falló con exit $LASTEXITCODE" }

Write-Host "OK: $pfx"
Write-Host 'Levanta el stack con TLS:'
Write-Host '  docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.tls.yml up --build'
Write-Host 'Luego: https://localhost:7001/swagger (acepta el cert autofirmado en el navegador).'
