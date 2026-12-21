# Delta de especificación: security-hardening

## Purpose

Corregir los avisos ACCEPTED de la auditoría OWASP de Fase 2 (005–008) y las sugerencias de higiene baratas, sin cambios funcionales de producto ni dependencias nuevas.

## ADDED Requirements

### Requirement: Rate limiting de la subida de adjuntos

El sistema SHALL limitar la tasa de `POST /api/v1/incidents/{id}/attachments` por actor (derivado del JWT, patrón de rate limiting de 004) y SHALL responder `429` con `Retry-After` (ProblemDetails ES/EN) al excederla; y SHALL documentar la decisión sobre un rate limiter global para los endpoints de negocio.

#### Scenario: Abuso de subida limitado
- **GIVEN** un member autenticado que supera el límite configurado de subidas
- **WHEN** envía otra subida
- **THEN** `429` con `Retry-After` y ProblemDetails localizado; las subidas dentro del límite no se ven afectadas

### Requirement: Asignación sin carrera de doble asignación

El sistema SHALL persistir la asignación con verificación condicional de que el incidente sigue sin asignar (patrón del guard de estado), respondiendo `409 Incident.AlreadyAssigned` al perdedor de una carrera y emitiendo exactamente un evento `IncidentAssigned` por asignación efectiva.

#### Scenario: Dos asignaciones paralelas
- **GIVEN** dos `assign` concurrentes sobre la misma incidencia sin asignar
- **WHEN** ambos resuelven
- **THEN** exactamente un `200` y un `409 Incident.AlreadyAssigned`; un solo evento y una entrada de auditoría

### Requirement: Auditoría sin texto libre del usuario

El sistema SHALL registrar en los diffs de auditoría longitudes/ids en lugar del texto libre del usuario (título de creación fallida, name/description de taxonomía), siguiendo el patrón `bodyLength` existente.

#### Scenario: Diff de taxonomía minimizado
- **GIVEN** una operación de taxonomía con name/description
- **WHEN** se audita
- **THEN** el diff contiene longitud (no el texto) y los ids; ningún diff de auditoría contiene texto libre del usuario

### Requirement: Higiene de persistencia y despliegue

El sistema SHALL aplicar migraciones sin datos de tenant de prueba (la semilla dev vive exclusivamente en el runner gateado por entorno), SHALL hacer fail-fast los despliegues sin secretos de BD (sin defaults silenciosos ni contraseñas versionadas), SHALL aplicar append-only del rol de BD sobre `AuditLogs` (sin UPDATE/DELETE), y SHALL deduplicar la hidratación de hijos en lecturas repetidas del mismo scope.

#### Scenario: BD production-like sin seed
- **GIVEN** una BD vacía en un entorno no-dev
- **WHEN** se aplican todas las migraciones
- **THEN** `Organizations` tiene 0 filas; el seed de `test-tenant` solo existe vía `DevSeedRunner` en Development/Test

#### Scenario: Deploy sin secretos falla rápido
- **GIVEN** un `docker compose config` sin las variables de contraseña de BD
- **WHEN** se evalúa
- **THEN** falla con error explícito (nunca arranca con credenciales por defecto)

### Requirement: Ciclo de vida de adjuntos en móvil ligado a la sesión y al backup

El sistema SHALL purgar los ficheros de adjuntos descargados a la caché privada al cerrar/expirar la sesión, y SHALL declarar `allowBackup: false` (o exclusiones equivalentes) en la configuración Android y la exclusión de backup iOS para la caché de adjuntos.

#### Scenario: Logout purga adjuntos
- **GIVEN** un usuario que descargó un adjunto
- **WHEN** cierra sesión (o la sesión expira)
- **THEN** la caché de adjuntos no contiene ficheros de la sesión anterior

### Requirement: Higiene de descarga y configuración en web

El sistema SHALL reducir a basename el nombre usado en la descarga de adjuntos (espejo del patrón privacy) y SHALL proveer la plantilla `frontend-web/.env.example` coherente con el proxy de desarrollo (o corregir el comentario que la referencia).

#### Scenario: Nombre hostil en descarga
- **GIVEN** un metadato de descarga con separadores de ruta
- **WHEN** se guarda el fichero
- **THEN** el nombre resultante es el basename sin separadores
