# Diseño: autorización por permisos y aislamiento por empresa

## Principios

- El backend es la autoridad de autorización.
- El tenant se resuelve desde identidad/contexto confiable.
- Cada Query/Command comprueba los permisos y la relación recurso-tenant según su riesgo.
- Los repositorios y consultas deben preservar el aislamiento; filtros ORM son defensa adicional, no única frontera.

## Arquitectura a confirmar

Inspeccionar la solución real y documentar proyectos API, Application, Domain e Infrastructure, MediatR behaviors, servicios de identidad, contexto de usuario/tenant y DbContexts.

## Amenazas principales

- Manipulación de TenantId.
- BOLA/IDOR mediante IDs de recursos.
- Permisos aplicados solo en React/React Native.
- Query protegida pero Command desprotegido (o viceversa).
- Repositorio/SQL directo que omite filtros.
- Caché, exportación o job que mezcla tenants.

## Decisiones pendientes

- Proveedor de identidad y claims confiables.
- Modelo real de usuarios, empresas, roles y permisos.
- Estrategia de aislamiento de almacenamiento/caché.
- Motor y versión de base de datos.
- Semántica HTTP de errores sin revelar existencia de recursos ajenos.

## Pruebas mínimas

- Usuario tenant A no puede leer/actualizar/eliminar recurso tenant B.
- Manipular TenantId no cambia el tenant efectivo.
- Queries y Commands requieren permisos.
- Jobs, exportaciones, cachés y SQL directo preservan el tenant.
