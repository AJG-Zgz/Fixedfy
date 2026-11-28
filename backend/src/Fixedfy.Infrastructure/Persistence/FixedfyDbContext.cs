using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// Contexto EF Core de Fixedfy. Agnóstico de motor: el proveedor se selecciona en composición
/// (<c>Database:Provider</c> → Postgres | SqlServer).
/// </summary>
/// <remarks>
/// Spec 001, decisión P1: SIN entidades, tablas ni migraciones de negocio. Las configuraciones
/// (<c>IEntityTypeConfiguration</c>), el filtro global por <c>OrganizationId</c> y la factoría
/// design-time corresponden a la tarea 3.4 (database-implementer).
/// </remarks>
public sealed class FixedfyDbContext(DbContextOptions<FixedfyDbContext> options) : DbContext(options);
