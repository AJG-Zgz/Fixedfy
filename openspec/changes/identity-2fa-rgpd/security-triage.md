# Triage de hallazgos — identity-2fa-rgpd (spec 004) · AUD-01 (T12)

> Triage del orquestador sobre los informes de los 4 subauditores + coordinador (2026-12-15).
> Disposiciones: ACCEPTED (fix), DEFERRED (aplazado con justificación), REJECTED, FALSE_POSITIVE, NEEDS_INVESTIGATION.
> Regla: AVISO necesita corrección o decisión justificada; SUGERENCIA puede quedar como backlog.

## AVISOS

| ID | Origen | Disposición | Justificación / acción | Responsable | Verificación |
|---|---|---|---|---|---|
| **DB-A-01** | database | **ACCEPTED → FIX (bloqueante de US-8)** | `RetentionAnonymizationTickCommand.cs:115` usa `GetByIdAsync` (sin Include) — el propio `EfUserRepository` documenta que la anonimización REQUIERE `GetByIdWithTwoFactorStateAsync`. Corrección de 1 línea + test dual-BD: candidato con 2FA activada + códigos + challenge → tras tick, 0 filas en `RecoveryCodes`/`TwoFactorChallenges`. | `backend-implementer` | test dual-BD |
| **BE-A-03** | backend | **ACCEPTED → FIX** | Deny-list de la clave SOLO-DEV en `TwoFactorKeyOptionsValidator` fuera de sandbox (fail-fast) + test de composición Production+clave-dev ⇒ arranque falla. Coste bajo, cierra la única vía plausible de compromiso masivo del 2FA. | `backend-implementer` | test composición |
| **BE-A-01** | backend | **ACCEPTED → FIX** | Rama `!user.IsActive` del login ejecuta dummy verify (igual coste que las ramas 401 existentes) + test spy que afirma la llamada en las 3 ramas. Timing real: PENDING_DYNAMIC_TEST. | `backend-implementer` | test spy |
| **MW-A-01** | móvil | **ACCEPTED → FIX** | Oscurecer `primary` en `theme.ts` hasta ≥4,5:1 con `onPrimary` (AGENTS §5) + test de contraste (patrón web). | `mobile-implementer` | test de ratio |
| **BE-A-02** | backend | **ACCEPTED → FIX docs** | La decisión S-10 (sin rechazo de reuso en ventana) fue aprobada por el usuario el 2026-12-12; el mapping debe reflejar la excepción, no contradecirla: anotar fila 1 de `asvs-id-mapping.md` ("S-10: excepción consciente — no se rechaza reuso en ventana ±1; ver design.md §D5"). La alternativa (implementar rechazo de reuso) queda como backlog de hardening (ver sugerencia HB-01). | orquestador (docs) | gate CI (IDs intactos) |
| **BE-A-04** | backend | **DEFERRED** | Deuda heredada F-03 de 003 (rate-limiter en memoria). Condición documentada: **no escalar horizontalmente en producción** sin limiter compartido (Redis OSS u otro §9); `deploy/README.md` + README registrarán la restricción (nota de una línea en T13/PR). `FailedCount` del challenge es en BD (conserva el lockout). Ventana de revisión: antes del primer despliegue multi-instancia. | orquestador (docs) + revisión en 015 | PENDING_DYNAMIC_TEST (topología) |
| **DB-A-02** | database | **DECISIÓN DEL USUARIO** | Opciones: (a) fix pequeño — try/catch por candidato en el tick (un fallo no aborta el resto) y filtrado de `Entries` en la traducción de concurrencia; (b) DEFERRED a 015 (idempotencia mitiga; el retardo es ≤6 h). Recomendación: (a), coste bajo. | — | test de lote con colisión forzada |

## SUGERENCIAS (backlog — todas DEFERRED salvo indicación)

| ID | Disposición | Nota |
|---|---|---|
| BE-A-05 | ACCEPTED-lite → FIX opcional | `FixedTimeEquals` para el hash del challenge (coherencia con S-06); 3 líneas. Se incluye en el lote de fixes si el usuario lo aprueba. |
| BE-A-06, DB-A-03, DB-A-04, DB-A-05, DB-A-06, WW-A-01…07, MW-A-02, MW-A-03, TR-01, TR-03 | DEFERRED | Backlog documentado con fichero/líneas en los informes; revisión en 015 (release-hardening) o specs futuras. MW-A-03 es decisión de producto (FLAG_SECURE). WW-A-06 con test de contraste web↔OpenAPI recomendado en 015. |
| TR-02 | ACCEPTED (cubierto por BE-A-03 + deploy/README) | Misma raíz que BE-A-03. |

## Registro de limitaciones de la auditoría (invariantes)

- Análisis estático únicamente; no certifica cumplimiento ASVS/MASVS.
- Nativo móvil (manifests, Keychain/Keystore, cookie jar, capturas) = `NOT_VERIFIABLE (NATIVO)`.
- CIS/TDE/backups de motores = `NOT_VERIFIABLE` (auditoría de despliegue).
- Cobertura declarada por componente en `security-audit-report.md` §1 (exclusiones listadas por auditor).
- PENDING_DYNAMIC_TEST consolidado en `verification-report.md` + informes de subauditoría; nunca PASS.

## Pendientes de archivo (T13)
1. Fixes ACCEPTED ejecutados y en verde (incl. re-auditoría de los hallazgos corregidos — re-check puntual, no re-auditoría completa).
2. CI remoto en verde (push/PR).
3. Decisión del usuario sobre DB-A-02 y BE-A-05.
