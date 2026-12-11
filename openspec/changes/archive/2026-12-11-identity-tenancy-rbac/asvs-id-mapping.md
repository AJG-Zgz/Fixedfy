# Mapa de IDs ASVS 5.0.0 — identity-tenancy-rbac

> Origen: contraste de `security-architect` (2026-12-11), previo a AUD-01. Confianza: 🟢 alta (capítulo/sección) · 🔵 `NEEDS_VERIFICATION` (número de requisito exacto — **no citar** hasta contrastar con el artefacto oficial: release `v5.0.0` de `OWASP/ASVS`).
> Corrección estructural: el design original citaba numeración de ASVS 4.0.x. En 5.0.0: Autorización=V7, Sesiones=V6, Autenticación=V4, DoS/rate-limit=V5, Validación=V2, Criptografía=V8.

## Áreas del design

| Área | ASVS 5.0.0 | Confianza | Componente | Criterio (design/delta) |
|---|---|---|---|---|
| Control de acceso por política / deny-by-default | **V7 Authorization** (V7.1 design de authz; V7.2 general; V7.3 escalada; número exacto de deny-by-default 🔵) | 🟢 cap. / 🟡 sección | Api policies + fallback policy + gate | 403 por rol; endpoint sin política = inaccesible (C-01) |
| Decisión de authz por BD por petición (D5) | V7.x 🔵 | 🔵 | `IMembershipPermissionsResolver` | Privilegio revocado con token vivo → 403 |
| Aislamiento cross-tenant (lectura/escritura) | **V7 Authorization** — nivel de recurso/objeto (V7.2.x 🔵, V7.3.x 🔵; posible subsección multi-tenant V7.4/V7.5 🔵) | 🟢 cap. | Filtro global EF + handlers + guard | Batería A-no-ve-B dual-BD; cross-tenant → 404 |
| Sesiones (access 15m + refresh rotativo) | **V6 Session** | 🟢 cap. | JwtTokenGenerator + handlers | — |
| Terminación de sesión (cambio de contraseña, desactivación) | **V6.3 Session Termination** (número 🔵) | 🟡 | Refresh + ChangeOwnPassword | Revocación de refresh al cambiar contraseña |
| Tokens de sesión (rotación, reuso, revalidación) | V6.4.x 🔵 | 🔵 | Refresh handler (evento `TokenReused` modelado) | Desactivado → 403 NoActiveMembership en refresh |
| Validación de entrada | **V2 Validation and Business Logic** — V2.2 (número 🔵) | 🟢 cap. | FluentValidation + VOs | 400 localizado; `400 WeakPassword` |
| Política de contraseñas | **V4.1 Password Security** (números 🔵) | 🟡 | Domain `Password` VO | ≥8 + clases de caracteres; cambio obligatorio |
| Hash de credenciales | **V4.4 Credential Storage** (Argon2id; número 🔵; posibles L3 por parámetros 🔵) | 🟡 | Infrastructure hashing | Solo hash Argon2id; temporal nunca en claro |
| Cambio de credenciales | **V4.5 Credential Retrieval and Change** (número 🔵) | 🟡 | `me/change-password` + `InviteUser` | 401 sin lockout de login; `400 WeakPassword` |
| Rate limiting / anti-automatización | **V5 DoS Resistance** — V5.1 (números 🔵) | 🟢 cap. | Rate-limiter + techo pageSize | 429 + `Retry-After` (provisioning, change-password) |

## Controles añadidos por el contraste (design §Requisitos OWASP actualizado)

| Área | ASVS 5.0.0 | Confianza | Componente |
|---|---|---|---|
| Lógica de negocio / abuso de función (último admin, autogestión, anti-enumeración, carrera de slug) | **V2.3 Business Logic Security** (números 🔵) | 🟡 | Domain + Api |
| Claves de firma JWT RS256 (generación/rotación) | **V8 Cryptography** (números 🔵) | 🟢 cap. | JwtTokenGenerator + secretos |
| Auditoría de mutaciones de tenancy | capítulo de logging/auditoría **NEEDS_VERIFICATION a nivel de capítulo** (en 4.0 era V7) | 🔵 | AuditingBehavior / EfAuditLogger |
| Manejo de errores (RFC7807 sin stack traces, 404 no filtrante) | distribuido en 5.0.0 🔵 | 🔵 | Api + ProblemDetails |
| Protección de datos/PII (email, diff sin PII) | capítulo Data Protection 🔵 (¿V14?) | 🔵 | Application + Infrastructure (retención IP/UA → F-08, deuda 004) |
| Cadena de suministro (license-check) | **V10 Malicious Code** (cobertura exacta 🔵) | 🟢 cap. | CI license-check |
| API REST genérica (paginación, códigos) | capítulo API 🔵 (¿V12/V13?) | 🔵 | Api |

## Pendientes de contraste (método)

1. Todos los números de requisito de tercer nivel (Vx.y.z) de este informe provienen de conocimiento del modelo: **ninguno está verificado contra el texto oficial**.
2. Existencia/numeración de: subsección multi-tenant en V7, requisitos de refresh token en V6.4, secciones V7.1–V7.3, V6.3, V4.1/V4.4/V4.5, V5.1, V2.2/V2.3.
3. Ubicación en 5.0.0 de logging/auditoría, errores, protección de datos y capítulo API (V11–V14).
4. Fuente de contraste: release `v5.0.0` del repo oficial `OWASP/ASVS` (CSV/JSON) o TOC en `asvs.owasp.org`. Regla: un ID erróneo es peor que uno pendiente (`NEEDS_VERIFICATION`).
