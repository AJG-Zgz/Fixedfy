# quota-guard Specification

## Purpose

Define el contrato de cuotas de billing desacoplado del ticketing: un puerto `IQuotaGuard` con comportamiento conmutado por configuración, de modo que la plataforma funcione sin Billing activo y Ticketing nunca dependa de Billing.

## Requirements

### Requirement: Puerto de cuotas desacoplado
La capa `Application` SHALL definir `IQuotaGuard` con `AllowCreateTicket(tenant)` y `AllowAddAttachment(tenant, bytes)`; ningún código de Ticketing SHALL referenciar tipos de Billing — solo este puerto y eventos de dominio.

#### Scenario: Sin referencias cruzadas
- **GIVEN** los proyectos de Ticketing en Domain/Application
- **WHEN** se analiza la dependencia de proyectos y namespaces
- **THEN** no existe ninguna referencia a Billing más allá de `IQuotaGuard`

### Requirement: Comportamiento con Billing desactivado
Con `Billing:Enabled=false` el sistema SHALL registrar `NoOpQuotaGuard`, que permite toda operación sin requerir tablas ni proveedor de billing.

#### Scenario: Cualquier tenant en modo sin billing
- **GIVEN** la configuración `Billing:Enabled=false`
- **WHEN** cualquier `tenant` solicita crear un ticket o adjuntar un fichero de cualquier tamaño
- **THEN** `IQuotaGuard` permite la operación

### Requirement: Comportamiento con Billing activo en modo mock
Con `Billing:Enabled=true` y `Billing:Provider=Mock` el sistema SHALL resolver límites configurables en dev/test, rechazando con `403` (`code: QuotaExceeded`, ProblemDetails) al excederlos; la extensión a nuevos proveedores SHALL hacerse con una nueva implementación, sin condicionales sobre el nombre del proveedor.

#### Scenario: Cuota superada en mock
- **GIVEN** el provider Mock con `maxTicketsPerMonth` agotado para un tenant
- **WHEN** ese tenant intenta crear un ticket
- **THEN** la operación se deniega con `403` y código `QuotaExceeded`
