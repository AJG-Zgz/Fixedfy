# Design: security-hardening (spec 017)

> Espeja `specs/017-security-hardening/spec.md`. Lote de correcciones de la auditoría OWASP de Fase 2 — sin cambios funcionales de producto.

## 1. Componentes

```
Fixedfy.Api: AttachmentRateLimitOptions + RateLimitGate por actor (patrón Identity) en POST attachments → 429 + Retry-After
Fixedfy.Application.Ticketing: puerto IIncidentAssigneeGuard · IncidentErrors.ConcurrentAssignment (código Incident.AlreadyAssigned) · diffs minimizados (titleLength/nameLength/descriptionLength)
Fixedfy.Infrastructure: EfIncidentAssigneeGuard (ExecuteUpdate WHERE Id AND Org AND AssignedTo IS NULL) · LocalFileStorage.SafeExtensions completo · DevSeedRunner única fuente del seed (id estable) · dedup en Hydrate
deploy: compose ${VAR:?} fail-fast · 01-roles.sql sin PASSWORD + event trigger append-only AuditLogs · 02-app-role-password.sh (ALTER ROLE por env, ON_ERROR_STOP)
frontend-web: src/lib/download-filename.ts (helper compartido) · comentarios alineados
mobile: purgeAttachmentCache en la transición de sesión · app.json allowBackup:false
```

## 2. Decisiones

- Rate limit **por actor** con enforcement en el borde HTTP (antes de leer multipart); límite configurable; `429` reutiliza el contrato `RateLimitExceeded` de Identity (sin código nuevo). Limiter global para negocio: recomendación documentada, no implementado.
- Guard de asignación: mismo patrón probado del status guard (007); el perdedor → 409 `AlreadyAssigned`, sin evento ni diff falso.
- Seed: retirado de la migración in-situ (sin despliegues productivos previos); BDs dev conservan la fila antigua (dev-only, documentado).
- Append-only: event trigger Postgres (revoca UPDATE/DELETE al crear la tabla); SQL Server lo cubre CIS de staging/production (documentado).
- WEB-004: `.env.example` ya existía en HEAD (falso positivo del auditor) — corrección limitada a comentarios.

## 3. Estrategia de pruebas

Concurrencia de asignación dual-BD (1×200+1×409 por motor) · 429 con Retry-After y partición por actor · asserts de diffs sin texto libre · BD fresh → 0 orgs · compose config fail-fast · dedup con doble GetAsync · basename web · purga móvil al logout · suites completas sin regresión.
