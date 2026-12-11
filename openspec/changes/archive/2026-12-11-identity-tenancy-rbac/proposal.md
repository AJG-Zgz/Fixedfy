# Propuesta: identity-tenancy-rbac (spec 003)

## Problema

Tras 002 el sistema autentica usuarios, pero no existe el modelo real de organizaciones: `User.TenantId` es un placeholder sin tabla, no hay `Membership`, los roles no existen como autoridad de permisos, el guard `X-Tenant-Slug` compara contra un claim que aún no se emite, y no hay gestión de usuarios ni aislamiento verificable A-no-ve-B con datos reales. Sin esto no hay producto multi-tenant demostrable (Fase 1 del roadmap, fundamento de todo Ticketing posterior).

## Objetivos

1. Modelo `Organization` (raíz) + `Membership` (hija, única por usuario en MVP), retirando `User.TenantId`.
2. Provisioning self-service: `POST /api/v1/organizations` (org + admin fundador `TenantAdmin` activo), rate-limited.
3. RBAC: roles `TenantAdmin/Agent/Reporter` como asignación de `Membership`; autorización por políticas de permiso resueltas por BD por petición (negación por defecto).
4. Gestión de usuarios por Admin: listar, invitar (contraseña temporal + `PasswordChangeRequired`), activar/desactivar, cambiar rol — con guards (no autogestión, último admin) y auditoría completa.
5. Primer cambio de contraseña obligatorio (`POST /api/v1/me/change-password`) que desbloquea el resto de endpoints.
6. Aislamiento A-no-ve-B con datos reales, en dual-BD, + refuerzo del guard `X-Tenant-Slug` con slug resuelto de BD.
7. Web: pantalla de gestión de usuarios para `TenantAdmin` y flujo de cambio de contraseña obligatorio.

## No objetivos / fuera de alcance

2FA y RGPD (004), email/push (009), planes/cuotas de billing efectivos (014), SSO, multi-organización por usuario, reset de contraseña por Admin, organizaciones múltiples, catálogos de ticketing (005+), pantalla de gestión en móvil.

## Usuarios, actores y datos afectados

- **Actores**: visitante anónimo (provisioning), `TenantAdmin` (gestión de usuarios), `Agent`/`Reporter` (solo reciben denegaciones de `/users*` en esta spec), usuarios invitados (primer login).
- **Datos**: PII existente (email, hash de contraseña) se reorganiza: emails visibles solo al admin de la misma organización; contraseñas temporales fijadas por el Admin (se exige cambio en primer login); `AuditLog` amplía acciones; `diff` sin PII.
- **Nuevos datos**: `Organizations.Slug` (identificador público), `Memberships.Role/Status/PasswordChangeRequired`.

## Componentes afectados

- `backend/src/Fixedfy.Domain.Identity` (agregados, VOs, eventos; `User` modificado).
- `backend/src/Fixedfy.Application.Identity` (comandos, validadores, puertos nuevos, resolver).
- `backend/src/Fixedfy.Infrastructure` (EF config, migración `AddTenancySchema`, seed, repos, JWT claims, rate-limits).
- `backend/src/Fixedfy.Api` (endpoints, políticas de autorización, gate `PasswordChangeRequired`, tenancy middleware, ProblemDetails, Swagger).
- `frontend-web/src` (feature `users`, gate de cambio de contraseña, i18n ES/EN, api-client).
- Transversal: `IQuotaGuard` gana `AllowInviteUser` (NoOp); auditoría MediatR amplía acciones.

## Impacto de seguridad y privacidad

- **Datos personales/confidenciales**: emails (PII de contacto), hashes de contraseñas, contraseñas temporales (transitorias, exigimos cambio), slug público.
- **Activos y operaciones sensibles**: creación de organizaciones (superficie anónima), gestión de usuarios y roles (escalada de privilegios si falla la autorización), cambio de contraseña obligatorio (bypass = cuenta persistente sin control).
- **Threat scenarios iniciales**: enumeration de slugs vía 409 (mitigado: rate-limit cuenta 409), invitación a organización ajena / cross-tenant (mitigado: resolver por BD + 404), agente que se autopromueve a admin (mitigado: políticas + guard de autogestión), desactivado que retiene acceso con token vivo (mitigado: permisos por BD), último admin eliminado dejando la org huérfana (mitigado: invariante 422), bypass del cambio de contraseña obligatorio (mitigado: gate transversal en Api).
- **Requisitos OWASP que deben evaluarse**: ASVS 5.0.0 L2 — autorización, gestión de identidades, sesiones (revocación), validación, protección de datos y logging; IDs exactos a contrastar por security-architect/auditoría (no se inventan).

## Compatibilidad, despliegue y reversión

- No breaking: login/refresh de 002 añaden `passwordChangeRequired` y el JWT añade `tenant_slug` (aditivo). `User.TenantId` se retira en la migración (sin producción con datos aún; dev traslada por seed/migración).
- Reversión: revertir PR y BD additive (la retirada de columna es irreversible; aceptable sin datos de producción).
- Despliegue: migración EF dual-BD en CI; seed solo Development/Test.

## Decisiones abiertas

Ninguna bloqueante. Las cuatro decisiones de alcance (D1–D4 en `specs/003/plan.md`) fueron aprobadas por el usuario el 2026-12-10; D5–D7 (permisos por BD, VOs en Domain, sin dependencias nuevas) quedan registradas en el plan como parte de la spec aprobada.
