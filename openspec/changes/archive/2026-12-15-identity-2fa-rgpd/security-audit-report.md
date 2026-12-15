# Informe de auditoría OWASP consolidado — identity-2fa-rgpd (spec 004)

> **AUD-01 / T12** · 2026-12-15 · Método: análisis estático de solo lectura (subauditores por componente lanzados por el orquestador + coordinador). Baseline v1.1: ASVS 5.0.0 L2 + refuerzos; MAS-L2+P. IDs contrastados por CI-01 (`asvs-id-mapping.md`, fuentes vendidas).
> **Limitación declarada (invariante de gobierno)**: análisis estático; nada de esto es certificación ni pentest. Lo dinámico queda en `PENDING_DYNAMIC_TEST`/`NOT_VERIFIABLE` y nunca cuenta como PASS.

## 1. Cobertura real de la auditoría

| Componente | Cobertura | Auditor |
|---|---|---|
| Backend API + Application (wiring, endpoints, gates, rate-limits, logs, headers, timing) | Completa | `owasp-backend-auditor` |
| Persistencia (migración, configs EF, repos, job, IgnoreQueryFilters) | Alta (exclusiones declaradas: DevSeedRunner interno, TenantModelConvention completo, deploy/) | `owasp-database-auditor` |
| Web (features 2FA/privacy, modales, gates, store, XSS) | Completa del scope 004 | `owasp-web-auditor` |
| Móvil (capa JS/TS: challenge, auth-api, session-store, tema) | Completa de la capa JS/TS; **nativo (manifests, Keychain/Keystore, cookie jar) NOT_VERIFIABLE (NATIVO)** | `owasp-mobile-auditor` |
| Coordinación + criptografía, challenge/verify, matriz S-01, RGPD (primer pase) | ~60-70%, complementado por los subauditores | coordinador |

## 2. Recuento consolidado

| Severidad | Backend | Web | Móvil | Persistencia | Transversales | Total |
|---|---|---|---|---|---|---|
| CRÍTICOS | 0 | 0 | 0 | 0 | 0 | **0** |
| AVISOS | 4 (BE-A-01…04) | 0 | 1 (MW-A-01) | 2 (DB-A-01…02) | 0 | **7** |
| SUGERENCIAS | 2 (BE-A-05…06) | 7 (WW-A-01…07) | 2 (MW-A-02…03) | 4 (DB-A-03…06) | 3 (TR-01…03) | **18** |

**Ninguna vulnerabilidad crítica confirmada en ningún componente.** La postura global soporta el escrutinio estático L2 con defensa en profundidad real (deny-by-default, 401 uniforme sin oráculo, fail-closed, secretos solo en memoria en cliente, auditoría sin PII).

## 3. AVISOS (resumen; detalle en `security-triage.md`)

| ID | Resumen | Disposición propuesta |
|---|---|---|
| **DB-A-01** | El job de retención usa `GetByIdAsync` (sin Include) → `ClearTwoFactorState()` no ve las filas hijas → **códigos/challenges quedan huérfanos tras la anonimización** (incumple US-8/V14.2.7 y el contrato del propio repo). `DELETE /me` sí usa la variante correcta. | **FIX** (1 línea + test dual-BD de 0 filas hijas) |
| **BE-A-03** | Clave SOLO-DEV del repo **sin deny-list** fuera de sandbox: un error de operador la haría válida en Production (cifra secretos TOTP con clave pública). `ValidateOnStart` mitiga presencia, no identidad. | **FIX** (validador rechaza el valor dev fuera de sandbox + test de composición) |
| **BE-A-01** | Ecualización temporal incompleta: cuentas **inactivas** responden 401 rápido (sin dummy verify) → enumeración parcial del estado inactivo. | **FIX** (dummy verify en la rama inactiva + test spy) |
| **MW-A-01** | Contraste AA del botón primario móvil: `#FFFFFF` sobre `#208AEF` = 3,53:1 < 4,5:1 (AGENTS §5). | **FIX** (token en `theme.ts` + test de contraste) |
| **BE-A-02** | El mapping reclama "TOTP de un solo uso" (V6.5.x) pero la decisión S-10 aprobada no rechaza reuso en ventana ±1 → desviación con el mapping propio. | **FIX docs**: anotar la excepción S-10 en `asvs-id-mapping.md` (la decisión ya fue aprobada por el usuario) |
| **BE-A-04** | Rate-limiter en memoria (deuda heredada F-03 de 003): techos ×N réplicas tras LB. `FailedCount` del challenge sí es en BD. | **DEFERRED** (condición bloqueante documentada para escalar horizontal; deploy/README) |
| **DB-A-02** | Traducción batch-level de `DbUpdateConcurrencyException` + un fallo del job aborta el tick (hasta el ciclo siguiente; idempotencia mitiga). | **DECISIÓN** (fix pequeño por candidato vs. DEFERRED a 015) |

## 4. SUGERENCIAS (backlog; todas documentadas con fichero/líneas en los informes de subauditoría)

- **Backend**: BE-A-05 (`FixedTimeEquals` para el hash del challenge — inconsistencia menor con S-06), BE-A-06 (partición `unknown` sin IP).
- **Web**: WW-A-01 (`escapeValue:false` de i18next — riesgo latente), WW-A-02 (restauración de foco del modal), WW-A-03 (modales cerrables en vuelo), WW-A-04 (limpieza de campos inconsistente), WW-A-05 (portapapeles sin purga), WW-A-06 (exenciones web por sufijo — test de contraste con OpenAPI), WW-A-07 (enrolamiento en DOM sin auto-descarte).
- **Móvil**: MW-A-02 (auto-expiración local del challenge — UX), MW-A-03 (FLAG_SECURE/protección de captura — decisión de producto).
- **Persistencia**: DB-A-03 (árbitro del challenge único es la semántica DELETE de EF, no un índice — documentar), DB-A-04 (poda de challenges vencidos ausente, V14.2.7), DB-A-05 (escaneos sin acotar en job/ventana de auditoría en memoria — MVP OK), DB-A-06 (snapshot manual — riesgo de drift de modelo).
- **Transversales**: TR-01 (matching amplio de exenciones web), TR-02 (clave dev en repo — ver BE-A-03), TR-03 (sin acción).

## 5. Controles PASS con evidencia (estáticos)

Consolidados por componente en los informes de subauditoría (guardados en la sesión): backend ~25 controles (fallback policy C-01, matriz S-01 sin sobre-exenciones, JWT pinning, fail-fast de claves, 401 uniforme sin oráculo, challenge 256 bits solo-hash, rate-limits fail-closed, export sin secretos, auditoría sin PII con truncación JSON-safe, Serilog limpio, OpenAPI solo dev, self-service estricto, headers/HSTS/CORS/ForwardedHeaders fail-closed) · persistencia ~15 (aditividad, backfill determinista, longitudes correctas, tokens de concurrencia agnósticos, FKs Restrict/CASCADE correctas, H1 acotado con test guardián, filtro doble en permisos, sin N+1) · web ~14 (sin sinks XSS, secretos solo memoria, S-01 sincronizada, export sin estado, borrado dos pasos) · móvil ~12 (challenge efímero, sin logs, gate SecureStore, https en release, paridad i18n).

## 6. PENDING_DYNAMIC_TEST / NOT_VERIFIABLE (nunca PASS)

DAST de los endpoints nuevos · timing real (incl. BE-A-01) · reuso TOTP real en ventana (BE-A-02) · rate-limits multi-instancia · valor de `Identity__TwoFactor__EncryptionKey` en despliegue real (deny-list de BE-A-03 verificado en despliegue) · `KnownProxies` del proxy/LB real · TLS/HSTS observable · CIS de motores · TDE/backups/DR · cookie httpOnly en runtime nativo · Keychain/Keystore · teclado `oneTimeCode` real · capturas/backup nativo · gate 2FA end-to-end con TenantAdmin real · TTL real y expiración · Clipboard API real · trap de foco con lector de pantalla.

## 7. Veredicto

**Sin críticos.** El cambio soporta el escrutinio estático. **El archivo (T13) queda condicionado a**: (1) corrección de DB-A-01 (bloquea US-8 por el propio contrato), (2) decisión sobre BE-A-01/BE-A-03/MW-A-01 (recomendado: fix inmediato, baratos), (3) decisión BE-A-02 (mapping vs. implementación), (4) triage formal firmado, (5) CI remoto en verde (push/PR pendiente), (6) pruebas dinámicas registradas como deuda con ventana, nunca como PASS.
