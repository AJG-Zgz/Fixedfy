---
description: Crea el borrador de la siguiente spec (NNN) siguiendo el protocolo SDD
agent: build
---

Crea una nueva spec para la feature: $ARGUMENTS

Pasos:

1. Lee AGENTS.md (protocolo SDD) y README.md. Lista `specs/` para determinar el siguiente número NNN (3 dígitos, correlativo; si no hay specs, empieza en 001).
2. Crea la carpeta `specs/NNN-<feature-en-kebab-case>/` y dentro el archivo `spec.md` partiendo de `specs/_templates/spec.md`. Rellena TODAS las secciones: contexto y bounded context, actores con permisos por política, criterios de aceptación Given/When/Then numerados (US-1, US-2...), contrato API completo (`/api/v1`, kebab-case JSON, códigos ProblemDetails 400/401/403/404/409/422, paginación con `X-Total-Count`), reglas de dominio y cuotas vía `IQuotaGuard`, multi-tenancy/auditoría/PII, keys i18n ES+EN, y tests de aceptación.
3. Si la feature toca billing, recuerda: Ticketing jamás referencia a Billing; solo `IQuotaGuard` + domain events.
4. Si falta información de negocio, toma decisiones razonables y márcalas en la spec como "Pregunta abierta" para que el usuario las resuelva.
5. Deja el estado en BORRADOR y termina con un resumen breve + las preguntas abiertas, pidiendo al usuario que revise y apruebe la spec.

No escribas `plan.md`, `tasks.md` ni código de implementación: sin spec aprobada no se codifica.
