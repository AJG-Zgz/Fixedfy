---
description: Genera tasks.md (lista TDD T1..Tn) a partir de spec + plan
agent: build
---

Genera el desglose de tareas de la spec $ARGUMENTS (número `NNN` o nombre de carpeta).

Pasos:

1. Lee `spec.md` y `plan.md` de la carpeta correspondiente en `specs/`. Si falta `plan.md`, detente y sugiere ejecutar `/plan` primero. Si la spec no está APROBADA, detente e indícalo.
2. Crea `tasks.md` en la misma carpeta partiendo de `specs/_templates/tasks.md`, adaptándolo a las áreas que realmente apliquen (elimina backend/web/móvil si la spec no los toca) y manteniendo la numeración correlativa T1..Tn.
3. Reglas del desglose:
   - TDD estricto: cada bloque abre con el test en rojo y sigue con la implementación hasta verde.
   - Cobertura total: cada criterio Given/When/Then de la spec tiene al menos una tarea de test; incluye aislamiento multi-tenant y dual-BD si toca EF.
   - Orden: Domain → Application → Infrastructure → Api → Frontend/Mobile → i18n ES/EN → auditoría → cierre (format, ESLint, license-check, verificación con `openspec-verify-change` + auditoría `owasp-security-coordinator`).
   - Cada tarea debe caber en un PR ≤400 líneas; si no, pártela.
4. Todas las tareas salen como `[ ]`; el `[x]` solo se marca durante la implementación con el test en verde.
5. Termina resumiendo el número de tareas por área y el orden de ejecución recomendado.

No escribas código de implementación.
