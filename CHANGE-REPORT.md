# Registro de decisiones para el paquete

## Decisiones incorporadas

1. El orquestador es el único agente primario del flujo SDD.
2. Arquitectos y auditores son subagentes de solo lectura.
3. Los cuatro implementadores no pueden lanzar subagentes ni editar artefactos OpenSpec/gobernanza.
4. Los auditores no tienen permisos de edición ni shell; pueden leer, localizar y buscar en el repositorio.
5. La política de auditoría impide leer paths típicos de secretos (`.env`, claves y certificados privados). Revisa los patrones al adaptarlos.
6. El orquestador solo puede editar `openspec/**`, ejecutar comandos `openspec ...` y lanzar agentes enumerados.
7. Los implementadores requieren aprobación para shell y no pueden hacer push, commit, publicar, desplegar ni aplicar migraciones mediante comandos incluidos en la lista de denegación.
8. Las rutas reales de los proyectos no se presuponen. Se recomienda ajustar los permisos edit por agente cuando estén identificadas.

## Riesgos y limitaciones deliberados

- Las reglas de permisos de los implementadores no los restringen todavía a carpetas concretas de backend/web/móvil/database, porque esas rutas no se conocen. El prompt impone ámbito por tarea; para defensa en profundidad, añadir denegaciones/allowlists de `edit` con las rutas reales.
- El acceso a material sensible con nombres/extensiones no convencionales podría no quedar cubierto por los patrones. Ajustar el patrón local y mantener secretos y dumps fuera del repositorio.
- Los auditores solo realizan análisis estático. Integrar SAST/SCA/DAST/MASTG y pruebas de integración aparte.
- La consola OpenCode, los permisos efectivos y el comportamiento de subagentes deben validarse en la versión de OpenCode instalada.
- No se configura modelo/proveedor; cada equipo debe asignar modelos autorizados según coste, capacidad y política de datos.

## Decisiones ajustadas al adoptar en Fixedfy (2026-11-28)

- (7) `shell: ask` global sustituido por **allowlist de tooling de desarrollo** (opción A acordada con el usuario): construcciones dotnet/npm/npx/git lectura/openspec en `allow`; denegados duros intactos y endurecidos (`git push`, `git commit`, `*publish` ahora también sin argumentos, `ef database update`, `kubectl/terraform apply`). Justificación: 3 implementadores en paralelo generaban decenas de prompts por sesión; el gate real es CI + puertas del orquestador.
- Permisos `edit` de implementadores restringidos a su carpeta real (backend/frontend-web/mobile) cuando se creó la estructura del monorepo — cierre del riesgo declarado en "Riesgos y limitaciones deliberados".
- Se conservan como estaban: auditores solo lectura, orquestador sin código de producto, patrones de secretos en lectura.
