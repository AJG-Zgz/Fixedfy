using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fixedfy.Infrastructure.Migrations
{
    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// Migración <b>ADITIVA</b> de la taxonomía (spec 005, plan §4, tarea T3): NO toca columnas
    /// ni tablas existentes. Crea las tablas de las dos raíces del contexto Ticketing
    /// (<c>Categories</c>/<c>Priorities</c>) con sus índices: el de aislamiento de la
    /// convención de tenant (<c>OrganizationId</c>, emitido por <c>TenantModelConvention</c>)
    /// y los únicos <c>(OrganizationId, NameKey)</c> que arbitran la unicidad por tenant
    /// (regla 2, D2: semilla perezosa US-1 y creaciones concurrentes US-3). Sin backfill:
    /// tablas nuevas vacías (la semilla perezosa D3 cubre al tenant al primer GET, jamás en el
    /// despliegue). Sin SQL específico de motor: solo APIs de <see cref="MigrationBuilder"/>; los
    /// tipos de columna se derivan del mapping de cada proveedor (Postgres: timestamptz/uuid,
    /// SQL Server: datetimeoffset/uniqueidentifier, Sqlite: TEXT).
    /// </para>
    /// <para>
    /// <b>Reversibilidad (Down)</b>: retira índices y tablas. La pérdida es SOLO del estado
    /// nuevo (entradas de taxonomía, ninguna referenciada todavía por incidencias — llegan con
    /// 006): el estado previo 002/003/004 queda intacto.
    /// </para>
    /// </remarks>
    public partial class AddTicketingTaxonomy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Categories",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    OrganizationId = table.Column<Guid>(nullable: false),
                    Name = table.Column<string>(maxLength: 100, nullable: false),
                    NameKey = table.Column<string>(maxLength: 100, nullable: false),
                    Description = table.Column<string>(maxLength: 500, nullable: true),
                    IsActive = table.Column<bool>(nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Categories", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Priorities",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    OrganizationId = table.Column<Guid>(nullable: false),
                    Name = table.Column<string>(maxLength: 100, nullable: false),
                    NameKey = table.Column<string>(maxLength: 100, nullable: false),
                    SortOrder = table.Column<int>(nullable: false),
                    IsActive = table.Column<bool>(nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Priorities", x => x.Id);
                });

            // Índice de aislamiento de la convención de tenant (TenantModelConvention).
            migrationBuilder.CreateIndex(
                name: "IX_Categories_OrganizationId",
                table: "Categories",
                column: "OrganizationId");

            // Árbitro de la unicidad por tenant (regla 2, D2): "Software" y "software" colisionan
            // (mismo NameKey normalizado), activa o inactiva.
            migrationBuilder.CreateIndex(
                name: "UX_Categories_OrganizationId_NameKey",
                table: "Categories",
                columns: new[] { "OrganizationId", "NameKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Priorities_OrganizationId",
                table: "Priorities",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "UX_Priorities_OrganizationId_NameKey",
                table: "Priorities",
                columns: new[] { "OrganizationId", "NameKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Categories_OrganizationId_NameKey",
                table: "Categories");

            migrationBuilder.DropIndex(
                name: "IX_Categories_OrganizationId",
                table: "Categories");

            migrationBuilder.DropTable(
                name: "Categories");

            migrationBuilder.DropIndex(
                name: "UX_Priorities_OrganizationId_NameKey",
                table: "Priorities");

            migrationBuilder.DropIndex(
                name: "IX_Priorities_OrganizationId",
                table: "Priorities");

            migrationBuilder.DropTable(
                name: "Priorities");
        }
    }
}
