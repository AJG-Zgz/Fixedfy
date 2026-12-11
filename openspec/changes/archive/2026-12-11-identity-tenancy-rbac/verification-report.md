# Informe de verificación: identity-tenancy-rbac (T8)

> Fecha: 2026-12-11 · Ejecutada por: development-orchestrator (skill `openspec-verify-change`)
> Entradas: proposal.md, deltas (`specs/identity/tenancy-rbac`, `specs/identity/user-auth`, `specs/multi-tenant-foundation`), design.md, tasks.md del cambio + `specs/003-identity-tenancy-rbac/` (fuente de verdad funcional)
> Método: lectura de artefactos + muestreo de evidencia en código (grep/read sobre `backend/src`, `frontend-web/src`) + resultados de suites reportados y confirmados por T5/T6/T7 (554/554 offline, 47/47 dual-BD con contenedores reales, 136/136 Vitest).

## Verification Report: identity-tenancy-rbac

### Summary
| Dimension    | Status |
|--------------|--------|
| Completeness | 9/12 tareas (T1–T7 + ARCH-01 + SEC-01). Las 3 restantes son el pipeline mismo: TEST-01 (esta verificación, en curso), AUD-01 (T9), ARCH-02 (T10) |
| Correctness  | 11/11 requirements (ADDED/MODIFIED) con evidencia de implementación; 1 desviación documentada (IMP-03, aceptada) |
| Coherence    | Design seguido (D1–D7, H1/H4/H6/H8/H11/H12, dos olas de migración); 1 desviación menor aceptada (nombre `DefaultMembershipResolver` retenido para el resolver real) |

### Evidencia por requirement (los deltas no contienen REMOVED ni RENAMED)

**Delta `identity/tenancy-rbac` (6 ADDED):**

1. **Provisioning self-service de organizaciones** — `ProvisionOrganizationCommand/Handler` (`backend/src/Fixedfy.Application.Identity/Commands/ProvisionOrganizationCommand.cs`, transacción única + rollback H3 en `TenancyTransactionalBoundaryTests`), `OrganizationEndpoints.cs` (201 sin Location), rate-limit con 409 consumiendo cuota (`Provision_SlugTakenAttempts_ConsumeQuotaAndSixthReturns429`, 429 + `Retry-After`), carrera de slug → un 201 + un 409 nunca 500 (offline + dual-BD, `EfOrganizationRepository` fix IMP-01). ✅
2. **Membership como única autoridad** — `DefaultMembershipResolver` (EF, lee `Memberships`, exento H1 por FQN documentado), login/refresh sin fallback a `User.TenantId` (F-02 verificado en T4), `403 NoActiveMembership` en login/refresh/change-password. ✅
3. **Autorización por políticas resueltas por BD** — catálogo `Authorization/Permissions.cs` (`User:List|Invite|Manage`), `AddFixedfyAuthorization` + `TenancyAuthorizationHandler` (`Fixedfy.Api/Authorization/TenancyAuthorizationHandler.cs`, resolver `EfMembershipPermissionsResolver`), fallback policy deny-by-default (C-01: testigo `FallbackDeny_*` 401/403), 403 por rol y revocación inmediata con token vivo (D5, tests `TenancyIsolationNegativeTests`). ✅
4. **Gestión de usuarios por TenantAdmin** — `ListUsersQuery`/`InviteUserCommand`/`ManageUserCommand` (≥1 campo, atómico, último admin sobre combinación resultante, `ChangeRole` válido en Invited), `UserEndpoints.cs`, `X-Total-Count`, clamp 100 (400 si ≤0), cross-tenant → 404, `409 SelfManagement`, `409 EmailNotAvailable` genérico dual-BD (F-01). ⚠️ Ver Warning W1 (IMP-03). ✅ con desviación aceptada
5. **Primer cambio de contraseña obligatorio** — gate como fallback policy + metadata, exenciones `me/change-password`/`auth/refresh`/`auth/logout`, `password-change-required` kebab-case, revocación de refresh al cambiar (tests `Gate_*` con endpoint real, C-02). ✅
6. **Auditoría de mutaciones de tenancy** — `AuditingBehavior` con las 6 acciones (+ variantes `Failed`), diff solo metadatos sin PII (H14). ✅

**Delta `identity/user-auth` (1 MODIFIED + 2 ADDED):**

7. **Derivación del tenant_id confiable (MODIFIED)** — `JwtTokenGenerator.TenantSlugClaim`, slug resuelto de BD en la emisión (H8, `LoginCommand.cs:158`), refresh revalida membership (`RefreshCommand.cs:91`, desactivada → `403 NoActiveMembership`). ✅
8. **Flag `password-change-required` en auth (ADDED)** — en `AuthResponse` de login/refresh (kebab-case), tests de 002/003. ✅
9. **Cambio de contraseña propia (ADDED)** — `ChangeOwnPasswordCommand` (Argon2id, política de VO), rate-limit 5/min por usuario **y por IP** (F-07, `ChangePassword_SixAttemptsPerMinute_Returns429WithRetryAfter`), `401` sin incrementar lockout de login, `400 WeakPassword` localizado. ✅

**Delta `multi-tenant-foundation` (1 MODIFIED + 1 ADDED):**

10. **Origen confiable del contexto de tenant (MODIFIED)** — `TenantHeaderConsistencyMiddleware` claim-vs-cabecera sin lookup por petición (H8), `JwtTenantContext` desde claims, sin confianza en identificadores del cliente. ✅
11. **Aislamiento observable entre organizaciones (ADDED)** — batería A-no-ve-B dual-BD (lista/invite/patch cruzado → vacío/404) con contenedores reales Postgres 16 + SQL Server 2022 (47/47, ambos motores); escáner de `IgnoreQueryFilters` con allowlist por **nombre de tipo completo** (4 tests nuevos H1, `IgnoreQueryFiltersConventionTests`). ✅

### Scenario coverage

Cobertura por tests mapeada 1:1 con los 26 escenarios de los tres deltas (unit + integración + negativos), con las siguientes excepciones registradas:

- **W1 (WARNING, aceptada)** — Escenario "Último admin protegido → 422" no es alcanzable por HTTP con actor legítimo (la autodesactivación cae antes en `409 SelfManagement`; con dos admins el resultado es 200). El invariante está protegido y probado en Domain/Application (T1/T3); caso válido 200 a nivel API. Triage: IMP-03 ACCEPTED en `security-triage.md`. No es hueco de seguridad: la protección del último admin es efectiva (fail-safe).
- Los escenarios de rate-limit verifican el contracto local; la **efectividad multi-instancia** queda como `PENDING_DYNAMIC_TEST` (diseño §14, F-03) — no cuenta como PASS y no es hueco de implementación.

### Coherence

- Decisiones de diseño D1–D7 seguidas; verificadas en código: transacción única (H3), snapshot único por petición (H12), guard sin lookup (H8), gate con exención por metadata (H6), dos olas de migración (`20261210113152_AddTenancySchema` → `20261210131449_RemoveUserTenantId`, orden correcto, H4/H5).
- **D2 (menor, aceptada)**: el provisional `DefaultMembershipResolver` de 002 no se eliminó; su nombre lo retiene el resolver real (EF, por membership) con documentación de sustitución y exención H1 in-code. Coherente con el espíritu de la decisión (T4 reportó "retirada" del provisional; el resultado observable es el correcto: ninguna lectura de `User.TenantId`).
- Patrones: nombres `Method_Scenario_Expected`, capas limpias (sin `DbContext` en Api/Application), kebab-case, ProblemDetails localizados ES/EN (paridad de `.resx` testada), web con api-client generado (hash sincronizado) y sin `any`/strings sin `t()`.
- Dependencias: cero nuevas (D7) → license-check intacto.

### Issues by Priority

**CRITICAL (bloquean archivo):**
1. Tareas de pipeline pendientes por diseño: TEST-01 (esta verificación — se cierra con este informe), AUD-01/T9 (auditoría OWASP), ARCH-02/T10 (archivo). Ninguna es un gap de implementación; el archivo permanece bloqueado hasta completarlas (correcto según §1/§11 de AGENTS y el flujo del cambio).

**WARNING (considerar):**
1. W1 — `422 LastActiveAdmin` inalcanzable por HTTP (IMP-03, aceptada y documentada en `security-triage.md`). Recomendación: ninguna acción en 003; revisar al definir caminos futuros (009) que la hagan alcanzable.
2. W2 — **CERRADA 2026-12-11 (PR #5, run `48794987352`)**: la batería dual-BD quedó confirmada en CI — job `backend integración (Postgres + SQL Server)` en verde con `Failed: 0, Passed: 47` (Infrastructure 10 + Api 37) sobre Postgres 16 + SQL Server 2022, idéntico a la ejecución local con contenedores. El job `backend (format · build · unit)` incluye ahora el gate de deriva de migraciones (`has-pending-model-changes`, «No changes…»). 7/7 jobs del pipeline en verde.
3. W3 — El `schema.ts` web se regeneró vía fixture determinista (`fixtures/swagger.sample.json`); el swagger real incluye `/api/v1/organizations`, fuera del fixture intencionadamente. Recomendación: reconciliar drift contra `/swagger/v1/swagger.json` real en el flujo CI (registro aceptado en T7).

**SUGGESTION:**
1. S1 — Revisar el naming del resolver (`DefaultMembershipResolver`) en una spec futura para alinear el nombre con su rol real (cosmético; documentado in-code).

### Not verified / No aplicable
- Ningún check omitido por falta de evidencia. Los checks de **efectividad dinámica** (DAST, rate-limits multi-instancia) y **CIS de motores** no son parte de esta verificación estática y están registrados como `PENDING_DYNAMIC_TEST`/`NOT_VERIFIABLE` para T9 — nunca contados como PASS.

### Final assessment
**No critical issues de implementación.** 3 warnings de proceso/registro (W1 aceptado, W2/W3 pendientes de CI que bloquean el archivo en T10) y 1 sugerencia. La implementación cubre los 11 requirements de los tres deltas con los 26 escenarios mapeados a tests en verde (backend 554 offline + 47/47 dual-BD real; web 136/136). El archivo (T10) permanece bloqueado hasta AUD-01 (T9) y CI en verde.
