# Triage de seguridad — identity-auth

- **Fecha consolidación**: 2026-12-04
- **Fuente**: revisión transversal limitada de `owasp-security-coordinator` + veredictos de `technical-architect` y `security-architect`.
- **Limitación**: los auditores especializados backend/web/móvil/BD no pudieron arrancar por región del modelo; el triage se apoya en la revisión estática del coordinador y la validación técnica/de seguridad.
- **Decisión de alcance del usuario (2026-12-04)**: corregir bloqueantes y mejoras baratas en 002; aplazar CO-002/CO-003 a 015 con decisión humana; documentar CO-005 como comportamiento estricto.
- **Regla**: ningún `NOT_VERIFIABLE` o `PENDING_DYNAMIC_TEST` se marca como `PASS`.

| ID | Severidad consolidada | Veredicto | Decisión | Owner / corrección | Prueba de cierre |
|---|---|---|---|---|---|
| OWASP-CO-001 | AVISO | Confirmado | **ACCEPTED** | Partición adicional solo-IP en login, sin fingerprint/captcha. | Test: 11 intentos desde misma IP con emails distintos ⇒ 429; regresión rate-limit/lockout. |
| OWASP-CO-002 | AVISO | Confirmado | **DEFERRED a 015** (aprobación humana 2026-12-04) | Requiere decisión de despliegue y dependencia Redis (AGENTS §9). | Documentar límite: lockout por cuenta es control primario; revisar en 015. |
| OWASP-CO-003 | AVISO | Confirmado | **DEFERRED a 015** (aprobación humana 2026-12-04) | Atómica real ligada a CO-002; sin Redis no se corrige de forma completa. | Revisión en 015 con control distribuido real. |
| OWASP-CO-004 | AVISO | Confirmado | **ACCEPTED — bloqueante** | Concurrency token/revocación condicional en `RefreshToken`; agrupar migración con CO-006/CO-010. | Test de carrera dual-BD: un solo 200 por token; colisión ⇒ `TokenReused`. |
| OWASP-CO-005 | AVISO | Confirmado | **ACCEPTED como comportamiento estricto** | Sin cambio de contrato: actualizar `design.md` para retirar la promesa no implementada de tolerancia multipestaña; se revisa en 015. | Documento y nota en verification-report; no implica prueba nueva. |
| OWASP-CO-006 | AVISO | Confirmado | **ACCEPTED — bloqueante** | Índice único global de `Email` en 002; login por tenant queda para 003. | Test dual-BD negativo: no permite email duplicado aunque `TenantId` sea null/distinto. |
| OWASP-CO-007 | AVISO | Confirmado | **ACCEPTED** | Dummy-hash Argon2id para usuario inexistente. | Test: usuario inexistente ejecuta verificación dummy antes de 401; cuerpo/detail sigue idéntico. |
| OWASP-CO-008 | SUGERENCIA | Confirmado (no vulnerabilidad) | **ACCEPTED (documentación)** | No parchear guard ni inventar claim; dejar constancia en artefactos de que 002 no emite `tenant_slug`. | Nota en design/tasks; re-evaluar contrato en 003. |
| OWASP-CO-009 | AVISO/SUGERENCIA | Confirmado técnicamente / control PASS | **ACCEPTED** | Forzar resolución de clave fuera de sandbox en el arranque (o check de firma en `/health/ready`). | Test de host Production sin PEM ⇒ arranque falla. |
| OWASP-CO-010 | AVISO | Confirmado | **ACCEPTED — bloqueante** | FK `RefreshTokens.UserId → Users.Id` con `Restrict`; agrupar migración con CO-004/CO-006. | Test dual-BD: insertar token con usuario inexistente falla; migración aplicable en ambos motores. |
| OWASP-CO-011 | AVISO | Confirmado | **ACCEPTED** | Truncar `User-Agent` a 512 y `diff` a 2048 en origen. | Test: UA >512 ⇒ login/refresh no 500 y audit/refresh persisten truncados. |
| OWASP-CO-S01 | SUGERENCIA | **FALSE_POSITIVE** | **FALSE_POSITIVE** | No hay `AllowCredentials` ni CORS credentialed. Restricción same-origin queda documentada en artefactos. | Nota de triage; no requiere código. |
| OWASP-CO-S02 | SUGERENCIA | Confirmado parcial | **ACCEPTED** | Añadir actor/tenant al audit de login fallido cuando el usuario existe; null para email inexistente. | Test: login fallido con usuario conocido ⇒ audit con actor/tenant; email inexistente ⇒ null. |
| OWASP-CO-S03 | SUGERENCIA | Confirmado | **ACCEPTED** | Emitir `iat` desde reloj inyectado. | Test: token contiene `iat` literal con `MapInboundClaims=false`. |

## Dependencias móviles

| ID | Severidad | Veredicto | Decisión | Owner / corrección | Prueba de cierre |
|---|---|---|---|---|---|
| MOB-DEP-001 | CRÍTICO | `cross-spawn` 7.0.0–7.0.6, GHSA-ghv9-86vm-4v8m + GHSA-m6qr-m48x-3xhh | **ACCEPTED / FIXED** | `npm update cross-spawn --package-lock-only --no-audit --no-fund` → 7.1.2, sin cambios en `package.json` ni bump SDK. | `npm audit --omit=dev`: 0 CRITICAL / 0 HIGH; 6/68 tests y license-gate verde. |
| MOB-DEP-002 | MODERADO | `glob` / `minimatch` en grafo móvil (20 hallazgos) | **DEFERRED a 015** (aprobación humana 2026-12-04) | Fix oficial requiere `--force` con breaking (`jest@30.4.2`, `expo@52.x`) o overrides fuera de rangos declarados. Responsable: usuario humano del proyecto; revisión en 015. | Evaluar dependencias y migración en 015; no declarar PASS. |
| MOB-DEP-003 | SUGERENCIA | Falta gate `npm audit --audit-level=high` en CI móvil | **DEFERRED a 015** (aprobación humana 2026-12-04) | Cambio de CI fuera del alcance de 8.6. Responsable: usuario humano del proyecto; revisión en 015. | Decidir gate y política de vulnerabilidades por severidad. |
| WEB-DEP-001 | HIGH | `react-router` HIGH en producción web (GHSA-wrjc-x8rr-h8h6 y otras) | **DEFERRED a 015** (aprobación humana 2026-12-04) | Fix recomendado breaking (`react-router-dom@7.18.7`). Responsable: usuario humano del proyecto; revisión en 015. | Plan de actualización breaking, regresión web y gate de advisories. |

## Bloqueantes de archivo por riesgo real

1. `OWASP-CO-004`: la rotación de refresh no está protegida bajo concurrencia.
2. `OWASP-CO-010` / `OWASP-CO-006`: la unicidad global de email que soporta la derivación de `tenant_id` no está garantizada por el esquema.

Ambos se corrigen en una única iteración de migración y deben validarse dual-BD.

## Aplazamientos autorizados

- `OWASP-CO-002` y `OWASP-CO-003` → spec 015. Aprobación humana registrada el 2026-12-04 con el alcance "Solo bloqueantes + baratas". Condición: revisar con control distribuido real y despliegue definido.
- No se autoriza ninguna aceptación de riesgo residual sin control primario documentado.

## Riesgo residual

- `OWASP-CO-005`: logout global ante refresh simultáneo entre pestañas se mantiene como comportamiento estricto en 002; se revisa en 015.
- E2E móvil en dispositivo y comportamiento real de cookies/SecureStore siguen `PENDING_DYNAMIC_TEST`.
- Configuración distribuida de Redis, TLS/proxy y CIS de motores siguen `NOT_VERIFIABLE`.
- `MOB-DEP-002`, `MOB-DEP-003` y `WEB-DEP-001`: deferidos a 015 por decisión humana el 2026-12-04, con responsable y revisión registrados. No son críticos confirmados del código de identidad.

## Re-auditoría formal de correcciones (2026-12-04)

Fuente: `owasp-security-coordinator`, análisis estático de solo lectura sobre código/migración/tests/artefactos. No re-ejecuta pruebas dinámicas.

| ID | Veredicto | Confianza | Nota |
|---|---|---|---|
| OWASP-CO-001 | PASS (estático) | ALTA | Partición solo-IP presente, sin bypass que anule el control. |
| OWASP-CO-004 | PASS | ALTA | Concurrency token, revocación condicional y carrera dual-BD verificada. |
| OWASP-CO-006 | PASS | ALTA | Unicidad global de email cerrada; re-verificar altas en 003. |
| OWASP-CO-007 | PASS | ALTA | Dummy-hash activo; matiz temporal en cuentas bloqueadas/inactivas queda como sugerencia. |
| OWASP-CO-009 | PASS | ALTA | Warmup fail-fast fuera de sandbox; config real de despliegue NOT_VERIFIABLE. |
| OWASP-CO-010 | PASS | ALTA | FK Restrict verificada en dual-BD; secuencia RGPD a revisar en 003/015. |
| OWASP-CO-011 | PASS | ALTA | Truncado UA/diff en origen y verificado en dual-BD. |
| OWASP-CO-S02 | PASS | ALTA | Actor/tenant en login fallido con usuario conocido; null para inexistente. |
| OWASP-CO-S03 | PASS | ALTA | `iat` literal con reloj inyectado. |
| MOB-DEP-001 | PASS estático | MEDIA | Fix lock-only; re-verificación de `npm ci`/`npm audit` en CI pendiente (MOB-DEP-003). |

**No se encontró bypass alternativo que anule los controles corregidos.**

### Residuales nuevos (fuera del alcance pedido)

| ID | Severidad | Descripción | Decisión |
|---|---|---|---|
| SEC-RES-001 | AVISO | `LogoutCommandHandler` no captura `RefreshTokenConcurrencyException` en carrera logout↔refresh ⇒ 500 puntual, sin doble uso de token (`LogoutCommand.cs:40,63`). | **ACCEPTED / corregido 2026-12-06** (tarea 8.10): logout idempotente, re-lectura + reintento acotado, re-throw en conflicto persistente; re-auditoría 8.11 PASS. |
| TOCTOU-1 | AVISO (nuevo, no regresivo) | Ventana en logout-all: si el INSERT del hijo de una rotación se confirma tras el último save exitoso, el hijo queda **activo** tras un 204; falta verificación post-guardado (`LogoutCommand.cs:145-160`, `RefreshCommand.cs:96,112-113`). | **ACCEPTED / corregido 2026-12-06** (tarea 8.12, decisión humana): condición de salida "0 tokens activos" verificada post-guardado vía nuevo `IRefreshTokenStore.GetActiveByUserAsync`, revoke+save adicional dentro de `MaxAllDevicesAttempts`, re-throw en agotamiento (nunca 204 con residuales); re-auditoría 8.13 PASS. |
| SEC-RES-002 | SUGERENCIA | `RevokeAllForUserAsync` no usa el `IDateTimeProvider` inyectado (`EfRefreshTokenStore.cs:28`). | Mejora de testeabilidad; sin impacto demostrado. |
| SEC-RES-003 | SUGERENCIA | `AuditingBehavior` hace una consulta extra por login fallido (`AuditingBehavior.cs:89-91`). | Optimización opcional. |
| SEC-RES-004 | SUGERENCIA | Matiz temporal de CO-007 para cuentas bloqueadas/inactivas conocidas (`LoginCommand.cs:110-118`). | Documentar o mitigar en 015. |
| GAP-T1 | SUGERENCIA | Test dual-BD individual no afirma que el hijo queda activo cuando el refresh gana (`AuthEndpointsDualDatabaseTests.cs:477-482`). | **ACCEPTED / corregido 2026-12-06** (tarea 8.12): `Assert.Null(child.RevokedAt)` añadido en rama refresh-ganó. |
| DOC-1 | SUGERENCIA | Comentario de `RevokeAllDevicesAsync` sobrenota la garantía ("el token nuevo acaba revocado también") (`LogoutCommand.cs:139-143`). | **ACCEPTED / corregido 2026-12-06** (tarea 8.12): XML doc reescrito con la garantía real condicionada al límite de intentos. |
| FID-1 | SUGERENCIA | El fake revierte todo el lote al fallar; EF solo desacopla entradas conflictivas (`Fakes.cs:108-143`). | **ACCEPTED / documentado 2026-12-06** (tarea 8.12): reversión del fake endurecida y tolerante a tokens post-snapshot; limitación registrada. |
| DISC-1 | Observación | Conteo real: 5 tests unitarios nuevos en 8.10, no 6. | Registrado; corrección aplicada en `tasks.md`. |

`SEC-RES-001` corregido y re-auditado (PASS, tarea 8.10/8.11). `TOCTOU-1` corregido y re-auditado (PASS, tarea 8.12/8.13, por decisión humana de corregir ahora). Residuales posteriores a 8.13: `R-1` (SUGERENCIA: ventana teórica tras la re-lectura de verificación, inherente a READ COMMITTED; mitigación futura con época/generación por usuario — candidato a 015), `R-2` (SUGERENCIA: precisar "no revocados" en comentario del puerto), `O-1` (cookie no borrada en ruta 500, cosmético), `O-2` (duplicado de `SEC-RES-002`). No queda ningún hallazgo AVISO sin corrección ni decisión registrada.
