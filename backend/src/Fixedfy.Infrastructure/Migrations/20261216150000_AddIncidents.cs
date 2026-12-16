using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fixedfy.Infrastructure.Migrations
{
    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// Migración <b>ADITIVA</b> del ticketing de incidencias (spec 006, plan §4, tarea T3): NO
    /// toca columnas ni tablas existentes. Crea las tablas <c>Incidents</c> (raíz del agregado,
    /// con el índice único <c>(OrganizationId, Reference)</c> que arbitra la unicidad de la
    /// referencia humana D1 y el índice de consulta <c>(OrganizationId, CreatedAt)</c> de la
    /// lista US-2) y <c>ReferenceCounters</c> (una fila por tenant con el último número
    /// emitido). El índice de aislamiento de la convención de tenant
    /// (<c>IX_*_OrganizationId</c>) sale de <c>TenantModelConvention</c>. Sin FKs: la validez
    /// de taxonomía/actor es lógica (validación activa+tenant en Application, D6; ActorId
    /// opaco, §3) y evita cascadas sobre datos que jamás se borran físicamente.
    /// </para>
    /// <para>
    /// Sin backfill: tablas nuevas vacías (el contador se materializa perezosamente con el
    /// primer incidente del tenant). Sin SQL específico de motor: solo APIs de
    /// <see cref="MigrationBuilder"/>; los tipos de columna se derivan del mapping de cada
    /// proveedor (Postgres: timestamptz/uuid/text, SQL Server:
    /// datetimeoffset/uniqueidentifier/nvarchar(max), Sqlite: TEXT).
    /// </para>
    /// <para>
    /// <b>Reversibilidad (Down)</b>: retira índices y tablas. La pérdida es SOLO del estado
    /// nuevo (incidencias y contadores — ningún flujo anterior los referencia): el estado previo
    /// 002/003/004/005 queda intacto.
    /// </para>
    /// </remarks>
    public partial class AddIncidents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Incidents",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    OrganizationId = table.Column<Guid>(nullable: false),
                    Reference = table.Column<string>(maxLength: 16, nullable: false),
                    Title = table.Column<string>(maxLength: 150, nullable: false),
                    DescriptionMarkdown = table.Column<string>(nullable: false),
                    CategoryId = table.Column<Guid>(nullable: false),
                    PriorityId = table.Column<Guid>(nullable: false),
                    Status = table.Column<string>(maxLength: 20, nullable: false),
                    CreatedBy = table.Column<Guid>(nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Incidents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReferenceCounters",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(nullable: false),
                    LastNumber = table.Column<int>(nullable: false),
                    Version = table.Column<int>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReferenceCounters", x => x.OrganizationId);
                });

            // Índice de aislamiento de la convención de tenant (TenantModelConvention).
            migrationBuilder.CreateIndex(
                name: "IX_Incidents_OrganizationId",
                table: "Incidents",
                column: "OrganizationId");

            // Consulta de la lista (US-2): filtro por tenant + ventana temporal.
            migrationBuilder.CreateIndex(
                name: "IX_Incidents_OrganizationId_CreatedAt",
                table: "Incidents",
                columns: new[] { "OrganizationId", "CreatedAt" });

            // Árbitro FINAL de la unicidad de la referencia por tenant (regla 2, D1): ante
            // carrera, el repositorio traduce la violación a ReferenceConflictException y el
            // caso de uso reintenta con un nuevo número del contador (máx. 3).
            migrationBuilder.CreateIndex(
                name: "UX_Incidents_OrganizationId_Reference",
                table: "Incidents",
                columns: new[] { "OrganizationId", "Reference" },
                unique: true);

            // Índice de aislamiento de la convención de tenant (redundante con la PK del
            // contador: get-or-create de la convención, uniforme con el resto del modelo).
            migrationBuilder.CreateIndex(
                name: "IX_ReferenceCounters_OrganizationId",
                table: "ReferenceCounters",
                column: "OrganizationId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ReferenceCounters_OrganizationId",
                table: "ReferenceCounters");

            migrationBuilder.DropTable(
                name: "ReferenceCounters");

            migrationBuilder.DropIndex(
                name: "UX_Incidents_OrganizationId_Reference",
                table: "Incidents");

            migrationBuilder.DropIndex(
                name: "IX_Incidents_OrganizationId_CreatedAt",
                table: "Incidents");

            migrationBuilder.DropIndex(
                name: "IX_Incidents_OrganizationId",
                table: "Incidents");

            migrationBuilder.DropTable(
                name: "Incidents");
        }
    }
}
