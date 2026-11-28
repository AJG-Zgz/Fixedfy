# Spec Delta

## Purpose

Define el contrato de cuotas de billing desacoplado del ticketing: un puerto `IQuotaGuard` con comportamiento conmutado por configuraciÃ³n, de modo que la plataforma funcione sin Billing activo y Ticketing nunca dependa de Billing.

## ADDED Requirements

### Requirement: Puerto de cuotas desacoplado
La capa `Application` SHALL definir `IQuotaGuard` con `AllowCreateTicket(tenant)` y `AllowAddAttachment(tenant, bytes)`; ningÃºn cÃ³digo de Ticketing SHALL referenciar tipos de Billing â€” solo este puerto y eventos de dominio.

#### Scenario: Sin referencias cruzadas
- **GIVEN** los proyectos de Ticketing en Domain/Application
- **WHEN** se analiza la dependencia de proyectos y namespaces
- **THEN** no existe ninguna referencia a Billing mÃ¡s allÃ¡ de `IQuotaGuard`

### Requirement: Comportamiento con Billing desactivado
Con `Billing:Enabled=false` el sistema SHALL registrar `NoOpQuotaGuard`, que permite toda operaciÃ³n sin requerir tablas ni proveedor de billing.

#### Scenario: Cualquier tenant en modo sin billing
- **GIVEN** la configuraciÃ³n `Billing:Enabled=false`
- **WHEN** cualquier `tenant` solicita crear un ticket o adjuntar un fichero de cualquier tamaÃ±o
- **THEN** `IQuotaGuard` permite la operaciÃ³n

### Requirement: Comportamiento con Billing activo en modo mock
Con `Billing:Enabled=true` y `Billing:Provider=Mock` el sistema SHALL resolver lÃ­mites configurables en dev/test, rechazando con `403` (`code: QuotaExceeded`, ProblemDetails) al excederlos; la extensiÃ³n a nuevos proveedores SHALL hacerse con una nueva implementaciÃ³n, sin condicionales sobre el nombre del proveedor.

#### Scenario: Cuota superada en mock
- **GIVEN** el provider Mock con `maxTicketsPerMonth` agotado para un tenant
- **WHEN** ese tenant intenta crear un ticket
- **THEN** la operaciÃ³n se deniega con `403` y cÃ³digo `QuotaExceeded`
