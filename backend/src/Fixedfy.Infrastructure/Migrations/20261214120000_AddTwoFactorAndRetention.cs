using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fixedfy.Infrastructure.Migrations
{
    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// Migración <b>ADITIVA</b> de una sola ola (plan 004 §6, tarea DB-01): NO toca columnas
    /// existentes. Crea las tablas hijas del agregado <c>User</c> (<c>RecoveryCodes</c>,
    /// <c>TwoFactorChallenges</c>), añade el estado 2FA y el marcador de anonimización a
    /// <c>Users</c>, <c>Memberships.DeactivatedAt</c> con su índice de apoyo del job de
    /// retención (H-10) y las columnas de metadatos de red de <c>AuditLogs</c> (S-02,
    /// históricos → NULL). Sin SQL específico de motor: solo APIs de <see cref="MigrationBuilder"/>;
    /// los tipos de columna se derivan del mapping de cada proveedor (Postgres: timestamptz,
    /// SQL Server: datetimeoffset, Sqlite: TEXT).
    /// </para>
    /// <para>
    /// <b>Backfill S-04 (confirmado por el usuario 2026-12-12)</b>: las memberships con
    /// <c>Status = 'Deactivated'</c> previas a la migración reciben
    /// <c>DeactivatedAt = &lt;reloj del despliegue&gt;</c> — instantánea capturada UNA sola vez
    /// por ejecución (variable local de <see cref="Up"/>, no <c>now()</c> por fila): su ventana
    /// de retención arranca conservadoramente en el despliegue. Las <c>Active</c> quedan NULL.
    /// Es la operación <see cref="UpdateData"/> condicional estándar de EF (UPDATE … WHERE
    /// Status = 'Deactivated'), ejecutada por el migrador de cada motor con parámetros.
    /// </para>
    /// <para>
    /// <b>Reversibilidad (Down)</b>: retira índices, tablas hijas y columnas. La pérdida es
    /// SOLO del estado nuevo (secreto/confirmación 2FA, marcador <c>IsAnonymized</c>,
    /// <c>DeactivatedAt</c>, metadatos de red de auditoría) — el estado previo 002/003 queda
    /// intacto. No hay producción con datos (H5 de 003); revertir se considera destructive
    /// solo para el estado 004, y por eso el Down existe y es completo.
    /// </para>
    /// <para>
    /// Tokens de concurrencia (S-05/H-06): <c>RecoveryCodes.UsedAt</c> y
    /// <c>TwoFactorChallenges.FailedCount</c> NO generan artefactos de BD; viven en el modelo
    /// (snapshot) y EF los materializa como predicado <c>WHERE original</c> en cada motor.
    /// </para>
    /// </remarks>
    public partial class AddTwoFactorAndRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // S-04: reloj del despliegue capturado UNA sola vez por ejecución de la migración
            // (nunca now() por fila): todas las memberships Desactivadas pre-004 comparten este
            // instante como arranque de su ventana de retención.
            var deploymentTimestamp = DateTimeOffset.UtcNow;

            migrationBuilder.AddColumn<string>(
                name: "TwoFactorSecretCipher",
                table: "Users",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TwoFactorEnabled",
                table: "Users",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TwoFactorConfirmedAt",
                table: "Users",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsAnonymized",
                table: "Users",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeactivatedAt",
                table: "Memberships",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IpAddress",
                table: "AuditLogs",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UserAgent",
                table: "AuditLogs",
                maxLength: 512,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RecoveryCodes",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    UserId = table.Column<Guid>(nullable: false),
                    Hash = table.Column<string>(maxLength: 128, nullable: false),
                    UsedAt = table.Column<DateTimeOffset>(nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecoveryCodes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecoveryCodes_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TwoFactorChallenges",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    UserId = table.Column<Guid>(nullable: false),
                    TokenHash = table.Column<string>(maxLength: 64, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(nullable: false),
                    FailedCount = table.Column<int>(nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TwoFactorChallenges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TwoFactorChallenges_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RecoveryCodes_UserId",
                table: "RecoveryCodes",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UX_TwoFactorChallenges_TokenHash",
                table: "TwoFactorChallenges",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TwoFactorChallenges_UserId",
                table: "TwoFactorChallenges",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_Memberships_Status_DeactivatedAt",
                table: "Memberships",
                columns: new[] { "Status", "DeactivatedAt" });

            // S-04: backfill conservador del reloj de retención pre-004 (despliegue), una única
            // actualización condicional. Las memberships Active/Invited NO se tocan (NULL).
            migrationBuilder.UpdateData(
                table: "Memberships",
                keyColumn: "Status",
                keyValue: "Deactivated",
                column: "DeactivatedAt",
                value: deploymentTimestamp);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Memberships_Status_DeactivatedAt",
                table: "Memberships");

            migrationBuilder.DropColumn(
                name: "DeactivatedAt",
                table: "Memberships");

            migrationBuilder.DropIndex(
                name: "UX_TwoFactorChallenges_TokenHash",
                table: "TwoFactorChallenges");

            migrationBuilder.DropIndex(
                name: "IX_TwoFactorChallenges_UserId",
                table: "TwoFactorChallenges");

            migrationBuilder.DropTable(
                name: "TwoFactorChallenges");

            migrationBuilder.DropIndex(
                name: "IX_RecoveryCodes_UserId",
                table: "RecoveryCodes");

            migrationBuilder.DropTable(
                name: "RecoveryCodes");

            migrationBuilder.DropColumn(
                name: "IpAddress",
                table: "AuditLogs");

            migrationBuilder.DropColumn(
                name: "UserAgent",
                table: "AuditLogs");

            migrationBuilder.DropColumn(
                name: "TwoFactorSecretCipher",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "TwoFactorEnabled",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "TwoFactorConfirmedAt",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "IsAnonymized",
                table: "Users");
        }
    }
}
