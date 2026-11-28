# Spec Delta

## Purpose

Garantiza que la capa de datos funciona con el motor elegido por configuraciÃ³n (PostgreSQL o SQL Server) sin tocar cÃ³digo, manteniendo el mismo modelo y sin SQL especÃ­fico de motor en las capas internas.

## ADDED Requirements

### Requirement: SelecciÃ³n de proveedor por configuraciÃ³n
El sistema SHALL resolver el proveedor de EF Core desde `Database__Provider` (`Postgres` | `SqlServer`, y `Sqlite` solo en dev/test) y las cadenas de conexiÃ³n desde el entorno, sin cambios de cÃ³digo entre motores y sin `EnsureCreated` en producciÃ³n.

#### Scenario: Mismo modelo en ambos motores
- **GIVEN** el design-time factory y las configuraciones `IEntityTypeConfiguration` del contexto
- **WHEN** se genera/actualiza el esquema con `Database__Provider=Postgres` y despuÃ©s con `SqlServer`
- **THEN** el modelo aplicado es equivalente en ambos motores (mismas tablas/columnas/convenciones)

### Requirement: Pureza de capas frente al motor
Las capas `Domain` y `Application` no SHALL contener SQL crudo ni tipos especÃ­ficos de motor (p. ej. `FOR SYSTEM_TIME`, `ILIKE`, `TOP`, hints); todo acceso a datos queda tras interfaces implementadas en `Infrastructure`.

#### Scenario: AnÃ¡lisis estÃ¡tico de capas
- **GIVEN** el cÃ³digo de `Fixedfy.Domain` y `Fixedfy.Application`
- **WHEN** se ejecuta el test/anÃ¡lizador de arquitectura de la CI
- **THEN** no aparece ninguna referencia a SQL de motor ni a `DbContext`, y el build falla si se introduce

### Requirement: Convenciones de datos definidas
El sistema SHALL aplicar por convenciÃ³n, desde esta fase: fecha siempre UTC vÃ­a `IDateTimeProvider` (`DateTimeOffset.UtcNow`, reloj sustituible en tests), importes con `decimal` (precisiÃ³n fijada con el primer modelo monetario) e Ã­ndice/filtro por convenciÃ³n para `OrganizationId`.

#### Scenario: Reloj determinista en tests
- **GIVEN** un test con `IDateTimeProvider` falso
- **WHEN** una operaciÃ³n registra marca de tiempo
- **THEN** usa el valor UTC inyectado, nunca `DateTime.Now`

#### Scenario: Sin credenciales de producciÃ³n en seed
- **GIVEN** la API arrancada en Development o Test
- **WHEN** se aplica el seed
- **THEN** solo crea `test-tenant` y `admin@fixedfy.test`; en cualquier otro entorno el seed no se ejecuta
