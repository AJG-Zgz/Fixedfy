# Security gates del ciclo SDD

## Gate 0 — Triage

Antes de crear el cambio, el orquestador identifica los componentes, datos, actores, trust boundaries, operaciones sensibles y requisitos OpenSpec afectados.

## Gate 1 — Diseño seguro

No se asignan tareas de implementación hasta que:

- El diseño esté suficientemente definido.
- Se haya realizado una revisión de amenazas proporcional al cambio.
- Los requisitos de autenticación, autorización, tenant, privacidad y manejo de datos estén expresados como escenarios verificables cuando apliquen.
- Los controles OWASP aplicables estén referenciados con versión/ID confirmado.
- Las tareas y dependencias tengan propietario y criterios de aceptación.

Salida: `DESIGN_APPROVED` o `DESIGN_BLOCKED`.

## Gate 2 — Implementación y pruebas

Cada implementador:

- Trabaja únicamente en su tarea/alcance.
- Informa archivos modificados y decisiones.
- Añade pruebas unitarias, integración y negativas pertinentes.
- No marca el trabajo como completo sin ejecutar las pruebas disponibles o explicar por qué no pudo hacerlo.

El orquestador es el único responsable de actualizar los artefactos OpenSpec. Los implementadores entregan su estado; no editan specs/design/proposal/tasks.

## Gate 3 — Auditoría OWASP

Invocar los auditores relacionados con los componentes afectados. Para cambios en identidad, autorización, multi-tenancy, contratos API, persistencia compartida o información confidencial, considerar auditoría transversal de los cuatro ámbitos.

Cuando el cambio afecte a identidad, autorización, multi-tenancy o persistencia compartida, el coordinador ejecuta además una **segunda pasada de aislamiento de tenant con otra familia de modelos** (ver procedimiento de `owasp-security-coordinator`). La redundancia entre familias es el control: dos modelos que se equivocan por separado cubren más que uno solo, y el coste del bloque de auditores queda por debajo del 1 % del cupo mensual, así que en este gate **no se optimiza por precio**.

Los modelos de los auditores y su justificación de cumplimiento (región, retención, entrenamiento) están en `.opencode/model-registry.md`. Los modelos sin calibrar no pueden usarse como evidencia de ausencia de hallazgos.

Los auditores devuelven informes en conversación. No escriben informes dentro del repositorio.

## Gate 4 — Triage de hallazgos

El orquestador deduplica hallazgos sin perder evidencias y crea decisiones explícitas:

- `ACCEPTED`: se acepta y se corrige.
- `DEFERRED`: se aplaza con motivo, responsable y fecha/condición de revisión.
- `REJECTED`: se rechaza justificadamente.
- `FALSE_POSITIVE`: se demuestra que no existe el problema.
- `NEEDS_INVESTIGATION`: falta evidencia.

Un crítico confirmado bloquea la aceptación normal. Cualquier excepción debe ser aprobada expresamente por el responsable humano autorizado y documentar justificación, controles compensatorios, riesgo residual y fecha de revisión. El agente no puede autorizar por sí solo la excepción.

## Gate 5 — Revisión de correcciones

Tras las correcciones:

- Repetir pruebas que reproducían el problema.
- Ejecutar regresiones relacionadas.
- Reinvocar el auditor especializado sobre el hallazgo y su contexto.
- Verificar que el arreglo no introduce un bypass alternativo.
- Actualizar el estado del hallazgo con evidencia.

## Gate 6 — Verificación y archivo

Antes de archivar:

- Verificar requisitos y criterios de aceptación.
- Revisar resultados de pruebas.
- Resolver críticos o disponer de excepción humana documentada.
- Justificar avisos aplazados/rechazados.
- Mantener `NOT_VERIFIABLE` y `PENDING_DYNAMIC_TEST` como pendientes, nunca como PASS.
- Sincronizar las especificaciones permanentes.
- Archivar mediante el workflow OpenSpec correspondiente.

## Regla de auditoría estática

Un agente que solo lee código no puede afirmar que una prueba dinámica, configuración de producción, backup restaurable, seguridad de proveedor o control de dispositivo está verificado. Debe marcarlo como no verificable y describir la evidencia necesaria.
