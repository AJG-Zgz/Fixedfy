# Informe de verificación — identity-auth

- **Change**: `identity-auth`
- **Fecha**: 2026-12-03
- **Estado**: **EN REANUDACIÓN** — no apto para archivo hasta cerrar verificación, auditoría especializada y triage
- **Alcance**: backend, web, móvil, persistencia dual-BD, licencias, i18n y smoke del quickstart.

## 1. Estado de tareas

OpenSpec reporta **39/39 tareas completas**.

| Tarea | Estado | Evidencia |
|---|---|---|
| 4.1 Integración auth dual-BD | COMPLETA | Dual-BD real Postgres + SQL Server, 13/13 PASS. |
| 4.2 Aislamiento auth multi-tenant dual-BD | COMPLETA | Test `TenantIsolation_TokensAndLoginBody_NeverEscapeAuthenticatedTenant` PASS en ambos motores. |
| 7.2 Atribuciones + license-check | COMPLETA | Gate dotnet/web/móvil OK; advisories NuGet 0 High/Critical. |
| 7.3 Smoke README con Docker + curl | COMPLETA | Smoke 5 pasos contra árbol vigente: health, login, refresh, reuse 401, logout 204. |
| 8.1-8.5 Correcciones backend | COMPLETAS | Format verde; esquema, login, JWT y auditoría corregidos y verificados. |
| 8.6 Fix CRITICAL `cross-spawn` móvil | COMPLETA | Fix quirúrgico +3/−3, `npm audit` 0 CRITICAL/0 HIGH, 6/68 tests y license-gate verde. |
| 8.7 Verificación final backend | COMPLETA | Build 0 warnings, offline 314/314, dual-BD 21/21 por motor, i18n y format verdes. |
| 8.8 Smoke completo | COMPLETA | Smoke 5 pasos contra árbol vigente; reuso y revocación efectiva. |
| 8.9 Residuales de dependencias | COMPLETA | Deferidos a 015 con decisión humana, responsable y revisión. |

## 2. Evidencia de verificación disponible

### Frontend web

- `npm run check:api-client`: OK; hash `0881bcbaa73b065c…87ff734803de`.
- `npm run typecheck`: OK.
- `npm run lint`: OK.
- `npm test`: **13 suites / 80 tests**, OK.
- `npm run build`: OK; 208 módulos.
- Cobertura: 94.23% statements, 91.33% branches, 90.66% functions, 94.42% lines.
- Árbol Git limpio tras la verificación.

### Móvil

- `npm run check:api-client`: OK; hash `c47f429d44336463ab491725e1387f19b4fa7cb06475728223107d2328299308`.
- `npm run typecheck`: OK.
- `npm run lint`: OK.
- `npm test -- --runInBand`: **6 suites / 68 tests**, OK.
- `node scripts/i18n-check.mjs`: OK para web, móvil y `backend:AuthTexts`.
- `npm run export:smoke`: OK; bundle Android generado.
- Árbol Git limpio tras la verificación.
- **PENDIENTE_DINÁMICO**: no hay E2E en dispositivo real; la cookie httpOnly, SecureStore nativo y el ciclo backend↔móvil con red real no están verificados.

### Backend / persistencia / licencias / Docker

`backend-implementer` y los auditores especializados terminaron con el error:

> This OpenCode Go model is hosted outside Europe and the United States. Select Global ... to use it.

No se interpreta este error como un resultado de prueba. El fallback `database-implementer` completó la verificación principal el 2026-12-04:

- **Dual-BD real inicial**: `dotnet test Fixedfy.sln -c Release --no-build --filter "Requires=docker"` ⇒ **13/13 PASS en 36 s en Postgres y SQL Server**, incluidas las 12 teorías de `AuthEndpointsDualDatabaseTests` y `TenantIsolation_TokensAndLoginBody_NeverEscapeAuthenticatedTenant`.
- **Regresión offline**: `dotnet test Fixedfy.sln -c Release --filter "Requires!=docker"` ⇒ **298/298 PASS** tras 4.1, y **314/314 PASS** tras correcciones 8.1-8.5.
- **Format**: FAIL inicial corregido en 8.1; tras código nuevo, `dotnet format Fixedfy.sln --verify-no-changes` **exit 0**.
- **Dual-BD final tras correcciones**: **21/21 PASS por motor** en Postgres 16 y SQL Server 2022, incluida carrera de refresh, email único, FK y UA >512 truncado.
- **License-check**: gate dotnet/web/móvil **OK**; advisories NuGet 0 High/Critical. Fuera del gate: react-router HIGH web y cross-spawn CRITICAL móvil (triage de dependencias).
- **Tarea 8.6 (móvil) completada 2026-12-04**: fix quirúrgico de `cross-spawn` 7.0.6→7.1.2 con +3/−3 líneas; `npm audit --omit=dev` **0 CRITICAL / 0 HIGH**; 6/68 tests, `typecheck`/`lint`/`check:api-client`/`export:smoke`/license-gate en verde; `cross-spawn` ausente del bundle Android y dependiente solo de tooling. Residual: 20 moderate (`glob`/`minimatch`) sin fix no-breaking y sin E2E en dispositivo (tarea 8.9).
- **i18n**: `scripts/i18n-check.mjs` y negative-test **OK**.
- **Smoke 7.3 / 8.8**: completado contra el árbol vigente en stack efímero: `/health/ready` 200, login 200, refresh 200 con rotación, reuso 401 `TokenReused`, logout 204 y revocación efectiva; limpieza exit 0.
- Limpieza pendiente de contenedores efímeros `fixedfy-verify-pg`/`fixedfy-verify-mssql` hasta nueva orden; el stack preexistente `fixedfy-dev` no se tocó.

## 3. Verificación de artefactos OpenSpec

- `openspec status --change identity-auth --json`: raíz de proyecto válida, esquema `spec-driven`, planeación completa.
- `openspec instructions apply --change identity-auth --json`: 39 tareas, 39 completas.
- `openspec validate identity-auth --strict`: **válido**.
- `openspec list --json`: raíz válida; único cambio activo `identity-auth`, en progreso.
- `openspec show identity-auth --json`: 7 requisitos ADDED, 18 escenarios, 0 REMOVED / 0 RENAMED.
- Artefactos leídos: `proposal.md`, `design.md`, `tasks.md`, `specs/identity/user-auth/spec.md`.

## 4. Gate 3 — Auditoría OWASP transversal

**Estado del gate completo**: `NOT_VERIFIABLE`.

- Los cuatro auditores especializados no arrancaron: en los intentos directos quedaron bloqueados por región del modelo y, desde el coordinador, por `Subagent depth limit reached (1)`.
- El coordinador OWASP sí ejecutó una revisión transversal limitada, estrictamente estática: **0 críticos confirmados, 11 avisos y 3 sugerencias**.
- Hallazgos preliminares: `OWASP-CO-001` a `OWASP-CO-011` y `OWASP-CO-S01` a `OWASP-CO-S03`.
- No se recibieron informes especializados de backend, web, móvil o BD; el informe del coordinador no sustituye esas auditorías.

## 5. Gate 4/5 — Triage y correcciones

**Estado**: cerrado. Re-auditorías del coordinador: **9/9 PASS backend + `MOB-DEP-001` PASS estático** (2026-12-04), **`SEC-RES-001` PASS** (8.10/8.11, 2026-12-06) y **`TOCTOU-1` PASS** (8.12/8.13, 2026-12-06), sin bypass que anule controles corregidos.

- Corregidos y verificados: `OWASP-CO-004`, `OWASP-CO-006`, `OWASP-CO-010`, `OWASP-CO-001`, `OWASP-CO-007`, `OWASP-CO-009`, `OWASP-CO-011`, `OWASP-CO-S02`, `OWASP-CO-S03`, `SEC-RES-001`, `TOCTOU-1`, `GAP-T1`, `DOC-1`, `FID-1`.
- Falso positivo: `OWASP-CO-S01`. Documentado: `OWASP-CO-005` y `OWASP-CO-008`.
- Deferidos por decisión humana: `OWASP-CO-002`, `OWASP-CO-003`, `MOB-DEP-002`, `MOB-DEP-003`, `WEB-DEP-001` (015, con responsable y revisión).
- Residuales abiertos (solo SUGERENCIA/observaciones, no bloqueantes): `SEC-RES-002/003/004`, `R-1` (ventana teórica post-lectura, mitigación epoch futura — candidato a 015), `R-2`, `O-1`.
- Detalle en `security-triage.md` y `security-audit-coordinator.md`.

## 6. Gate 6 — Archive

**Decisión**: **APTO PARA ARCHIVAR** tras sincronizar el delta.

- Bloqueadores previos resueltos: `SEC-RES-001` corregido y re-auditado; `TOCTOU-1` corregido y re-auditado; tareas 39/39 base + 8.10-8.13 completas (43/43).
- Último paso pendiente: sincronizar el delta a `openspec/specs/identity/user-auth/` y archivar.