using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fixedfy.Infrastructure.Migrations
{
    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// Migración <b>ADITIVA</b> (H4, spec 003 ola 1): crea <c>Organizations</c> y
    /// <c>Memberships</c> con sus índices únicos globales (<c>UX_Organizations_Slug</c>,
    /// <c>UX_Memberships_UserId</c>), índice de aislamiento por convención
    /// (<c>IX_Memberships_OrganizationId</c>) y FKs restrictivas. NO toca columnas de
    /// <c>Users</c>: el drop de <c>Users.TenantId</c> es la segunda ola
    /// (<c>RemoveUserTenantId</c>) junto a la corrección de sus consumidores.
    /// </para>
    /// <para>
    /// Sin SQL específico de motor: solo APIs de <see cref="MigrationBuilder"/>; los tipos de
    /// columna se derivan del mapping de cada proveedor (Postgres/SQL Server/Sqlite).
    /// </para>
    /// <para>
    /// <b>Regla de seed (DB-001, spec 017)</b>: esta migración NO siembra datos. La organización
    /// <c>test-tenant</c> del desarrollo ya no se traslada aquí (<see cref="InsertData"/> retirado
    /// — hallazgo DB-001 del acta <c>specs/audits/2026-12-21-owasp-fase2.md</c>: una migración de
    /// esquema no debe llevar filas de negocio; sin despliegues productivos previos). El tenant de
    /// desarrollo completo (organización con id estable <c>DevSeedData.TenantId</c>, usuario
    /// <c>admin@fixedfy.test</c> y su membership <c>TenantAdmin</c>/<c>Active</c>) lo crea de forma
    /// IDEMPOTENTE <see cref="Fixedfy.Infrastructure.Persistence.DevSeedRunner"/>, exclusivamente
    /// en entornos sandbox (Development/Test). Una BD fresh migrada queda con <c>Organizations</c>
    /// a cero filas (el test lo fija). Las BDs de desarrollo previas conservan la fila insertada
    /// por la versión anterior de esta migración: se limpian a mano o se dejan (dev-only, mismo
    /// registro que habría dejado el runner).
    /// </para>
    /// <para>
    /// Los usuarios con <c>TenantId</c> arbitrario o <c>null</c> quedan <b>sin membership</b>
    /// (login → <c>403 NoActiveMembership</c>): no hay camino de negocio para derivar su
    /// organización de forma segura y no se inventa una.
    /// </para>
    /// </remarks>
    public partial class AddTenancySchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Organizations",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    Name = table.Column<string>(maxLength: 120, nullable: false),
                    Slug = table.Column<string>(maxLength: 50, nullable: false),
                    IsActive = table.Column<bool>(nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Organizations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Memberships",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    OrganizationId = table.Column<Guid>(nullable: false),
                    UserId = table.Column<Guid>(nullable: false),
                    Role = table.Column<string>(maxLength: 32, nullable: false),
                    Status = table.Column<string>(maxLength: 16, nullable: false),
                    PasswordChangeRequired = table.Column<bool>(nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    ActivatedAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Memberships", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Memberships_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Memberships_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Memberships_OrganizationId",
                table: "Memberships",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "UX_Memberships_UserId",
                table: "Memberships",
                column: "UserId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_Organizations_Slug",
                table: "Organizations",
                column: "Slug",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Memberships");

            migrationBuilder.DropTable(
                name: "Organizations");
        }
    }
}
