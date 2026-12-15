# Propuesta: identity-2fa-rgpd (spec 004)

## Problema

Tras 003, la autenticación de Fixedfy se basa únicamente en contraseña + JWT/refresh rotativo. Un `TenantAdmin` comprometido puede administrar usuarios y datos de toda la organización, y el roadmap del MVP exige 2FA TOTP obligatorio para admins. Además, el RGPD exige derechos de acceso y supresión que no existen hoy (`GET /me/export`, `DELETE /me`), y los usuarios desactivados conservan sus datos personales indefinidamente (deuda de retención heredada de 003).

## Objetivos

1. **2FA TOTP** (RFC 6238) con activación self-service, códigos de recuperación de un solo uso y secreto cifrado en reposo (AES-256-GCM).
2. **Obligatoriedad para `TenantAdmin`**: gate `403 TwoFactorRequired` (patrón de 003) hasta activarlo; no desactivable por el propio admin.
3. **Login en dos pasos** con token de challenge opaco (5 min, un solo propósito) y `POST /auth/2fa/verify`.
4. **RGPD**: `GET /me/export` (JSON auto-contenido, solo datos del actor) y `DELETE /me` (anonimización transaccional preservando auditoría, invariante de último admin).
5. **Retención configurable**: job de fondo que anonimiza usuarios cuya única membership lleva `Deactivated` ≥ N días (`Retention:DeactivatedUsers`).

## No objetivos / fuera de alcance

- Recuperación de 2FA por el Admin (usuario sin dispositivo y sin códigos queda bloqueado en MVP; documentado).
- SSO/OIDC, SMS/email como factor, "recordar dispositivo", borrado de AuditLog.
- Retención configurable por tenant vía UI (evaluación en 015).
- Rotación de la clave de cifrado TOTP y de claves JWT (deuda de plataforma).
- Billing: nada de esta spec toca `IQuotaGuard`.

## Usuarios, actores y datos afectados

- **TenantAdmin** (2FA obligatorio, export y borrado propios), **Agent/Reporter** (2FA opcional), **job de retención** (actor de sistema), **anónimo** (sin cambios).
- **Datos personales/confidenciales**: email, hashes de contraseña, secreto TOTP (cifrado), códigos de recuperación (hash), metadatos de sesión, IP/UA de auditoría. El export incluye solo datos del propio actor; la anonimización sustituye el email por un placeholder irreversible.

## Componentes afectados

- **Backend**: `Fixedfy.Domain.Identity` (User, TwoFactorChallenge, RecoveryCode, Membership.DeactivatedAt, eventos), `Fixedfy.Application.Identity` (puertos ISecretProtector/ITotpVerifier, comandos 2FA/privacidad, rama de login, snapshot + `TwoFactorRequired`), `Fixedfy.Infrastructure` (AES-GCM, RFC 6238/Base32, repos, migración aditiva, job de retención), `Fixedfy.Api` (endpoints `me/2fa/*`, `auth/2fa/verify`, `me/export`, `DELETE /me`; gate extendido; ProblemDetails; Swagger).
- **Web**: setup 2FA (QR con `qrcode` MIT), challenge de login, gate `TwoFactorGate`, página privacidad (export + borrado).
- **Móvil**: solo challenge de login (pantalla de verificación); gestión 2FA y RGPD web-only (decisión D2).
- **Persistencia**: migración aditiva `AddTwoFactorAndRetention` + test dual-BD.

## Impacto de seguridad y privacidad

- **Datos personales/confidenciales**: email, secreto TOTP, códigos de recuperación, datos de exportación, datos de usuarios desactivados.
- **Activos y operaciones sensibles**: activación/desactivación de 2FA, verificación del segundo factor, exportación y supresión de datos, job de retención.
- **Threat scenarios iniciales**: fuerza bruta de códigos TOTP/recovery (mitigado con rate-limits + lockout de challenge); phishing del secreto en enrolamiento (se muestra una vez, nunca en logs/auditoría); reutilización de challenge consumido (inválido por BD); export como vector de exfiltración (auto-contenido, rate-limited, auditado); admin bloqueado por gate (allowlist explícita); anonimización parcial (transacción única con rollback probado).
- **Requisitos OWASP a evaluar**: ASVS 5.0.0 L2 (autenticación/criptografía/sesión/privacidad de datos); MAS-L2+P en el challenge móvil; CIS del motor en la migración. IDs exactos por contrastar en SEC-01; no se inventan.

## Compatibilidad, despliegue y reversión

- Cambios **no breaking** en `POST /api/v1/auth/login` (flag `two-factor-required` kebab-case); el resto son endpoints nuevos.
- Migración **aditiva** (una ola); sin datos de producción aún; dual-BD obligatoria.
- El flag `Identity:TwoFactor:EnforceForTenantAdmin` (default true; false en Development) evita romper el quickstart del README (seed admin sin 2FA).
- Reversión: revertir el PR (migración aditiva, sin datos dependientes).

## Decisiones abiertas

Ninguna bloqueante: D1–D4 aprobadas por el usuario (2026-12-12); D5–D9 de diseño en `design.md`. La spec `specs/004-identity-2fa-rgpd/spec.md` fue **aprobada por el usuario el 2026-12-12**. Pendiente solo el Security Design Gate (SEC-01, tras ARCH-01) antes de implementar.
