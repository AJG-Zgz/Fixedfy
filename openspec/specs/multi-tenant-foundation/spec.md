# multi-tenant-foundation Specification

## Purpose

Cimientos del aislamiento entre organizaciones: derivación del tenant desde identidad confiable y convención de filtrado automático por `OrganizationId`, verificables como contrato antes de existir entidades reales (spec 003 los completa con datos).

## Requirements

### Requirement: Origen confiable del contexto de tenant
El sistema SHALL derivar el tenant del contexto de identidad autenticada (claim `tenant_id` del JWT) y validar la cabecera `X-Tenant-Slug` contra él; NUNCA SHALL tomar un identificador de organización del cuerpo o parámetros del cliente como autoridad.

#### Scenario: Cabecera inconsistente con el token
- **GIVEN** un usuario autenticado cuyo token declara el tenant A
- **WHEN** envía una petición con `X-Tenant-Slug` del tenant B
- **THEN** la petición se rechaza con `403` y no se accede a datos de B

#### Scenario: Sin claim de tenant
- **GIVEN** un token válido sin claim `tenant_id`
- **WHEN** el pipeline resuelve `ITenantContext` para una operación que lo requiere
- **THEN** la operación se rechaza (`401/403`), nunca se ejecuta sin contexto de tenant resuelto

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
