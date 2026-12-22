# Spec 002: identity-auth (login, JWT, refresh rotativo, lockout) — STUB DE TRAZABILIDAD

> **Nota (2026-12-22)**: la spec 002 se ejecutó **antes** de fijar la convención `specs/NNN-<feature>/` (usada desde 003 en adelante), por lo que no llegó a materializarse en este directorio. Su contenido funcional NO falta: vive en OpenSpec, que era entonces la capa única.

## Fuente de verdad

- **Spec principal (capability)**: `openspec/specs/identity/user-auth/spec.md` — login (Argon2id), JWT access 15m, refresh rotativo httpOnly 7d, lockout 5 intentos, rate-limit de login, endpoints `/api/v1/auth/*`.
- **Cambio archivado**: `openspec/changes/archive/2026-12-06-identity-auth/` — `proposal.md`, `design.md` (patrones fundacionales replicados por 003+), `tasks.md`, `verification-report.md`, `security-triage.md`.

## Cobertura posterior (no es parte de 002)

- 2FA TOTP y RGPD: `specs/004-identity-2fa-rgpd/` (+ `openspec/specs/identity/two-factor|privacy/`)
- Tenancy/RBAC: `specs/003-identity-tenancy-rbac/` (+ `openspec/specs/identity/tenancy-rbac/`)
- Hardening de seguridad: `specs/017-security-hardening/`

## Referencias cruzadas

- `README.md` §7.1 (autenticación en dev) y bloque de configuración "auth (spec 002)"
- `frontend-web/src/features/README.md` (`auth/` — spec 002, tareas 5.1–5.5)
- `mobile/README.md` (keys i18n de `auth`, spec 002)
