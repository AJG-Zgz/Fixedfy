using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fixedfy.Infrastructure.Migrations
{
    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// Migración <b>ADITIVA</b> del ciclo de vida de la incidencia (spec 007, plan §4, tarea
    /// T3): NO toca columnas ni tablas existentes salvo AÑADIR las dos columnas nullable del
    /// ciclo de vida a <c>Incidents</c> (<c>AssignedTo</c>/<c>AssignedAt</c> — sin backfill:
    /// las incidencias de 006 quedan sin asignar, NULL). Crea las tablas
    /// <c>IncidentComments</c> (conversación de la raíz: entidad hija SIN FK física —
    /// integridad lógica, patrón 006; el enlace <c>IncidentId</c> lo estampa el repositorio
    /// desde la raíz cargada del tenant) y <c>AssignmentCounters</c> (contador del round-robin
    /// por <c>(OrganizationId, CategoryId)</c>, PK compuesta, patrón del
    /// <c>ReferenceCounter</c> de 006). Los índices de aislamiento de la convención de tenant
    /// (<c>IX_*_OrganizationId</c>) y el compuesto de lectura de la conversación salen del
    /// modelo (<c>TenantModelConvention</c> + configuraciones).
    /// </para>
    /// <para>
    /// Sin SQL específico de motor: solo APIs de <see cref="MigrationBuilder"/>; los tipos de
    /// columna se derivan del mapping de cada proveedor (Postgres: timestamptz/uuid, SQL
    /// Server: datetimeoffset/uniqueidentifier/nvarchar(5000), Sqlite: TEXT).
    /// </para>
    /// <para>
    /// <b>Reversibilidad (Down)</b>: retira índices, tablas y las dos columnas añadidas. La
    /// pérdida es SOLO del estado nuevo de 007 (asignaciones, conversación y rotación del pool
    /// — ningún flujo anterior los referencia): el estado previo 002/003/004/005/006 queda
    /// intacto.
    /// </para>
    /// </remarks>
    public partial class AddIncidentLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AssignedAt",
                table: "Incidents",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AssignedTo",
                table: "Incidents",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AssignmentCounters",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(nullable: false),
                    CategoryId = table.Column<Guid>(nullable: false),
                    LastNumber = table.Column<int>(nullable: false),
                    Version = table.Column<int>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssignmentCounters", x => new { x.OrganizationId, x.CategoryId });
                });

            migrationBuilder.CreateTable(
                name: "IncidentComments",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    AuthorId = table.Column<Guid>(nullable: false),
                    Body = table.Column<string>(maxLength: 5000, nullable: false),
                    IsInternal = table.Column<bool>(nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    IncidentId = table.Column<Guid>(nullable: false),
                    OrganizationId = table.Column<Guid>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentComments", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AssignmentCounters_OrganizationId",
                table: "AssignmentCounters",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentComments_OrganizationId",
                table: "IncidentComments",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentComments_OrganizationId_IncidentId_CreatedAt",
                table: "IncidentComments",
                columns: new[] { "OrganizationId", "IncidentId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AssignmentCounters");

            migrationBuilder.DropTable(
                name: "IncidentComments");

            migrationBuilder.DropColumn(
                name: "AssignedAt",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "AssignedTo",
                table: "Incidents");
        }
    }
}
