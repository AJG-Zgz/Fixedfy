using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fixedfy.Infrastructure.Migrations
{
    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// Migración <b>ADITIVA</b> de los adjuntos de la incidencia (spec 008, plan §4, tarea T3):
    /// crea SOLO la tabla <c>Attachments</c> (metadatos de la entidad hija
    /// <c>Fixedfy.Domain.Ticketing.Attachment</c> de la raíz <c>Incident</c>) y sus índices, SIN
    /// backfill (no hay datos previos de adjuntos) y SIN tocar ninguna tabla/columna existente.
    /// Sin FK física (integridad lógica, patrón 006/007): el enlace <c>IncidentId</c>/<c>
    /// OrganizationId</c> lo estampa el repositorio SIEMPRE desde la raíz propietaria del tenant.
    /// Los índices: <c>IX_Attachments_OrganizationId</c> (aislamiento de la convención de
    /// tenant), <c>UX_Attachments_OrganizationId_StorageKey</c> (árbitro único-tenant del lookup
    /// de descarga D5/US-2) y <c>IX_Attachments_OrganizationId_IncidentId_CreatedAt</c> (listado
    /// del detalle US-3). La <c>Down</c> es reversible: retira los índices y la tabla (pérdida
    /// SOLO del estado nuevo de 008 — ningún flujo anterior la referencia).
    /// </para>
    /// <para>
    /// Sin SQL específico de motor: solo APIs de <see cref="MigrationBuilder"/>; los tipos de
    /// columna se derivan del mapping de cada proveedor (Postgres: timestamptz/uuid, SQL
    /// Server: datetimeoffset/uniqueidentifier/nvarchar, Sqlite: TEXT).
    /// </para>
    /// </remarks>
    public partial class AddAttachments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Attachments",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    StorageKey = table.Column<string>(maxLength: 128, nullable: false),
                    FileName = table.Column<string>(maxLength: 255, nullable: false),
                    ContentType = table.Column<string>(maxLength: 127, nullable: false),
                    SizeBytes = table.Column<long>(nullable: false),
                    UploadedBy = table.Column<Guid>(nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    IncidentId = table.Column<Guid>(nullable: false),
                    OrganizationId = table.Column<Guid>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Attachments", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Attachments_OrganizationId",
                table: "Attachments",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_Attachments_OrganizationId_IncidentId_CreatedAt",
                table: "Attachments",
                columns: new[] { "OrganizationId", "IncidentId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "UX_Attachments_OrganizationId_StorageKey",
                table: "Attachments",
                columns: new[] { "OrganizationId", "StorageKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Attachments");
        }
    }
}
