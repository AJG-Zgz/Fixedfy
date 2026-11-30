# data-platform Specification

## Purpose

Garantiza que la capa de datos funciona con el motor elegido por configuración (PostgreSQL o SQL Server) sin tocar código, manteniendo el mismo modelo y sin SQL específico de motor en las capas internas.

## Requirements

### Requirement: Selección de proveedor por configuración
El sistema SHALL resolver el proveedor de EF Core desde `Database__Provider` (`Postgres` | `SqlServer`, y `Sqlite` solo en dev/test) y las cadenas de conexión desde el entorno, sin cambios de código entre motores y sin `EnsureCreated` en producción.

#### Scenario: Mismo modelo en ambos motores
- **GIVEN** el design-time factory y las configuraciones `IEntityTypeConfiguration` del contexto
- **WHEN** se genera/actualiza el esquema con `Database__Provider=Postgres` y después con `SqlServer`
- **THEN** el modelo aplicado es equivalente en ambos motores (mismas tablas/columnas/convenciones)

### Requirement: Pureza de capas frente al motor
Las capas `Domain` y `Application` no SHALL contener SQL crudo ni tipos específicos de motor (p. ej. `FOR SYSTEM_TIME`, `ILIKE`, `TOP`, hints); todo acceso a datos queda tras interfaces implementadas en `Infrastructure`.

#### Scenario: Análisis estático de capas
- **GIVEN** el código de `Fixedfy.Domain` y `Fixedfy.Application`
- **WHEN** se ejecuta el test/análizador de arquitectura de la CI
- **THEN** no aparece ninguna referencia a SQL de motor ni a `DbContext`, y el build falla si se introduce

### Requirement: Convenciones de datos definidas
El sistema SHALL aplicar por convención, desde esta fase: fecha siempre UTC vía `IDateTimeProvider` (`DateTimeOffset.UtcNow`, reloj sustituible en tests), importes con `decimal` (precisión fijada con el primer modelo monetario) e índice/filtro por convención para `OrganizationId`.

#### Scenario: Reloj determinista en tests
- **GIVEN** un test con `IDateTimeProvider` falso
- **WHEN** una operación registra marca de tiempo
- **THEN** usa el valor UTC inyectado, nunca `DateTime.Now`

#### Scenario: Sin credenciales de producción en seed
- **GIVEN** la API arrancada en Development o Test
- **WHEN** se aplica el seed
- **THEN** solo crea `test-tenant` y `admin@fixedfy.test`; en cualquier otro entorno el seed no se ejecuta
