# Triage de hallazgos — identity-2fa-rgpd (spec 004) · AUD-01 (T12)

> Triage del orquestador sobre los informes de los 4 subauditores + coordinador (2026-12-15).
> **Re-check de correcciones (2026-12-15, misma fecha)**: los 5 fixes ACCEPTED ejecutados y verificados por el lote backend (908/896+12 offline · dual-BD real 55/55 Api + 16/16 Infrastructure por motor · format limpio · sin cambios de contratos públicos) y el fix móvil (120/120, ratio 4,77:1). Evidencia: commits del lote de fixes y mapeo fix→criterio del auditor en el informe del implementador.
> Disposiciones: ACCEPTED (fix), DEFERRED (aplazado con justificación), REJECTED, FALSE_POSITIVE, NEEDS_INVESTIGATION.
> Regla: AVISO necesita corrección o decisión justificada; SUGERENCIA puede quedar como backlog.

## AVISOS

| ID | Origen | Disposición | Justificación / acción | Responsable | Verificación |
|---|---|---|---|---|---|
| **DB-A-01** | database | **ACCEPTED → FIXED ✅** | Fix de 1 línea (`GetByIdWithTwoFactorStateAsync`) + test dual-BD `RetentionTick_TwoFactorCandidate_RemovesChildRows_AndIsIdempotent_OnRealEngine` en **Postgres y SQL Server reales**: filas hijas pre-tick verificadas, **0 post-tick**, `IsAnonymized=true`, segundo tick NoOp. | `backend-implementer` | ✅ dual-BD real 2/2 motores |
| **BE-A-03** | backend | **ACCEPTED → FIXED ✅** | Deny-list: `EncryptionKeyParser.DevelopmentRepositoryKey` + validador con entorno; test de composición `Host_ProductionWithRepositoryDevelopmentKey_FailsStartup` (Production+clave-dev ⇒ arranque falla) + positivo Production intacto + 6 tests del validador. Nota: `FixedfyApiFactory` usa `NonSandboxTestEncryptionKey` para hosts no-sandbox. | `backend-implementer` | ✅ test de composición |
| **BE-A-01** | backend | **ACCEPTED → FIXED ✅** | Rama `!user.IsActive` del login ejecuta dummy verify + spy: `IPasswordHasher.Verify` exactamente 1 vez en las 3 ramas 401 (inactivo contra hash señuelo, contraseña errónea contra hash real). Timing real: PENDING_DYNAMIC_TEST. | `backend-implementer` | ✅ spy test |
| **MW-A-01** | móvil | **ACCEPTED → FIXED ✅** | `primary` → `#1673D1` (ratio **4,77:1**, barrido de 8 azules, el más fiel a la identidad que supera AA) + **gate de contraste permanente** (10 tests, fórmula WCAG) en `theme-contrast.test.ts`. Pantallas: cero cambios (consumen el token). | `mobile-implementer` | ✅ 120/120 + gate |
| **BE-A-02** | backend | **ACCEPTED → FIXED ✅ (docs)** | Mapping fila 1 anotado con la excepción S-10 (aprobada por el usuario 2026-12-12; mitigaciones y referencia a design §D5). El hardening "rechazar reuso en ventana" queda como backlog (015). | orquestador (docs) | ✅ gate CI (IDs intactos) |
| **BE-A-04** | backend | **DEFERRED** | Deuda heredada F-03 de 003 (rate-limiter en memoria). Condición documentada: **no escalar horizontalmente en producción** sin limiter compartido (Redis OSS u otro §9); `deploy/README.md` + README registrarán la restricción (nota de una línea en T13/PR). `FailedCount` del challenge es en BD (conserva el lockout). Ventana de revisión: antes del primer despliegue multi-instancia. | orquestador (docs) + revisión en 015 | PENDING_DYNAMIC_TEST (topología) |
| **DB-A-02** | database | **ACCEPTED → FIXED ✅ (opción a)** | (a) Traducción filtrada por `Entries` (conflicto de `RefreshToken.Version` re-lanza la original — test SQLite con 2 contextos) + try/catch por candidato en el tick (colisión en 1º candidato → Skipped=1, Anonymized=1). Residuo declarado: un conflicto real de refresh dentro del lote aborta ese tick (reintento en el ciclo siguiente, ≤6 h) — dentro del margen aceptado. | `backend-implementer` | ✅ 2 tests (colisión forzada + no-traducción) |
| **BE-A-05** | backend | **ACCEPTED → FIXED ✅** | `ChallengeHashMatches`: hex→bytes + `CryptographicOperations.FixedTimeEquals`, fail-closed; aplicado en el lookup y en el reintento H-06. | `backend-implementer` | ✅ tests del lookup sin cambio |

## SUGERENCIAS (backlog — todas DEFERRED salvo indicación)

| ID | Disposición | Nota |
|---|---|---|
| BE-A-05 | **FIXED** (incluido en el lote aprobado — ver AVISOS) | — |
| BE-A-06, DB-A-03, DB-A-04, DB-A-05, DB-A-06, WW-A-01…07, MW-A-02, MW-A-03, TR-01, TR-03 | DEFERRED | Backlog documentado con fichero/líneas en los informes; revisión en 015 (release-hardening) o specs futuras. MW-A-03 es decisión de producto (FLAG_SECURE). WW-A-06 con test de contraste web↔OpenAPI recomendado en 015. |
| TR-02 | ACCEPTED (cubierto por BE-A-03 + deploy/README) | Misma raíz que BE-A-03. |

## Registro de limitaciones de la auditoría (invariantes)

- Análisis estático únicamente; no certifica cumplimiento ASVS/MASVS.
- Nativo móvil (manifests, Keychain/Keystore, cookie jar, capturas) = `NOT_VERIFIABLE (NATIVO)`.
- CIS/TDE/backups de motores = `NOT_VERIFIABLE` (auditoría de despliegue).
- Cobertura declarada por componente en `security-audit-report.md` §1 (exclusiones listadas por auditor).
- PENDING_DYNAMIC_TEST consolidado en `verification-report.md` + informes de subauditoría; nunca PASS.

## Pendientes de archivo (T13)
1. ~~Fixes ACCEPTED ejecutados y en verde~~ ✅ **COMPLETADO 2026-12-15** (re-check de los 7 fixes arriba; lote backend 908/908 offline + dual 55/55+16/16 por motor; móvil 120/120; sin cambios de contratos públicos).
2. **CI remoto en verde (push/PR)** — única pendiente operativa.
3. ~~Decisión del usuario sobre DB-A-02 y BE-A-05~~ ✅ (opción a + incluido).
