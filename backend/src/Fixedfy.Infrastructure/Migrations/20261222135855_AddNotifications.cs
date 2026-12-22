using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fixedfy.Infrastructure.Migrations
{
    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// Migración <b>ADITIVA</b> de las notificaciones (spec 009, plan §4, tarea T2): crea SOLO la
    /// tabla <c>Notifications</c> (raíz del agregado <c>Notification</c>) y sus índices, SIN
    /// backfill (no hay datos previos de notificaciones) y SIN tocar ninguna tabla/columna
    /// existente. Sin FK física (integridad lógica, patrón 006/008): el enlace con Incidentes
    /// (<c>IncidentId</c>) y Usuarios (<c>RecipientUserId</c>) es lógico — Guids opacos de sus
    /// contextos, jamás referencias cruzadas entre bounded contexts (AGENTS §2/§3). Índices:
    /// <c>IX_Notifications_OrganizationId</c> (aislamiento de la convención de tenant),
    /// <c>IX_Notifications_OrganizationId_RecipientUserId_ReadAt</c> (feed del destinatario
    /// US-4/badge) y <c>IX_Notifications_Status</c> (cola de entrega de email del job US-3;
    /// índice NORMAL sin filtro parcial — portable, ver
    /// <c>NotificationConfiguration</c>). La <c>Down</c> es reversible: retira los índices y la
    /// tabla (pérdida SOLO del estado nuevo de 009 — ningún flujo anterior la referencia).
    /// </para>
    /// <para>
    /// Sin SQL específico de motor: solo APIs de <see cref="MigrationBuilder"/>; los tipos de
    /// columna se derivan del mapping de cada proveedor (Postgres: timestamptz/uuid, SQL
    /// Server: datetimeoffset/uniqueidentifier/nvarchar, Sqlite: TEXT).
    /// </para>
    /// </remarks>
    public partial class AddNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Notifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    OrganizationId = table.Column<Guid>(nullable: false),
                    RecipientUserId = table.Column<Guid>(nullable: false),
                    Type = table.Column<int>(nullable: false),
                    Channel = table.Column<int>(nullable: false),
                    Status = table.Column<int>(nullable: false),
                    Attempts = table.Column<int>(nullable: false),
                    LastErrorCode = table.Column<string>(maxLength: 64, nullable: true),
                    IncidentId = table.Column<Guid>(nullable: true),
                    PayloadRef = table.Column<string>(maxLength: 16, nullable: true),
                    OccurredAt = table.Column<DateTimeOffset>(nullable: false),
                    SentAt = table.Column<DateTimeOffset>(nullable: true),
                    ReadAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Notifications", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_OrganizationId",
                table: "Notifications",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_OrganizationId_RecipientUserId_ReadAt",
                table: "Notifications",
                columns: new[] { "OrganizationId", "RecipientUserId", "ReadAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_Status",
                table: "Notifications",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Notifications");
        }
    }
}
