# Contrato de tarea para agentes implementadores

Cada tarea OpenSpec debe contener o enlazar:

- Identificador estable (por ejemplo `BE-01`, `WEB-02`, `MOB-01`, `DB-03`, `SEC-01`).
- Un único propietario: `backend-implementer`, `web-implementer`, `mobile-implementer` o `database-implementer`.
- Dependencias explícitas.
- Ámbito de archivos/proyectos permitido (descubierto en el repositorio, no supuesto).
- Resultado esperado.
- Requisitos OpenSpec relacionados.
- Requisitos OWASP relevantes, versión e ID contrastado.
- Criterios de aceptación verificables.
- Pruebas funcionales y de seguridad requeridas.
- Condiciones de no alcance.

## Propiedad de los artefactos

El orquestador mantiene `proposal.md`, deltas de `specs/`, `design.md` y `tasks.md`. Los implementadores no editan estos artefactos. El orquestador marca una tarea completada únicamente después de recibir el informe del implementador y revisar las evidencias.

## Paralelismo

Se puede paralelizar cuando:

- Los contratos/API/modelos compartidos estén acordados.
- Las rutas de escritura no se solapen.
- Las dependencias estén satisfechas.
- Exista un único propietario por fichero compartido/migración.

Si hay solapamiento de archivos, ejecutar en secuencia o usar ramas/Git Worktrees separados. No confiar solo en prompts para evitar conflictos.

## Respuesta de fin de tarea del implementador

1. ID de tarea y estado.
2. Archivos creados/modificados.
3. Decisiones y desviaciones respecto al diseño.
4. Pruebas ejecutadas, comando y resultado.
5. Controles de seguridad implementados.
6. Riesgos o limitaciones pendientes.
7. Evidencia relevante para la auditoría.
