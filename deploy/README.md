# deploy/

Despliegue local y de contenedores de Fixedfy.

## Contenido (spec 001 §5, tarea 6.1)

```
deploy/
  docker-compose.yml         # dev: api + postgres + mailhog (P5: SQL Server solo en CI)
  docker-compose.tls.yml     # override TLS de desarrollo (https://localhost:7001)
  Dockerfile.api             # multi-stage .NET 8, usuario no root
  make-dev-cert.ps1          # genera certs/fixedfy-dev.pfx (autofirmado, dev-only, gitignored)
  certs/                     # material generado — NUNCA commitear (ver .gitignore)
```

## Levantar el stack (desde la raíz del repo)

```bash
# 1) Base (http) — env OBLIGATORIAS (fail-fast, DB-003: sin defectos silenciosos):
export POSTGRES_PASSWORD="<password-superusuario-dev>"
export APPPG_PASSWORD="<password-del-rol-fixedfy_app>"
docker compose -f deploy/docker-compose.yml up --build
#    API:      http://localhost:7000  (swagger: /swagger, OpenAPI json: /swagger/v1/swagger.json)
#    Salud:    /health/live, /health/ready (ready requiere postgres/Storage OK)
#    Postgres: 127.0.0.1:5432 (fixedfy/$POSTGRES_PASSWORD + rol fixedfy_app/$APPPG_PASSWORD)
#    MailHog:  http://localhost:8025 (SMTP interno: mailhog:1025)
```

```powershell
# Equivalente PowerShell:
$env:POSTGRES_PASSWORD = "<password-superusuario-dev>"
$env:APPPG_PASSWORD = "<password-del-rol-fixedfy_app>"
docker compose -f deploy/docker-compose.yml up --build
```

- **Sin las env, `docker compose config` falla** (patrón `${VAR:?mensaje}`, DB-003) — no hay
  contraseñas por defecto ni literales versionados.
- **Patrón de secreto del rol de aplicación (DB-003)**: `postgres-init/01-roles.sql` crea el rol
  `fixedfy_app` **sin password**; `postgres-init/02-app-role-password.sh` emite el
  `ALTER ROLE … PASSWORD` leyendo `APPPG_PASSWORD` del entorno durante la inicialización
  (scripts alfabéticos; `psql` con variable y `:'var'` para el quoting seguro). El secreto vive
  solo en env/bootstrap: nada de credenciales en el repo.
- Los init scripts (`postgres-init/`) **solo corren en el PRIMER arranque** del volumen
  `pg-data`: si el volumen ya existe (o cambió el esquema de init), recréalo con
  `docker compose -f deploy/docker-compose.yml down -v` antes de levantar.
- **Append-only de auditoría (DB-004)**: `01-roles.sql` instala un event trigger que revoca
  `UPDATE`/`DELETE` sobre `public."AuditLogs"` al rol de aplicación en cuanto las migraciones EF
  crean la tabla (`INSERT`/`SELECT` conservados). El resto de tablas conserva
  `SELECT, INSERT, UPDATE, DELETE` (default privileges de `fixedfy`).
- Un `dotnet ef` con diseño local se ejecuta desde `backend/` (ahí vive
  `.config/dotnet-tools.json`; desde la raíz caería en una herramienta global). Las migraciones
  corren como `fixedfy` (cadena de `appsettings.Development.json`, sin APPPG_PASSWORD).

```bash
# 2) TLS de desarrollo (contrato del README raíz: https://localhost:7001):
powershell -File deploy/make-dev-cert.ps1
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.tls.yml up --build
```
- El seam de pruebas `/__test-only` está muerto: requiere `Testing:FaultEndpoint=true` **y** entorno no Production (no se activa aquí).
- **D6 (resuelta, tarea 9.4):** la CSP de las respuestas de la API la emite `Fixedfy.Api` (`SecurityHeadersSetup`). La CSP del **bundle web estático** NO la sirve la API: la emitirá el servidor de estáticos que sirva `frontend-web/dist` en el change correspondiente (spec 015/release-hardening; en 001 la web solo corre bajo `vite dev`, sin superficie servida). Base: separación de responsabilidades — cada servidor declara la política del contenido que sirve; nada de `AddHeader` cruzado desde la API hacia un origen que no controla.

## Variables de despliegue (spec 004 — 2FA y retención RGPD)

En Production/Staging hay que provisionar (env/KeyVault, **sin valor por defecto**):

| Variable | Obligatoria | Descripción |
|---|---|---|
| `Identity__TwoFactor__EncryptionKey` | **Sí** — el host **no arranca** sin ella (validación fail-fast `ValidateOnStart`) | Clave AES-GCM del secreto TOTP cifrado en BD. Base64 de 32 bytes aleatorios (ej.: `openssl rand -base64 32`). Jamás el valor dev-only del repo. |
| `Identity__TwoFactor__EnforceForTenantAdmin` | No (default `true`) | 2FA obligatorio para TenantAdmin (decisión D8). En Development, `appsettings.Development.json` lo pone a `false` para no bloquear el quickstart. |
| `Retention__DeactivatedUsers__Enabled` | No (default `true`) | Job que anonimiza usuarios desactivados al vencer la retención. |
| `Retention__DeactivatedUsers__Days` | No (default `90`, mínimo `1`) | Días que se conservan los datos de un usuario desactivado antes de anonimizar. |

> El stack Docker de esta carpeta corre con `ASPNETCORE_ENVIRONMENT=Development`: por eso funciona
> sin provisionar la clave (usa la clave fija **SOLO-DEV** de `appsettings.Development.json`, que
> nunca debe llegar a Staging/Production — allí rige la tabla anterior).

## Producción

Imagen Docker + guía viven en spec 015 (release-hardening). Esta fase fija los cimientos verificados por `spec 001 / bootstrap-monorepo-platform`.
