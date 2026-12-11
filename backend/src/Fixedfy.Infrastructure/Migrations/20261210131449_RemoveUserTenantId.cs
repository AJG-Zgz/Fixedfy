using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fixedfy.Infrastructure.Migrations
{
    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// Ola 2 de la ondulación de migraciones (H4, spec 003): retira la columna
    /// <c>Users.TenantId</c> junto a la corrección de sus consumidores (login/refresh resuelven el
    /// tenant EXCLUSIVAMENTE desde la <c>Membership</c>, F-02; el agregado <c>User</c> ya no lleva
    /// el campo). Sin SQL específico de motor: solo APIs de <see cref="MigrationBuilder"/>; el
    /// tipo de la columna del <c>Down</c> lo infiere cada proveedor del CLR
    /// (Postgres: uuid, SQL Server: uniqueidentifier, Sqlite: TEXT).
    /// </para>
    /// <para>
    /// <b>Regla de traslado de datos (H5)</b>: no hay traslado en esta migración — el único
    /// inquilino con datos (seed dev) ya fue trasladado por <c>AddTenancySchema</c> (ola 1) y el
    /// seed idempotente mantiene su membership. No existe producción con datos; el revert es
    /// <c>Down</c> (columna nullable vacía, sin datos que restaurar).
    /// </para>
    /// </remarks>
    public partial class RemoveUserTenantId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "Users");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "Users",
                nullable: true);
        }
    }
}
