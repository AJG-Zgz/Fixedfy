# Spec Delta

## Purpose

Define la superficie HTTP operativa base de la API: endpoints informativos y de salud, convenciones de contrato (versionado, kebab-case, errores RFC7807) y exposiciÃ³n controlada de OpenAPI.

## ADDED Requirements

### Requirement: Endpoint informativo de servicio
La API SHALL responder `GET /` sin autenticaciÃ³n con nombre del servicio, versiÃ³n de API y URLs relativas a docs y salud.

#### Scenario: Consulta raÃ­z
- **GIVEN** la API en ejecuciÃ³n
- **WHEN** un cliente anÃ³nimo consulta `GET /`
- **THEN** responde `200` con `service-name`, `api-version: "v1"`, `docs-url` y `health-url` en JSON kebab-case

### Requirement: Liveness sin dependencias
La API SHALL exponer `GET /health/live` que NO consulte base de datos ni almacenamiento, disponible para probes anÃ³nimos.

#### Scenario: Proceso vivo con dependencias caÃ­das
- **GIVEN** la base de datos indisponible
- **WHEN** se consulta `GET /health/live`
- **THEN** responde `200 {"status":"healthy"}` porque el check no toca dependencias

### Requirement: Readiness con checks de base de datos y almacenamiento
La API SHALL exponer `GET /health/ready` evaluando la conexiÃ³n a base de datos y el `IFileStorage` configurado, con `Content-Type: application/health+json` y timeout acotado por check.

#### Scenario: Todo operativo
- **GIVEN** Postgres y storage Local levantados
- **WHEN** se consulta `GET /health/ready`
- **THEN** responde `200` con `status: "healthy"` y los checks `database` y `storage` a `healthy`

#### Scenario: Base de datos caÃ­da
- **GIVEN** la base de datos inaccesible
- **WHEN** se consulta `GET /health/ready`
- **THEN** responde `503` con `status: "degraded"` y el check fallido marcado, SIN stack traces, connection strings ni rutas locales

### Requirement: ConvenciÃ³n de errores RFC7807
Toda respuesta de error de negocio SHALL usar `application/problem+json` (RFC7807) con los cÃ³digos convencionales `400` validaciÃ³n, `401` no autenticado, `403` prohibido o cuota, `404` no encontrado, `409` conflicto de estado y `422` regla de dominio; el middleware quedarÃ¡ registrado y verificado por test en esta fase.

#### Scenario: Fallo de validaciÃ³n
- **GIVEN** una solicitud con entrada invÃ¡lida para un contrato futuro
- **WHEN** la capa de aplicaciÃ³n la rechaza por validaciÃ³n
- **THEN** la respuesta es `400` con cuerpo ProblemDetails listando los errores de campo, sin detalles internos

### Requirement: DocumentaciÃ³n OpenAPI restringida por entorno
La API SHALL servir `/swagger/v1/swagger.json` versionado `/api/v1` y la UI de Swagger SOLO en entorno Development; en producciÃ³n no SHALL exponer la UI.

#### Scenario: Swagger en development
- **GIVEN** la API corriendo en Development
- **WHEN** se solicita `/swagger/v1/swagger.json`
- **THEN** responde `200` con un documento OpenAPI que versiona `/api/v1`

#### Scenario: Swagger oculto en producciÃ³n
- **GIVEN** la API corriendo en Production
- **WHEN** un cliente solicita `/swagger`
- **THEN** la UI no estÃ¡ disponible (404)
