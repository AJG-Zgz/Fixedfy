using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fixedfy.Infrastructure.Migrations
{
    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// Migración <b>ADITIVA</b> del idioma preferido del usuario (spec 009, D5 — toque mínimo en
    /// Identity autorizado; tarea T3): añade SOLO la columna <c>Users.PreferredLanguage</c> (los
    /// usuarios EXISTENTES nacen con el default del producto «es», AGENTS §8 — backfill vía el
    /// default del <c>AddColumn</c>; las filas nuevas lo fija el agregado
    /// <c>User</c> con <see langword="es"/> en su inicializador). La allowlist es/en vive en el
    /// AGREGADO (<c>User.AllowedPreferredLanguages</c>/<c>User.UpdatePreferredLanguage</c>), no en
    /// BD: la columna no necesita CHECK ni catálogo — un valor corrupto pliega al default en el
    /// renderer de plantillas (fail-safe de la entrega, jamás rompe el envío).
    /// </para>
    /// <para>
    /// Sin SQL específico de motor y SIN <c>HasColumnType</c> de proveedor (neutral, MISMO patrón
    /// del fix de T2 en <c>AddNotifications</c> — el tipo de columna lo deriva el proveedor activo:
    /// Postgres <c>character varying(8)</c>, SQL Server <c>nvarchar(8)</c>, SQLite <c>TEXT</c>): el
    /// DDL del <c>Up()</c> aplica en dual-BD. La <c>Down</c> es reversible: retira la columna
    /// (pérdida SOLO de la preferencia — ningún flujo anterior la referencia).
    /// </para>
    /// </remarks>
    public partial class AddUserPreferredLanguage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PreferredLanguage",
                table: "Users",
                maxLength: 8,
                nullable: false,
                defaultValue: "es");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PreferredLanguage",
                table: "Users");
        }
    }
}
