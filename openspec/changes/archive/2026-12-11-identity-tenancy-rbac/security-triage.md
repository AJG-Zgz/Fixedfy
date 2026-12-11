# Triage de seguridad — identity-tenancy-rbac

> Estado: hallazgos de implementación (T1–T6) + auditoría OWASP AUD-01 (T9, 2026-12-11): coordinador + 3 auditores especializados (backend/database/web — doble familia de análisis cumplida). Se ampliará con la re-auditoría de los fixes.
> Convención: cada hallazgo con requisito de spec asociado, referencia OWASP/estándar aplicable, decisión (ACCEPTED / DEFERRED / REJECTED / FIXED / FALSE_POSITIVE / NEEDS_INVESTIGATION), justificación, responsable y verificación.
> Auditoría completa consolidada: 0 CRÍTICOS · 0 ALTOS · 3 MEDIOS/AVISOS (BK-01, DB-01, DB-02) · ~8 BAJOS · resto INFO/SUGERENCIA. Sin vías cross-tenant explotables identificadas por ninguna de las dos familias. Analisis estático — no certifica ASVS. Informes: `security-audit-report.md`.

## Auditoría AUD-01 (T9, 2026-12-11) — triage del orquestador

### Fix en 003 (ola de corrección, re-auditoría posterior)

#### AUD-01 / BK-01 — Contador de rate-limiter no atómico (read-modify-write sobre `IDistributedCache`)
- **Severidad**: MEDIO · **Confianza**: confirmada por DOS familias (coordinador + backend-auditor, ALTA)
- **Requisito**: US-1 (429 provisioning), US-6/F-07 (change-password 5/min), F-03 · **ASVS**: V5 DoS Resistance (capítulo 🟢; requisito exacto 🔵)
- **Evidencia**: `MemoryRateLimiter.cs:30-49` (GetString→deserializar→Add→SetString, sin compare-and-swap); los tests 429 actuales son secuenciales y pasarían con la carrera presente.
- **Impacto**: ráfaga concurrente supera la cuota — debilita anti-spam de provisioning, oráculo de slugs/emails (F-04) y la única defensa de fuerza bruta de `currentPassword`.
- **Decisión**: **FIXED (en curso)** — backend-implementer. Serialización del incremento (lock por clave) + **test concurrente** (N peticiones reales en paralelo → exactamente `maxRequests` Allow, resto 429).
- **Verificación**: test concurrente en verde + re-auditoría del punto.

#### AUD-02 / BK-03 — Desactivación de miembro no revoca sus refresh tokens (renacen al reactivar)
- **Severidad**: BAJO · **Confianza**: confirmada por DOS familias (ALTA)
- **Requisito**: US-5/V6.3 · Nota: conforme a spec literal ("revocado en el próximo uso"); la revocación inmediata es un endurecimiento compatible (más estricto).
- **Evidencia**: `ManageUserCommand.cs:142-155` (sin `RevokeAllForUserAsync`); `RefreshCommand.cs:96-100` (revalidación solo al uso); escenario: desactivar → (sin refresh) → reactivar → sesión renace sin re-autenticación.
- **Decisión**: **FIXED (en curso)** — backend-implementer. Revocación en la transición efectiva a `Deactivated` (mismo commit) + test: desactivar → refresh 403 → reactivar → refresh **sigue** 403.
- **Verificación**: test en verde + re-auditoría.

#### AUD-03 / BK-08 — Fail-closed por fallo de BD traga la excepción sin log
- **Severidad**: BAJO · **Confianza**: confirmada por DOS familias (ALTA)
- **Requisito**: design §Threat model (fail-closed), H12 · **ASVS**: manejo de errores (capítulo 🔵)
- **Evidencia**: `TenancyAuthorizationHandler.cs:204-213` `catch { snapshot = null; }` sin log — durante un outage, todos los endpoints autenticados devuelven 403 sin rastro para el operador.
- **Decisión**: **FIXED (parcial, en curso)** — backend-implementer: registro del error (ILogger con traceId) manteniendo el fail-closed. La distinción 403-vs-503 queda como **SUGERENCIA** de contrato (no bloqueante; fail-closed es el comportamiento de seguridad correcto).
- **Verificación**: test de composición con resolver que lanza → denegación + evento de log.

#### AUD-04 / WB-01 / BK-04 — Caché de React Query con PII no se purga en logout/expiración (+ comentario falso)
- **Severidad**: BAJO-MEDIO · **Confianza**: confirmada por DOS familias (ALTA) · CWE-525
- **Requisito**: design §Privacidad (emails solo al TenantAdmin de la misma org), US-5 · **ASVS**: V6 terminación / V3 frontend (capítulos 🟢)
- **Evidencia**: `AuthProvider.tsx:25-32` sin `queryClient.clear()`; `query-client.ts:8-21` sin gcTime/eventos de sesión; comentario de `use-users.ts:10-14` afirma una limpieza inexistente ("PASS fabricado por comentario"). Ventana: ~5 min (gcTime default) en navegador compartido.
- **Decisión**: **FIXED (en curso)** — web-implementer: purga del caché en logout y en el listener de expiración + corrección del comentario + test RTL (A carga `/users` → logout → B navega → no render de datos de A antes del primer fetch de B).
- **Verificación**: test en verde + re-auditoría.

#### AUD-05 / DB-02 — `AuditLogs` sin aislamiento por tenant en el modelo y mutable con el rol de app
- **Severidad**: AVISO (MEDIO para evolución futura; sin vía de lectura hoy) · **Confianza**: ALTA (una familia, database-auditor)
- **Requisito**: baseline §5.13/§6 · **ASVS**: capítulo logging/auditoría 🔵
- **Evidencia**: `AuditLogRecord` usa `TenantId` nullable → fuera de la convención de aislamiento (`TenantModelConvention.cs:62` solo activa por `OrganizationId`); sin restricción Update/Delete en el modelo; rol dev con DML completo (`deploy/postgres-init/01-roles.sql:8-9`).
- **Decisión**: **FIXED (parcial, en curso)** — database-implementer: integrar `AuditLogs` en el contrato de aislamiento (propiedad `OrganizationId` o filtro explícito por entidad) para que cualquier lector futuro esté protegido por defecto. El rol de BD append-only/retención (INSERT/SELECT-only, F-08/RGPD-004) queda **DEFERRED** a despliegue/004 (no existe rol de prod aún).
- **Verificación**: test dual-BD: contexto A no devuelve filas de audit de B.

#### AUD-06 / DB-01 — Snapshot/Designer de migraciones no reflejan el query filter ni los converters
- **Severidad**: AVISO (deriva futura del control de aislamiento; sin fuga hoy) · **Confianza**: ALTA observación / MEDIA causa raíz (una familia)
- **Requisito**: disciplina de migraciones (baseline §7-§9; AGENTS §8) · **ASVS**: V7 🔵
- **Evidencia**: snapshot y `.Designer.cs` sin `HasQueryFilter` ni `HasConversion` (autoría manual aparente); sin check de drift en CI.
- **Decisión**: **FIXED (en curso)** — database-implementer: regenerar snapshot/Designer con tooling EF si el modelo lo permite; si la serialización del filtro enraizado en el contexto no es soportada, **documentar la restricción** en el fichero y registrar el check `migrations has-pending-model-changes` para CI.
- **Verificación**: build + suite en verde tras regeneración; nota documental si aplica la limitación EF.

#### AUD-07 / BK-A03 — Pinning de algoritmos JWT ausente (`ValidAlgorithms`)
- **Severidad**: INFO · **Confianza**: sospecha (mitigación estructural ya existe: clave RSA única en el resolver)
- **Decisión**: **FIXED (en curso)** — backend-implementer: `ValidAlgorithms = ["RS256"]` en ambos `TokenValidationParameters` + test de contrato (token con `alg` distinto ⇒ 401). Defensa en profundidad gratuita.

### DEFERRED (con justificación y responsable)

- **BK-02 / BK-06 / BK-A01 (rate-limit por IP detrás de proxy, bucket `"unknown"`, gancho Redis ausente)** — **DEFERRED a la spec de despliegue** (junto a F-03 ya aprobado como requisito de despliegue: Redis). Justificación: requieren topología real no verificable desde el repo; BK-A01 registra como parte de este ítem la **corrección del comentario engañoso** de `InfrastructureServiceCollectionExtensions.cs:284` (se incluye en la ola backend por ser trivial) y la documentación explícita del requisito. Responsable: orquestador/spec de despliegue. `PENDING_DYNAMIC_TEST` asociado.
- **BK-07 / DB-03 (escritura de auditoría no atómica con el commit)** — **DEFERRED con decisión justificada**: la ventana de fallo es estrecha y el comportamiento actual es loud (el cliente recibe error y no un éxito silencioso); el refactor de atomicidad global toca el patrón `AuditingBehavior` heredado de 002 (riesgo de regresión fuera del alcance de 003). Registrado como deuda para la spec de fiabilidad/auditoría (outbox o registro dentro del commit único) — revisar en 004. Justificación registrada por: orquestador. No es crítico ni alto: no bloquea archivo (§16).
- **BK-05 / WB-03 (degradación silenciosa de `X-Total-Count`)** — SUGERENCIA de madurez; sin impacto de seguridad (F-06 acota la extracción). Pendiente como mejora.
- **WB-02 (guard `RequireAuth` a nivel de shell)** — mejora estructural futura; hoy sin riesgo real (backend autoritativo). Registrar para el siguiente feature web.
- **WB-04/WB-05 (CSRF cookie / CSP y cabeceras de proxy)** — verificación dinámica/atribución a despliegue; `PENDING_DYNAMIC_TEST`.
- **BK-A02 (rotación de claves JWT)** — deuda de plataforma documentada (impacto acotado por access 15m); para spec de plataforma.
- **DB-04 (organización-semilla embebida en migración sin gate)** — SUGERENCIA: decidir en la próxima migración (mover a bootstrap gateado o reservar slug); sin credenciales expuestas.
- **DB-05 / DB-06 / DB-07, S-1..S-3** — defensa en profundidad/madurez: registro tipado de entidades globales, endurecimiento del escáner (Roslyn), clave alterna compuesta futura, vincular F-04↔BK-01 en 009, partición `"unknown"`, truncado de diff JSON-safe.

### Estado de los residuales previos (confirmados por la auditoría)
- IMP-01 FIXED (verificado `EfOrganizationRepository.cs:126-157`) · IMP-02 FIXED (`Program.cs:182-191`) · IMP-03 ACCEPTED (`Organization.cs:112-136`) · F-04 ACCEPTED (mitigación parcial por rate-limit — el auditor señala el vínculo con BK-01: la corrección de BK-01 restaura el coste del oráculo) · F-08 DEFERRED a 004.

#### Re-auditoría de los fixes (2026-12-11) — veredicto global: **APROBADA PARA CIERRE DE T9**

Verificación independiente (coordinador, solo lectura) de los 8 ítems, con evidencia archivo:línea y tests que ejercitan el escenario original de cada hallazgo:

| Ítem | Veredicto | Evidencia clave |
|---|---|---|
| BK-01 | **FIXED VERIFICADO** | 64 `SemaphoreSlim` a rayas (partición estable, sin crecimiento por nº de claves), RMW íntegro en sección crítica, `finally` incondicional, sin lock anidado; test concurrente 24 tareas con verificación de lost updates. Garantía estructural + test discriminante suficiente (rojo estocástico irreproducible, aceptado). Multi-instancia sigue en F-03/DEFERRED. |
| BK-03 | **FIXED VERIFICADO** | Revocación solo en transición efectiva (no-ops/ChangeRole/fallo de dominio excluidos); **mismo commit** verificado estructuralmente (store sin SaveChanges propio, único commit en `ManageUserCommand.cs:173`, H3); test integración desactivar→reactivar→refresh sigue `401 TokenReused`; revalidación de membership en `RefreshCommand.cs:90-102` intacta como segunda capa. Cambio de contrato 403→401 aceptado. |
| BK-08 | **FIXED VERIFICADO** | LogError con traceId + **solo tipo de excepción** (sin PII), decisión 403 intacta; test negativo evita ruido en denegaciones legítimas. |
| BK-A03 | **FIXED VERIFICADO** | Constante idéntica a la de las `SigningCredentials` (coherencia por compilación); test con token forjado PS256, misma clave ⇒ rechazado en ambos lados. |
| S-3 | **FIXED VERIFICADO** | Cap 512 por valor + marcador `{"diffTruncated:true}` ⇒ límite ≤2048 incondicional, JSON siempre parseable, manejo de surrogados. |
| WB-01 | **FIXED VERIFICADO** | Purga en los únicos dos finales de sesión (logout vía `session-ended`, expiración); `sessionId` anulado en todos los caminos de cierre y nuevo en cada login; keys `['users', sessionId, filters]`; comentario real; test RTL con fetch de B diferido verifica no-fuga en DOM **y** en caché + aislamiento por key verificado por separado. |
| DB-02 | **FIXED VERIFICADO** | Filtro explícito en `FixedfyDbContext.cs:100-101` enraizado en `CurrentTenantId` (propiedad del contexto — justificación de congelación del modelo compartido verificada), guarda nullable CR-P1 necesaria (sin ella el camino sin-tenant devolvería TODAS las huérfanas); `GetQueryFilter() is not null` + test dual-perspectiva con huérfanas; escritura intacta; `RefreshToken` sin filtro = estado preexistente fuera del alcance. |
| DB-01 + incidente | **FIXED VERIFICADO** | Integridad de los ficheros reconstruidos verificada pieza a pieze: `DropColumn` único, orden correcto de 3 migraciones, ProductVersion 8.0.11, **cero anotaciones Npgsql** (solo en el comentario documental), remarks H5 intactos, snapshot provider-neutral; bloque documental anti-regeneración completo y cross-referenciado. Diagnóstico EF confirmado: el check `has-pending-model-changes` es gate de esquema pero NO detecta pérdida de filtros (el control real son los tests de aislamiento). |

**Hallazgos nuevos de la re-auditoría (no bloqueantes):**
- **N-1 (INFO)** — `EfRefreshTokenStore.cs:30` instancia `new SystemDateTimeProvider()` en vez de recibir `IDateTimeProvider` por inyección. **Decisión: DEFERRED** — código preexistente de 002 fuera del delta de 003; higiene §4 para la siguiente pasada (004). Justificación: evitar regresión post-verificación por un cambio cosmético fuera de alcance. Responsable: orquestador/spec 004.
- **N-2 (SUGERENCIA)** — `gcTime` corto en `query-client.ts` como refuerzo adicional; sin ventana explotable hoy (purga en ambos finales + keys por sessionId). Registrado en PENDING_DYNAMIC_TEST #5.

**Observación operativa (CORREGIDA 2026-12-11)**: la re-auditoría afirmó que no existía pipeline CI — **incorrecto**: sí existe `.github/workflows/ci.yml` (el directorio está oculto y no fue inspeccionado), con job `backend-integration-dual-db` (Postgres 16 + SQL Server 2022, `dotnet test --filter "Requires=docker"`). En consecuencia: (a) el paso `dotnet ef migrations has-pending-model-changes` se materializa en el workflow (recomendación del database-auditor); (b) la confirmación de la batería dual-BD **quedó cerrada el mismo día**: run `48794987352` del PR #5 en verde con 47/47 tests dual-BD (pipeline completo 7/7) — ver ítem 4 de `PENDING_DYNAMIC_TEST`; (c) lección de método: las auditorías de solo lectura deben inspeccionar rutas ocultas (`.github/**`).

## PENDING_DYNAMIC_TEST (nunca PASS)
1. Efectividad real de rate-limits (concurrencia real, proxy, multi-instancia/Redis — F-03, incluye BK-01).
2. DAST sobre `/api/v1/organizations`, `/api/v1/users*` y el gate (incl. manipulación de estado cliente).
3. Prueba de desactivado→reactivado con refresh previo (tras AUD-02 fix, debe seguir 403).
4. ~~**CI dual-BD**: confirmación pendiente~~ → **CERRADA 2026-12-11**: PR #5, run `48794987352`, job `backend integración (Postgres + SQL Server)` en verde con `Failed: 0, Passed: 47` (Infrastructure 10 + Api 37) en Postgres 16 + SQL Server 2022; pipeline completo 7/7. Sigue abierto el resto (DAST, multi-instancia/Redis).
5. Timing side-channels del login (CO-007), CSRF cookie, cabeceras CSP/HSTS de proxy, `gcTime` real del caché web.

### NOT_VERIFIABLE (nunca PASS)
1. CIS Benchmark SQL Server / PostgreSQL (TDE, cuentas, backups/DR, retención).
2. Cadena de suministro en build (license-check declarado; ejecución no verificada) + CVEs de dependencias (`npm audit`/SCA en CI).
3. Secretos de despliegue (PEM en KeyVault, connection strings) y permisos del PEM sandbox en hosts dev.

## Hallazgos de implementación (pre-auditoría, T6 — 2026-12-11)

### IMP-01 — 500 en carrera de slug/email vía pipeline MediatR
- **Requisito**: F-05/H13 (constraint único como árbitro → `409 SlugTaken`, nunca 500) · F-01/H9 (`409 EmailNotAvailable`).
- **Evidencia**: test de carrera a nivel API (`TenancyIsolationNegativeTests` offline + `TenancyNegativeDualDatabaseTests` dual-BD). Causa: tras violación de unicidad, el save de auditoría posterior (`AuditingBehavior` → `EfAuditLogger` sobre el mismo `DbContext` scoped) reintentaba los INSERT `Added` rechazados del change tracker.
- **Decisión**: **FIXED** (backend-implementer, 2026-12-11).
- **Corrección**: `backend/src/Fixedfy.Infrastructure/Persistence/Repositories/EfOrganizationRepository.SaveChangesAsync` desacopla del change tracker las entidades `Added` pendientes al traducir la violación de unicidad (la transacción única hizo rollback íntegro).
- **Verificación**: carrera de slug → exactamente un 201 + un 409, nunca 500, en offline (3 ejecuciones estables) y dual-BD (ambos motores). Sufragado por F-05/H13/F-01. Re-auditable en T9.

### IMP-02 — Comentario desalineado en seam de `Program.cs` (~línea 185)
- **Requisito**: C-01/H6 (fallback policy deny-by-default).
- **Evidencia**: el comentario de `/__test-only/fallback-deny` dice «anónimo ⇒ 403», pero el contrato observable es **401 challenge**. Sin cambio de comportamiento: la denegación fail-closed está intacta y testada (`FallbackDeny_*`).
- **Decisión**: **FIXED (menor)** — backend-implementer, 2026-12-11.
- **Verificación**: ✅ RESUELTO — comentario actualizado en `backend/src/Fixedfy.Api/Program.cs` (líneas 182–191): autenticado ⇒ 403 (Forbid, ProblemDetails vía `TenancyAuthorizationResultHandler`); anónimo ⇒ 401 challenge; fail-closed referenciado a `FallbackDeny_AuthenticatedUserWithoutExplicitPolicy_Returns403` y `FallbackDeny_AnonymousRequest_IsDeniedWithChallenge401WithoutExecutingEndpoint`. Compilación 0 errores, 554/554 offline en verde, `dotnet format` limpio, sin cambios de código (solo comentario).

### IMP-03 — `422 LastActiveAdmin` inalcanzable por HTTP con actor legítimo (alcance H11)
- **Requisito**: US-5 / H11 (último admin sobre la combinación resultante).
- **Evidencia**: el actor de `User:Manage` es siempre admin activo de la org; una autodesactivación/autobajada de rol cae antes en `409 SelfManagement`; con dos admins, degradar uno deja otro activo → 200.
- **Decisión**: **ACCEPTED (desviación documentada, sin hueco de seguridad)** — desarrollo-orchestrator, 2026-12-11.
- **Justificación**: el invariante permanece protegido en Domain (`Organization`) y Application (`ManageUserCommand`, unit tests verdes de T1/T3), donde vive la regla (AGENTS §2); la capa API lo ejercita en el caso válido. El 422 queda disponible para actores futuros (p. ej. hooks, migraciones de rol en lote, 009) sin coste adicional.
- **Verificación**: unit tests de invariantes (T1) + handlers (T3) en verde; caso válido 200 a nivel API en `TenancyIsolationNegativeTests`.
- **Nota**: referenciar en `design.md`/spec si se define un camino futuro que lo haga alcanzable por HTTP.

## Pendientes de registro por T9 (recordatorio)
- `PENDING_DYNAMIC_TEST`: efectividad de rate-limits multi-instancia (Redis como requisito de despliegue, F-03), DAST.
- `NOT_VERIFIABLE`: CIS Benchmarks de motores (SQL Server / PostgreSQL).
- Contraste de IDs exactos ASVS 5.0.0 pendiente (security-architect antes de AUD-01).
