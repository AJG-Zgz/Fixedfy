# Propuesta: ticketing-taxonomy (spec 005)

## Por qué

El roadmap MVP (Fase 2) arranca con `ticketing-taxonomy`: 006 (`ticketing-create-incident`) necesita categorías y prioridades configurables por tenant con defaults semilla. Es la primera spec del bounded context **Ticketing** y la primera tras el cierre de la Fase 1 (004 archivada 2026-12-15).

## Qué cambia

- **Nacen los proyectos del contexto Ticketing**: `Fixedfy.Domain.Ticketing` y `Fixedfy.Application.Ticketing` (D1, patrón per-context de Identity), más sus tests; `Fixedfy.sln` actualizada.
- **Agregados `Category` y `Priority`** mínimos y desactivables (D2): nombre (unicidad por tenant vía `NameKey` + índice único), descripción (categorías), orden (prioridades, 1..100), `IsActive`; **sin borrado físico**.
- **Semilla perezosa de defaults** al primer `GET` de un tenant vacío (D3), idempotente por índice único, sin tocar el código archivado de 003; defaults en español (D5, ratificable).
- **API REST**: `GET|POST /api/v1/categories`, `PATCH /api/v1/categories/{id}`, `GET|POST /api/v1/priorities`, `PATCH /api/v1/priorities/{id}`; lectura para cualquier membership activa, mutación con el permiso existente `Tenant:Configure`.
- **Web admin**: pantalla Configuración → Taxonomía (`features/taxonomy/`) con CRUD y estados; **móvil fuera** (consume en 006).
- Migración EF aditiva `AddTicketingTaxonomy` dual-BD; auditoría de mutaciones vía pipeline de 003; i18n ES/EN; ProblemDetails; Swagger con ejemplos.

## Alcance y fuera de alcance

Actores: `TenantAdmin` (CRUD), Agent/Reporter (lectura). Sin PII nueva (los nombres de taxonomía son datos de negocio no personales). Fuera: SLA (010), uso en incidencias (006), Kanban/colores (011), jerarquías, móvil, billing (`IQuotaGuard` sin cambios).

## Componentes afectados

`backend/src/Fixedfy.Domain.Ticketing` (nuevo) · `backend/src/Fixedfy.Application.Ticketing` (nuevo) · `backend/src/Fixedfy.Infrastructure/Persistence` (configs, repos, migración) · `backend/src/Fixedfy.Api` (endpoints, recursos, Swagger) · `frontend-web/src/features/taxonomy` (nuevo) · `Fixedfy.sln` · sin cambios en Identity/Billing ni en `AGENTS.md`/baseline.

## Riesgos principales (proporcionados)

- Carrera de la semilla perezosa → índice único + relectura (idempotente).
- Acceso cross-tenant → filtro global + repos + tests negativos (lista vacía y `PATCH` → `404` uniforme).
- Escalada de privilegio → mutaciones bajo `Tenant:Configure`; el catálogo de 003 no cambia (fail-closed).

Seguridad: controles ASVS 5.0.0 L2 aplicables (autorización por permiso por petición contra BD, validación de entrada FluentValidation/zod, sin TenantId del cliente); no se introducen secretos, criptografía ni superficies nuevas de ataque relevantes. Sin declaración de cumplimiento/certificación por el mero análisis.

## Compatibilidad y despliegue

Cambios aditivos: recursos nuevos, tablas nuevas, ningún endpoint ni columna existente modificados. Reversión: revert del PR (la migración no destruye datos). Sin dependencias NuGet/npm nuevas (§9 OSS sin cambios).
