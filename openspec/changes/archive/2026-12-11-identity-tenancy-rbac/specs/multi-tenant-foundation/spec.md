# Delta de especificación: multi-tenant-foundation (MODIFIED)

> Base: `openspec/specs/multi-tenant-foundation/spec.md` (001). Con datos reales (003), la verificación pasa de contratos de convención a aislamiento observable A-no-ve-B y el guard de cabecera se refuerza con lookup de BD. Los requirements de origen confiable y filtrado automático permanecen.

## MODIFIED Requirements

### Requirement: Origen confiable del contexto de tenant

El sistema SHALL derivar el tenant del contexto de identidad autenticada (claim `tenant_id` del JWT, resuelto desde la membership activa en BD **en la emisión del token**) y validar la cabecera `X-Tenant-Slug` contra el claim `tenant_slug` emitido desde BD (comparación claim-vs-cabecera; el slug es inmutable en esta spec, por lo que el middleware no requiere lookup por petición); NUNCA SHALL tomar un identificador de organización del cuerpo, parámetros o cabeceras del cliente como autoridad.

#### Scenario: Cabecera inconsistente con el token
- **GIVEN** un usuario autenticado cuya membership activa pertenece al tenant A
- **WHEN** envía una petición con `X-Tenant-Slug` del tenant B
- **THEN** la petición se rechaza con `403` y no se accede a datos de B

#### Scenario: Sin claim de tenant
- **GIVEN** un token válido sin claim `tenant_id`
- **WHEN** el pipeline resuelve `ITenantContext` para una operación que lo requiere
- **THEN** la operación se rechaza (`401/403`), nunca se ejecuta sin contexto de tenant resuelto

#### Scenario: Cabecera consistente con el tenant de BD
- **GIVEN** un token del tenant A con `tenant_slug` emitido desde BD y cabecera `X-Tenant-Slug` correcta
- **WHEN** la petición llega al endpoint
- **THEN** el guard la acepta y la operación se ejecuta filtrada por A

## ADDED Requirements

### Requirement: Aislamiento observable entre organizaciones con datos reales

Con los agregados `Organization` y `Membership` existentes, el sistema SHALL garantizar que ninguna operación de lectura o escritura (Commands ni Queries, incluidos repositorios y procesos) acceda a filas de otra organización, verificable con batería de tests dual-BD.

#### Scenario: Lista de usuarios cross-tenant
- **GIVEN** organizaciones A y B con usuarios reales en la misma BD (Postgres y SQL Server)
- **WHEN** el admin de A lista usuarios
- **THEN** no aparece ninguna fila de B

#### Scenario: Escritura cross-tenant
- **GIVEN** el mismo estado de BD
- **WHEN** el admin de A intenta invitar, activar, desactivar o cambiar el rol sobre un id de B
- **THEN** `404` (sin revelar existencia) y la fila de B no cambia

#### Scenario: Ruta que elude el filtro
- **GIVEN** cualquier query de feature
- **WHEN** usa `IgnoreQueryFilters` u otro mecanismo que desactive el filtro global fuera del camino autorizado de plataforma
- **THEN** el test de convención/arquitectura falla y CI bloquea el merge

**Trazabilidad:**
- Cambio OpenSpec: `openspec/changes/identity-tenancy-rbac/`
- ASVS: **V7 Authorization** (numeración 5.0.0; la cita «V8/V4» original usaba capítulos de 4.0); números de requisito exactos por contrastar en AUD-01
- Prueba de aceptación: `specs/003-identity-tenancy-rbac/spec.md` §11 (batería A-no-ve-B dual-BD)
