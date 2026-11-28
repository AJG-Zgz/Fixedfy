---
description: Genera plan.md a partir de una spec aprobada
agent: build
---

Genera el plan técnico de la spec $ARGUMENTS (número `NNN` o nombre de carpeta, p. ej. `001` o `001-asignacion-incidentes`).

Pasos:

1. Localiza la carpeta en `specs/` y lee su `spec.md`. Si su estado no es APROBADA (o el usuario no confirma la aprobación en esta sesión), detente e indícalo: no se planifica sobre specs sin aprobar.
2. Lee README.md y el código existente en `backend/`, `frontend-web/` y `mobile/` para basar las decisiones en la estructura real del proyecto.
3. Crea `plan.md` en la misma carpeta de la spec partiendo de `specs/_templates/plan.md` y rellena todas las secciones: contexts y capas tocadas, agregados/VOs/invariantes (reglas en Domain), eventos de dominio, detalle del contrato API (handler MediatR, FluentValidation, política de autorización, ejemplos Swagger), migraciones EF genéricas + query filters por `OrganizationId`, estructura web (`features/<context>/`) y móvil (Expo Router + offline-first), i18n ES/EN, auditoría, dependencias nuevas con licencia SPDX (solo OSI permitidas) y estrategia de tests dual-BD.
4. Si la spec exige algo que choca con AGENTS.md, adviértelo explícitamente en lugar de resolverlo en silencio.
5. Termina con un resumen de las decisiones técnicas clave para que el usuario las revise antes de generar las tareas.

No escribas `tasks.md` ni código de implementación.
