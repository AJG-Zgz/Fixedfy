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
    /// <b>Regla de traslado de datos (H5)</b>: SOLO se traslada el tenant del seed de desarrollo.
    /// Se crea aquí la organización <c>test-tenant</c> con id estable
    /// (<c>11111111-1111-1111-1111-111111111111</c>), que además es el id que consume
    /// <c>DevSeedData.TenantId</c>. Los usuarios con <c>TenantId</c> arbitrario o <c>null</c>
    /// quedan <b>sin membership</b> (login → <c>403 NoActiveMembership</c>): no hay camino de
    /// negocio para derivar su organización de forma segura y no se inventa una.
    /// </para>
    /// <para>
    /// Las <c>Memberships</c> del tenant del seed NO se insertan aquí: el id del usuario
    /// (<c>admin@fixedfy.test</c>) lo genera el dominio en runtime (<c>UserId.Create()</c>) y no es
    /// conocido en tiempo de autoría de la migración; <see cref="InsertData"/> solo admite valores
    /// literales (sin INSERT…SELECT agnóstico en <see cref="MigrationBuilder"/>). El seed
    /// idempotente (<see cref="Fixedfy.Infrastructure.Persistence.DevSeedRunner"/>) completa la
    /// membership <c>TenantAdmin</c>/<c>Active</c> del admin en runtime, con los índices únicos de
    /// esta migración como árbitro de carreras.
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

            // H5: traslado del tenant del seed (dev). Id estable = DevSeedData.TenantId.
            // La org nace activa (el invariante de último admin la exige; la membership la
            // completa DevSeedRunner en runtime).
            migrationBuilder.InsertData(
                table: "Organizations",
                columns: new[] { "Id", "Name", "Slug", "IsActive", "CreatedAt" },
                values: new object[,]
                {
                    {
                        Guid.Parse("11111111-1111-1111-1111-111111111111"),
                        "Test Tenant",
                        "test-tenant",
                        true,
                        new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
                    }
                });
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
