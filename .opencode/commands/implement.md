---
description: Implementa tareas de una spec delegando en los agentes de área (backend/web/mobile)
agent: build
---

Implementa la spec $ARGUMENTS (formato: `NNN` para la siguiente tarea pendiente, o `NNN T3` para una tarea concreta).

Pasos:

1. Lee `spec.md`, `plan.md` y `tasks.md` de la carpeta en `specs/`. Si la spec no está APROBADA o falta `tasks.md`, detente e indícalo (sugiere `/plan` o `/tasks`).
2. Selecciona la tarea indicada o la primera `[ ]` en orden. Identifica el área y delega la implementación en el subagente correspondiente:
   - `backend-implementer` para `backend/` (C#/.NET)
   - `database-implementer` para modelo, migraciones EF y SQL
   - `web-implementer` para `frontend-web/`
   - `mobile-implementer` para `mobile/`
   Si la tarea toca varias áreas, delega en secuencia backend → datos → web → móvil, regenerando el api-client tras cada cambio de contrato. Pasa al subagente el contexto completo (spec, plan, tarea, decisiones), porque arranca sin contexto.
3. Impone TDD: test fallando antes que código. Verifica tú mismo que los tests pasan (ejecútalos) antes de dar la tarea por hecha.
4. Los subagentes no pueden editar `specs/`: actualiza tú `tasks.md` marcando `[x]` SOLO con los tests en verde.
5. Termina proponiendo el Conventional Commit (rama `feat/specs-NNN-<short>`) y el contenido del PR pequeño (≤400 líneas) con `Closes specs/NNN`.
6. Si la tarea no puede completarse sin violar la spec o AGENTS.md (capas, multi-tenant, licencias, i18n), detente y reporta el conflicto en vez de improvisar.
