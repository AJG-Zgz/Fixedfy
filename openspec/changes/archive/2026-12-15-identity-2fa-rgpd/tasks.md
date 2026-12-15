# Tareas: identity-2fa-rgpd (spec 004)

> Espejo ejecutable de `specs/004-identity-2fa-rgpd/tasks.md` (T1–T13). Un único Owner por tarea; sin solapamiento de ficheros entre tareas paralelas.
> Marca `[x]` solo con test en verde (incluida dual-BD y aislamiento/auto-contención donde toca).

## Diseño y contratos

- [x] ARCH-01 Revisión de diseño por arquitecto técnico *(completada 2026-12-12: veredicto **APROBADO CON CAMBIOS**, H-01…H-18; H-01/H-03/H-04/H-05/H-07 de incorporación obligatoria — incorporados a design/spec/plan/tasks y deltas; registro en design §"Registro de hallazgos ARCH-01". Limitación declarada por el revisor: no llegó a leer web/móvil ni los deltas por límite de pasos — cubierto como prerequisito H-13 en WEB-01/MOB-01 y por esta incorporación del orquestador)*
  - Owner: technical-architect
  - Depends on: none
  - Scope: `openspec/changes/identity-2fa-rgpd/design.md`, `specs/004-*/plan.md` (solo lectura)
  - Acceptance: veredicto APROBADO CON CAMBIOS (H-01…H-18); cambios incorporados a design/spec/plan/tasks antes de BE/DB. ✔

- [x] SEC-01 Revisión de diseño de seguridad (Security Design Gate) *(completada 2026-12-12: veredicto **GATE SUPERADO CON CAMBIOS**, S-01…S-13; S-01…S-05 obligatorios incorporados a design/spec/plan/tasks y deltas — S-01 deadlock corregido, S-02 columnas IP/UA, S-03 re-validación del job, S-04 backfill adoptado (opción conservadora, señalada al usuario), S-05 consumo atómico; S-06…S-13 como criterios y decisiones documentadas. Limitación declarada: sin acceso al texto publicado de ASVS 5.0.0/MASWE — los IDs quedan **pendientes de contraste humano/CI** como prerrequisito explícito de AUD-01; de MASVS v2 solo categorías)*
  - Owner: security-architect
  - Depends on: ARCH-01
  - Scope: threat model, challenge opaco, criptografía (AES-GCM/TOTP/recovery), rate-limits, RGPD, job de retención (solo lectura)
  - Acceptance: veredicto GATE SUPERADO (o con cambios incorporados); IDs ASVS 5.0.0/MAS contrastados como prerrequisito de AUD-01; ninguna decisión crítica sin resolver antes de implementar. ✔ (IDs: contraste pendiente, registrado)

## Persistencia

- [x] DB-01 Migración aditiva `AddTwoFactorAndRetention` (T2) — ✅ **COMPLETADO 2026-12-14** *(132/132 offline Infrastructure + 506/506 suite completa offline; gate de deriva "No changes"; format limpio; decisiones: converter usa `TwoFactorSecret.Value` nunca `ToString()`; `FailedCount` ES el concurrency token (patrón `RefreshToken.Version`); `UsedAt` concurrency token (`WHERE UsedAt IS NULL`); sin lazy loading → login no hidrata colecciones; FK Cascade en hijos; backfill S-04 con timestamp único por despliegue vía `UpdateData`. **Dual-BD: 16/16 PASS por motor ejecutado REAL en 2026-12-15 (BE-05), incluidos 3 bugs latentes de tests corregidos)***
  - Owner: database-implementer
  - Depends on: BE-01
  - Scope: `backend/src/Fixedfy.Infrastructure/Persistence/**` (Configurations, Migrations, DevSeedRunner) + `Fixedfy.Infrastructure.Tests`
  - Acceptance: aditiva (columnas nuevas en `Users`, tablas `RecoveryCodes`/`TwoFactorChallenges`, `Memberships.DeactivatedAt`, `AuditLogs.IpAddress/UserAgent` nullable); sin SQL específico de motor; seed sin cambios de datos; tests dual-BD (Postgres + SQL Server) escritos, pendientes de ejecución en CI.
  - Tests: migración dual-BD, índices/unique, filtros globales intactos, backfill, round-trip VO, concurrencia. ✔ (dual-BD pendiente de CI)

## Backend

- [x] BE-01 Domain: 2FA, anonimización y `DeactivatedAt` (T1) *(completado 2026-12-14: 165/165 Identity + 187/187 Domain en verde; build 0 warnings; format limpio; cobertura ~95% estimada por ramas — coverlet declarado como deuda CI; decisiones aceptadas en specs/004/tasks.md: `IsAnonymized`, reactivación limpia `DeactivatedAt`, `NoRecoveryCodes`, sin oráculo en `ConsumeRecoveryCode`)*
  - Owner: backend-implementer
  - Depends on: none
  - Scope: `backend/src/Fixedfy.Domain.Identity/**` + `backend/tests/Fixedfy.Domain.Identity.Tests/**`
  - Acceptance: `User` (enrolamiento/confirmación/desactivación/`Anonymize`), hijas `TwoFactorChallenge` (máx. 1 activo; 5 fallos) y `RecoveryCode` (10, un solo uso, concurrency token en T2), `Membership.DeactivatedAt` vía raíz, 8 eventos; Domain sin criptografía; cobertura ≥80%.
  - Tests: unit `Method_Scenario_Expected`; sin regresión de 002/003. ✔

- [x] BE-02 Application: puertos, comandos 2FA/privacidad y rama de login (T3) *(completado 2026-12-14: 731/731 offline incl. Api.Tests 204/204; format limpio; 9 handlers con PortGuards; entregas definitivas a BE-03/BE-04 en informe)*
  - Owner: backend-implementer
  - Depends on: DB-01
  - Scope: `backend/src/Fixedfy.Application.Identity/**` + tests
  - Acceptance: puertos `ISecretProtector`/`ITotpVerifier` (+ generadores ISP); comandos setup/activate/regenerate/disable/verify/export/delete/retención; `LoginCommand` con rama `two-factor-required` y challenge opaco; snapshot + `TwoFactorRequired` (evaluador en Application); rate-limits con particiones y techo IP; auditoría sin secretos/PII; sin DbContext en Application. ✔
  - Tests: 201/201 en su suite; regresión offline 731/731.

- [x] BE-03 Infrastructure: criptografía, repos y rate-limits (T4) *(completado 2026-12-14: 854/854 offline incl. Api.Tests 204; Infrastructure 255/255; format limpio; NOT_EXECUTED_DUAL_DB_LOCALLY; MediatR 12.4.1 añadida al csproj de Infrastructure — ya existente en backend, Apache-2.0; entregas a BE-04 documentadas)*
  - Owner: backend-implementer
  - Depends on: BE-02
  - Scope: `backend/src/Fixedfy.Infrastructure/**` + tests
  - Acceptance: `AesGcmSecretProtector` (clave externa validada al arranque, sin default), `Rfc6238TotpVerifier` (HMAC-SHA1, 6 dígitos, 30 s, ±1, reloj inyectable), Base32 RFC 4648, HMAC-SHA256 de recovery codes, repos EF, rate-limits (5/h, 10/15min, 3/h con partición usuario+IP); **sin dependencias NuGet nuevas**.
  - Tests: vectores RFC 6238, Base32, round-trip del protector. ✔

- [x] BE-04 Api: endpoints, gate extendido y contratos (T5) *(completado 2026-12-15: 890/890 offline incl. Api.Tests 240/240; format limpio; dual-BD pendiente CI; EncryptionKey SOLO-DEV documentada; hallazgo de dominio sobre `ApplyMemberChanges` reportado a T6)*
  - Owner: backend-implementer
  - Depends on: BE-03
  - Scope: `backend/src/Fixedfy.Api/**` (Endpoints, Setup/Authorization, Resources, Contracts) + tests
  - Acceptance: endpoints de spec §5; gate `TwoFactorRequired` (fallback policy + metadata, matriz D7/S-01, precedencia sobre password-gate); ProblemDetails ES/EN; Swagger con ejemplos; regresión completa de 002/003. ✔
  - Tests: 240/240 Api.Tests; 890/890 offline total.

- [x] BE-05 Seguridad negativa, aislamiento y job de retención (T6) *(completado 2026-12-15: offline 896/896; dual-BD REAL 53/53 Api + 16/16 Infrastructure por motor (Postgres 16 + SQL Server 2022); guardián H1 10/10; S-12 PASS sin scrub; cero fixes de producto; 3 bugs latentes de tests duales de T2 corregidos; observación AUD-01: `User.Deactivate()` sin llamador)*
  - Owner: backend-implementer
  - Depends on: BE-04
  - Scope: `backend/tests/Fixedfy.Api.Tests/**`, `Fixedfy.Infrastructure.Tests/**`, hosted service del job
  - Acceptance: verify usado/expirado/ajeno → `401` idéntico; 5 fallos → `403 TwoFactorLocked`; rate-limits smoke; export auto-contenido; anonimización transaccional con rollback forzado; placeholder sin PII; secretos ausentes de logs/auditoría; job con criterio estricto, idempotente y NoOp con flag off; exención H1 del escáner para la ruta del job.
  - Tests: batería negativa dual-BD en verde **(ejecutada real con contenedores)**; `dotnet format` limpio. ✔

## Web

- [x] WEB-00 Design tokens y componentes base (T7a, D10) *(completado 2026-12-15: 19 suites/304 tests; cobertura 94.7%; build CSS 18.36 kB; AA calculado por test; alias legacy preservado)*
  - Owner: web-implementer
  - Depends on: BE-04
  - Scope: `frontend-web/src/styles.css` + componentes de estilo reutilizables (sin dependencias nuevas)
  - Acceptance: identidad visual cohesionada (tokens + componentes botón/input/card/modal/tabla) con a11y §5 (labels, foco, contraste AA); sin estilos inline masivos; consumido por WEB-01/WEB-02. ✔
  - Tests: Vitest de clases aplicadas + calculo de contraste; license-check sin cambios.

- [x] WEB-01 2FA: setup, challenge y gate (T7) *(completado 2026-12-15: 24 suites/379 tests; lint 0; cobertura 92.7%; qrcode lazy; H-13 cumplido con patrón confirmado por lectura)*
  - Owner: web-implementer
  - Depends on: WEB-00
  - Scope: `frontend-web/src/features/auth/**` (+ two-factor), `i18n/locales/{es,en}.json`, `api-client/`, `styles.css`
  - Acceptance: setup con QR (`qrcode` MIT, declarada en plan), activación, códigos una sola vez, regenerar/desactivar; login en dos pasos; `TwoFactorGate` (403 → redirect); react-hook-form+zod; sin `any`/`fetch` suelto/strings sin `t()`; Vitest ≥70%; i18n-parity; `check:api-client` sincronizado; license-check.
  - Tests: Vitest+RTL del feature y del challenge.

- [x] WEB-02 Privacidad RGPD: export y borrado (T8) *(completado 2026-12-15: 28 suites/416 tests, 37 nuevos; feature al 100% lines/funcs; lint 0; Content-Disposition saneada como entrada no confiable)*
  - Owner: web-implementer
  - Depends on: WEB-01
  - Scope: `frontend-web/src/features/privacy/**` (nuevo), navegación, i18n
  - Acceptance: export descargable (blob, nombre de `Content-Disposition`); borrado con confirmación (password + código si 2FA), `422 LastActiveAdmin` visible, `204` → logout local; 429 con `Retry-After` traducido. ✔
  - Tests: Vitest+RTL del flujo completo; paridad i18n.

## Móvil

- [x] MOB-01 Challenge de login 2FA (T9) *(completado 2026-12-15: 110/110 Jest; typecheck/lint OK; fixture móvil sincronizado con delta 2FA de auth, augmentation eliminada, hash `5d0caa90…`; challenge anti-exposición en estado de pantalla)*
  - Owner: mobile-implementer
  - Depends on: BE-04
  - Scope: `mobile/src/screens/**`, `mobile/src/features/auth/**`, `mobile/src/i18n/locales/{es,en}.json`
  - Acceptance: `login-screen` maneja `two-factor-required` → `two-factor-challenge-screen` → tokens a `session-store`; challenge no persistido fuera del flujo; sin SecureStore fuera de `session-store`; i18n ES/EN. ✔
  - Tests: Jest del flujo login→challenge→sesión.

## Cierre, verificación y auditoría

- [x] TEST-01 Verificación spec↔código (openspec-verify-change) (T11) *(completada 2026-12-15: 9/9 requirements con evidencia, 42/42 escenarios mapeados a suites en verde; informe en `openspec/changes/identity-2fa-rgpd/verification-report.md`; sin críticos de implementación — pendientes AUD-01, ARCH-02 y confirmación CI remoto)*
  - Owner: development-orchestrator
  - Depends on: BE-05, WEB-02, MOB-01, T10 (docs)
  - Acceptance: requirements con evidencia; US-1…US-8 mapeados a tests en verde; informe en `verification-report.md`.

- [x] CI-01 Gate de CI de contraste de IDs OWASP (T14) *(completado 2026-12-14 — backend-implementer, informe verificado)*
  - Owner: backend-implementer
  - Depends on: none (prerrequisito bloqueante de AUD-01)
  - Scope: `.github/workflows/ci.yml` (paso nuevo) + `openspec/changes/identity-2fa-rgpd/asvs-id-mapping.md`
  - Acceptance: ✔ Job nuevo `owasp-id-gate` (8º; los 7 existentes intactos, YAML validado con PyYAML solo en temp); `scripts/asvs-id-gate.mjs` (Node stdlib, 0 deps, modo `--negative-test`); fuentes vendidas en `scripts/data/` con URL/tag/commit/fecha (`ASVS 5.0.0 @ v5.0.0_release` — 345 requisitos, `MASVS v2.1.0` — 24 controles/8 categorías, `MASWE @ 16bf1375…` — 78 debilidades; anti-falso-verde por mínimo de requisitos). **Contraste cerrado**: mapping de 004 con las 7 filas `CONFIRMADO` (aplicado por el orquestador — el implementador no podía escribir en `openspec/**` por permisos; contenido preparado y validado en verde en sandbox); verde real de sandbox + rojo real contra el repo antes de aplicar (7 violaciones = las 7 filas PENDIENTE); `--negative-test` rompe con IDs sintéticos ASVS/MASVS/MASWE, PENDIENTE y N-A sin justificación. Decisiones: vendor en repo (sin red en CI); prosa archivada excluida del escaneo (deuda para AUD-01); mappings legacy omitidos con aviso; N-A exige justificación.
  - Tests: gate verde en sandbox con este contenido; negativo en rojo (salidas en el informe); **NOT_VERIFIED_IN_REMOTE_CI** declarado (sin runner GitHub Actions desde el entorno — ejecutar en el PR cuando exista remoto).
  - **Nota para AUD-01 (hallazgo del implementador)**: el mapping archivado de 003 (`archive/2026-12-11-identity-tenancy-rbac/asvs-id-mapping.md`) afirma una numeración ASVS contradictoria con el CSV oficial (Autorización=V7, Sesiones=V6, Autenticación=V4, DoS=V5 — oficial: V8/V7/V6, y `V4.5` no existe en 5.0.0). Debe corregirse en el archivo antes de re-incluirlo en el escaneo del gate (decisión CI-01/T14 §2 del informe).

- [x] **T12 — Auditoría OWASP (coordinador + auditores por componente)** — Owner: `owasp-security-coordinator` — Depends: T11, **T14 (prerrequisito bloqueante)** — ✅ **COMPLETADO 2026-12-15** (coordinador + **4 subauditores lanzados por el orquestador** tras el límite de profundidad del coordinador; informe en `security-audit-report.md`: **0 críticos · 7 avisos · 18 sugerencias**; triage en `security-triage.md` con **7 fixes ACCEPTED ejecutados y verificados** — DB-A-01 dual-BD real 2/2 motores, BE-A-03, BE-A-01, MW-A-01 4,77:1, BE-A-02 docs, DB-A-02 opción a, BE-A-05; resultados post-fix: 908/908 offline + dual 55/55+16/16 por motor, móvil 120/120; re-check de hallazgos corregidos completo)

- [x] ARCH-02 Archivo del cambio (openspec-archive-change) (T13) *(completado 2026-12-15: CI remoto 8/8 en verde (PR #9) — incl. `backend-integration-dual-db` y `owasp-id-gate`; sync de specs: `identity/user-auth` (MODIFIED login + ADDED verify 2º factor), `identity/two-factor` y `identity/privacy` (nuevas, 9/9 `openspec validate --specs`); movido a `archive/2026-12-15-identity-2fa-rgpd/`)*
  - Owner: development-orchestrator
  - Depends on: AUD-01
  - Acceptance: criterios AGENTS §11; specs sincronizadas; sin críticos abiertos.
