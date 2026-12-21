# Plan 017: Security hardening

> Spec: `specs/017-security-hardening/spec.md` · Tareas: `specs/017-security-hardening/tasks.md`
> Origen: acta de auditoría OWASP Fase 2 (`specs/audits/2026-12-21-owasp-fase2.md`). Sin cambios funcionales de producto.

## 1. Bounded contexts / áreas

| Área | Owner | Correcciones |
|---|---|---|
| Backend (Api/Application.Ticketing) | backend-implementer | BE-DO-01 (rate limit subida), BE-INTEG-01 (guard asignación), BE-AUD-01 (diffs minimizados), BE-STOR-01 (extensiones) |
| Infrastructure + deploy | database-implementer | DB-001 (seed fuera de migración), DB-003 (fail-fast credenciales), DB-004 (append-only AuditLogs), DB-005 (dedup Hydrate) |
| frontend-web | web-implementer | WEB-003 (basename), WEB-004 (.env.example) |
| mobile | mobile-implementer | MOB-001 (purga al logout), MOB-002 (allowBackup) |

## 2. Contrato

Sin cambios de contrato existente. Nuevo: `429` con `Retry-After` en subida (código ProblemDetails ES/EN) — reusa el patrón de rate limiting de 004. El guard de asignación reusa `409 Incident.AlreadyAssigned` (sin código nuevo).

## 3. Migraciones / BD

NINGUNA migración nueva. `AddTenancySchema` se edita in-situ (retirar `InsertData` — sin despliegues productivos previos; decisión documentada). Cambios de `deploy/` (compose + roles SQL) sin código.

## 4. Dependencias nuevas

Ninguna (§9).

## 5. Tests

Concurrencia assign dual-BD · 429 en subida · diffs minimizados · BD fresh sin seed · compose fail-fast · dedup Hydrate · basename web · purga móvil al logout · gates completos sin regresión.

## 6. Riesgos

- Editar migración aplicada: solo entornos dev afectados (documentado en spec §2/DB-001).
- Rate limit: calibrar límites para no romper flujos legítimos (prueba manual en dev + test 429).

## 7. Cobertura de verificación

AGENTS §11: tests verde sin regresión · dual-BD donde toca · i18n · format/lint · escenarios del delta · PENDING_DYNAMIC_TEST declarado (manifest nativo móvil, prueba de carga).
