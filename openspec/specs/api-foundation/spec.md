# api-foundation Specification

## Purpose

Define la superficie HTTP operativa base de la API: endpoints informativos y de salud, convenciones de contrato (versionado, kebab-case, errores RFC7807) y exposición controlada de OpenAPI.

## Requirements

### Requirement: Endpoint informativo de servicio
La API SHALL responder `GET /` sin autenticación con nombre del servicio, versión de API y URLs relativas a docs y salud.

#### Scenario: Consulta raíz
- **GIVEN** la API en ejecución
- **WHEN** un cliente anónimo consulta `GET /`
- **THEN** responde `200` con `service-name`, `api-version: "v1"`, `docs-url` y `health-url` en JSON kebab-case

### Requirement: Liveness sin dependencias
La API SHALL exponer `GET /health/live` que NO consulte base de datos ni almacenamiento, disponible para probes anónimos.

#### Scenario: Proceso vivo con dependencias caídas
- **GIVEN** la base de datos indisponible
- **WHEN** se consulta `GET /health/live`
- **THEN** responde `200 {"status":"healthy"}` porque el check no toca dependencias

### Requirement: Readiness con checks de base de datos y almacenamiento
La API SHALL exponer `GET /health/ready` evaluando la conexión a base de datos y el `IFileStorage` configurado, con `Content-Type: application/health+json` y timeout acotado por check.

#### Scenario: Todo operativo
- **GIVEN** Postgres y storage Local levantados
- **WHEN** se consulta `GET /health/ready`
- **THEN** responde `200` con `status: "healthy"` y los checks `database` y `storage` a `healthy`

#### Scenario: Base de datos caída
- **GIVEN** la base de datos inaccesible
- **WHEN** se consulta `GET /health/ready`
- **THEN** responde `503` con `status: "degraded"` y el check fallido marcado, SIN stack traces, connection strings ni rutas locales

### Requirement: Convención de errores RFC7807
Toda respuesta de error de negocio SHALL usar `application/problem+json` (RFC7807) con los códigos convencionales `400` validación, `401` no autenticado, `403` prohibido o cuota, `404` no encontrado, `409` conflicto de estado y `422` regla de dominio; el middleware quedará registrado y verificado por test en esta fase.

#### Scenario: Fallo de validación
- **GIVEN** una solicitud con entrada inválida para un contrato futuro
- **WHEN** la capa de aplicación la rechaza por validación
- **THEN** la respuesta es `400` con cuerpo ProblemDetails listando los errores de campo, sin detalles internos

### Requirement: Documentación OpenAPI restringida por entorno
La API SHALL servir `/swagger/v1/swagger.json` versionado `/api/v1` y la UI de Swagger SOLO en entorno Development; en producción no SHALL exponer la UI.

#### Scenario: Swagger en development
- **GIVEN** la API corriendo en Development
- **WHEN** se solicita `/swagger/v1/swagger.json`
- **THEN** responde `200` con un documento OpenAPI que versiona `/api/v1`

#### Scenario: Swagger oculto en producción
- **GIVEN** la API corriendo en Production
- **WHEN** un cliente solicita `/swagger`
- **THEN** la UI no está disponible (404)
