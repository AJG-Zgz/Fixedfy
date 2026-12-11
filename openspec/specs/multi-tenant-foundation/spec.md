# multi-tenant-foundation Specification

## Purpose

Cimientos del aislamiento entre organizaciones: derivación del tenant desde identidad confiable y convención de filtrado automático por `OrganizationId`, verificables como contrato antes de existir entidades reales (spec 003 los completa con datos).

## Requirements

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

### Requirement: Filtrado automático por organización
Toda entidad de dominio que declare `OrganizationId` SHALL quedar sujeta al filtro global de EF Core por el tenant del contexto activo en tiempo de ejecución; la convención queda registrada y verificada con un test de contrato en esta fase (sin tablas de negocio, decisión P1).

#### Scenario: Entidad con OrganizationId queda filtrada
- **GIVEN** el modelo de prueba con una entidad que declara `OrganizationId`
- **WHEN** se construye el `DbContext` con la convención registrada
- **THEN** las consultas de esa entidad incluyen el filtro por el `OrganizationId` del `ITenantContext` activo

#### Scenario: Query que intenta eludir el filtro
- **GIVEN** un repositorio de prueba
- **WHEN** una consulta desactiva el filtro global (p. ej. `IgnoreQueryFilters`) fuera del camino autorizado de administración de plataforma
- **THEN** los tests de convención lo detectan y el patrón queda documentado como prohibido para código de feature (auditoría en 003 con datos reales A-no-ve-B)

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
