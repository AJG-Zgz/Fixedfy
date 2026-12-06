# Auditoría transversal OWASP — identity-auth (coordinador)

- **Fecha**: 2026-12-03
- **Auditor**: `owasp-security-coordinator`
- **Naturaleza**: revisión transversal limitada, estrictamente estática. **No sustituye** a las auditorías especializadas de backend, web, móvil y BD.
- **Método**: lectura exclusiva. Sin edición, shell, pruebas dinámicas ni pentesting.
- **Estado de los auditores especializados**: no se recibieron informes. Los cuatro intentos quedaron bloqueados antes de arrancar (`Subagent depth limit reached`); además hubo fallos previos por restricción geográfica del modelo. No se inventó ningún resultado.
- **Referencias**: baseline local v1.1 y raíces oficiales OWASP incluidas en su §12. No se citan IDs concretos ASVS 5.0.0/MASVS/CIS porque no se contrastó el catálogo oficial completo ni la configuración real de los motores.

## Resumen

- Estado general: `NOT_VERIFIABLE` para el gate OWASP completo.
- Críticos confirmados: 0 en esta revisión limitada.
- Avisos: 11 (9 confirmados estáticamente, 2 sospechas técnicas).
- Sugerencias: 3.
- Limitaciones: sin dual-BD, sin concurrencia/carga, sin auditoría nativa móvil, sin infraestructura/TLS/Redis/Key Vault/backups/CIS.

## Hallazgos

| ID | Severidad | Componente | Resumen |
|---|---|---|---|
| OWASP-CO-001 | AVISO | Backend/API | Rate limit solo `IP+email`; rotación de emails permite bucket nuevo por petición y facilita spraying/consumo de recursos. |
| OWASP-CO-002 | AVISO | Backend/Infra | Caché en memoria siempre; en multiinstancia/reinicio el límite se multiplica o se pierde; no hay Redis. |
| OWASP-CO-003 | AVISO | Backend | Rate limiter read-modify-write no atómico; ráfagas concurrentes superan el límite. |
| OWASP-CO-004 | AVISO | Backend/BD | Refresh y lockout sin control de concurrencia: doble rotación posible y pérdida de incrementos de lockout. |
| OWASP-CO-005 | AVISO | Web/Backend | Bootstrap por pestaña puede provocar `TokenReused` y revocación en cascada global. |
| OWASP-CO-006 | AVISO | BD/Identity | Email único global no garantizado; índice compuesto nullable y `FirstOrDefault` no determinista. |
| OWASP-CO-007 | AVISO | Backend | Enumeración por timing: usuario inexistente no ejecuta Argon2id. |
| OWASP-CO-008 | AVISO | Backend | JWT no emite `tenant_slug`, pero middleware lo exige si se envía `X-Tenant-Slug`. |
| OWASP-CO-009 | AVISO | Backend/Config | Validación de clave JWT Production diferida; outage tardía en primer login. |
| OWASP-CO-010 | AVISO | BD/Identity | Sin FK usuario-refresh ni restricción de coherencia tenant. |
| OWASP-CO-011 | AVISO | Backend | User-Agent sin acotar puede romper la auditoría por longitud de columna. |
| OWASP-CO-S01 | SUGERENCIA | Backend/Web | CORS sin `AllowCredentials` frente a clientes con `credentials: include`. |
| OWASP-CO-S02 | SUGERENCIA | Backend | Audit de login fallido sin actor/tenant cuando el usuario existe. |
| OWASP-CO-S03 | SUGERENCIA | Backend | `iat` declarado en design/tasks pero no emitido. |

## Controles PASS estáticos

- Argon2id con sal aleatoria, parámetros OWASP y comparación en tiempo constante.
- JWT RS256 con validación de firma, emisor, audiencia y vigencia sin clock skew.
- Refresh tokens 32 bytes CSPRNG, hash SHA-256 e índice único.
- Cookie httpOnly, Secure, SameSite=Strict y path limitado.
- Logout autorizado con usuario/tenant derivados del token.
- Web: access token solo en memoria.
- Móvil: `expo-secure-store` aislado en `session-store`; refresh no persistido en JS.
- URLs de API con HTTPS fuera de desarrollo y sin credenciales embebidas.
- CORS defensivo sin wildcard ni `AllowAnyOrigin`.
- Cabeceras de seguridad configuradas.
- Validación FluentValidation y errores RFC7807.

## Controles no verificables / pendientes

- Informes de los cuatro auditores especializados.
- 4.1/4.2 dual-BD reales.
- Concurrencia de refresh, lockout y rate limiter.
- Timing y equilibrio de carga Argon2id.
- Comportamiento real de cookies/SecureStore en iOS/Android.
- Configuración nativa Android/iOS, deep links, biometría y respaldo de Keychain/Keystore.
- TLS, proxy inverso, forwarded headers y CORS en navegador real.
- Gestión/rotación de claves en Key Vault/KMS/HSM.
- Rate limiting distribuido real.
- Privilegios, cifrado, auditoría, backups y CIS de motores.
- License-check y advisories.
- Smoke Docker + curl.

## Valoración

- P0: ejecutar auditorías especializadas, dual-BD, license-check y smoke; re-auditar correcciones.
- P1: CO-001, CO-002, CO-003, CO-004, CO-005, CO-006, CO-007, CO-008.
- P2: CO-009, CO-010, CO-011, S01, S02, S03.

> Este informe no es certificación ni prueba de penetración.
