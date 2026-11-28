# Spec Delta

## Purpose

Cimientos del aislamiento entre organizaciones: derivaciÃ³n del tenant desde identidad confiable y convenciÃ³n de filtrado automÃ¡tico por `OrganizationId`, verificables como contrato antes de existir entidades reales (spec 003 los completa con datos).

## ADDED Requirements

### Requirement: Origen confiable del contexto de tenant
El sistema SHALL derivar el tenant del contexto de identidad autenticada (claim `tenant_id` del JWT) y validar la cabecera `X-Tenant-Slug` contra Ã©l; NUNCA SHALL tomar un identificador de organizaciÃ³n del cuerpo o parÃ¡metros del cliente como autoridad.

#### Scenario: Cabecera inconsistente con el token
- **GIVEN** un usuario autenticado cuyo token declara el tenant A
- **WHEN** envÃ­a una peticiÃ³n con `X-Tenant-Slug` del tenant B
- **THEN** la peticiÃ³n se rechaza con `403` y no se accede a datos de B

#### Scenario: Sin claim de tenant
- **GIVEN** un token vÃ¡lido sin claim `tenant_id`
- **WHEN** el pipeline resuelve `ITenantContext` para una operaciÃ³n que lo requiere
- **THEN** la operaciÃ³n se rechaza (`401/403`), nunca se ejecuta sin contexto de tenant resuelto

### Requirement: Filtrado automÃ¡tico por organizaciÃ³n
Toda entidad de dominio que declare `OrganizationId` SHALL quedar sujeta al filtro global de EF Core por el tenant del contexto activo en tiempo de ejecuciÃ³n; la convenciÃ³n queda registrada y verificada con un test de contrato en esta fase (sin tablas de negocio, decisiÃ³n P1).

#### Scenario: Entidad con OrganizationId queda filtrada
- **GIVEN** el modelo de prueba con una entidad que declara `OrganizationId`
- **WHEN** se construye el `DbContext` con la convenciÃ³n registrada
- **THEN** las consultas de esa entidad incluyen el filtro por el `OrganizationId` del `ITenantContext` activo

#### Scenario: Query que intenta eludir el filtro
- **GIVEN** un repositorio de prueba
- **WHEN** una consulta desactiva el filtro global (p. ej. `IgnoreQueryFilters`) fuera del camino autorizado de administraciÃ³n de plataforma
- **THEN** los tests de convenciÃ³n lo detectan y el patrÃ³n queda documentado como prohibido para cÃ³digo de feature (auditorÃ­a en 003 con datos reales A-no-ve-B)
