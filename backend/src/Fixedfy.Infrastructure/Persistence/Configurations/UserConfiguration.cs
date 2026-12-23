using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>Mapeo EF agnóstico de <see cref="User"/> (spec 002).</summary>
public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("Users");
        builder.HasKey(user => user.Id);

        builder.Property(user => user.Id)
            .HasConversion(id => id.Value, value => UserId.From(value))
            .ValueGeneratedNever();

        builder.Property(user => user.Email)
            .HasConversion(email => email.Value, value => Email.Create(value).Value)
            .HasMaxLength(254)
            .IsRequired();

        builder.Property(user => user.PasswordHash)
            .HasConversion(hash => hash.Value, value => PasswordHash.CreateFromHash(value))
            .HasMaxLength(512)
            .IsRequired();

        // Spec 003, ola 2 (H4): la columna `Users.TenantId` ha sido RETIRADA (migración
        // `RemoveUserTenantId`). El tenant activo vive en `Membership` (D4); el filtro global de
        // la convención nunca aplicó a Users (no declara OrganizationId).
        builder.Property(user => user.IsActive).IsRequired();
        builder.Property(user => user.AccessFailedCount).IsRequired();
        builder.Property(user => user.LockoutEnd);
        builder.Property(user => user.CreatedAt).IsRequired();
        builder.Property(user => user.LastLoginAt);

        // Spec 004 (§6/DB-01): estado 2FA aditivo (migración `AddTwoFactorAndRetention`).
        //
        // La cifra opaca del secreto TOTP (D5/H-01) se persiste vía el VO convertido a string.
        // El converter usa `Value` —la CIFRA REAL que Application cifró con `ISecretProtector`
        // (AES-256-GCM, nonce+tag+ciphertext en Base64)— y NUNCA `ToString()`, que por diseño
        // devuelve "[PROTECTED]" (patrón de `PasswordHash`; persistir el placeholder
        // corrompería el secreto irrecuperablemente). El converter no se serializa al snapshot
        // (limitación de EF documentada): el snapshot registra string?/512. La columna es
        // nullable: los usuarios sin enrolamiento guardan NULL.
        builder.Property(user => user.TwoFactorSecret)
            .HasConversion(secret => secret!.Value, value => TwoFactorSecret.Create(value).Value)
            .HasColumnName("TwoFactorSecretCipher")
            .HasMaxLength(512);

        builder.Property(user => user.TwoFactorEnabled).IsRequired();
        builder.Property(user => user.TwoFactorConfirmedAt);
        builder.Property(user => user.IsAnonymized).IsRequired();

        // Spec 009 (D5): idioma preferido del usuario (default «es» en Domain; la migración
        // `AddUserPreferredLanguage` rellena las filas existentes con el MISMO default). Sin
        // HasColumnType de proveedor (snapshot neutro, contrato agnóstico dual-BD): la longitud
        // es una cota defensiva del mapeo, la allowlist real vive en el agregado.
        builder.Property(user => user.PreferredLanguage)
            .HasMaxLength(User.PreferredLanguageMaxLength)
            .IsRequired();

        builder.Ignore(user => user.DomainEvents);

        // CO-006 (triage 8.2): unicidad GLOBAL del email. El índice compuesto (Email, TenantId)
        // dejaba un hueco: con TenantId NULL (o distinto) el mismo email admitía varias filas,
        // rompiendo la derivación de tenant en el login pre-autenticación (design §3).
        builder.HasIndex(user => user.Email)
            .IsUnique()
            .HasDatabaseName("UX_Users_Email");

        // ------------------------------------------------------------------ Spec 004: hijos del agregado
        //
        // Colecciones privadas `_twoFactorChallenges` / `_recoveryCodes`: la ÚNICA vía de mutación
        // es la raíz (patrón de `Organization` con `_memberships`); EF accede por el campo backing.
        //
        // Carga selectiva (ARCH-01 §4.2): `FixedfyDbContext` NO usa lazy loading (sin proxies ni
        // `UseLazyLoadingProxies`; verificada su ausencia en el proyecto), de modo que las
        // navegaciones solo se hidratan con Include/carga explícita: el login (sin Include) no
        // carga challenges ni códigos de recuperación. Navegación get-only ⇒ sin lazy loading
        // delegado posible.
        //
        // Delete-orphan (regla §6-1/§6-4): al vaciar la colección (consume de challenge,
        // reemplazo de códigos, anonimización) EF elimina las filas huérfanas. El FK en BD es
        // CASCADE: los hijos no tienen vida fuera del agregado (el borrado RGPD de usuarios es
        // anonimización EN SITIO, no borrado de fila — H-09; CO-010 Restrict sigue aplicando a
        // `Memberships`/`RefreshTokens`, entidades con ciclo de vida propio).
        builder.HasMany(user => user.TwoFactorChallenges)
            .WithOne()
            .HasForeignKey(challenge => challenge.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(user => user.TwoFactorChallenges)
            .HasField("_twoFactorChallenges")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(user => user.RecoveryCodes)
            .WithOne()
            .HasForeignKey(code => code.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(user => user.RecoveryCodes)
            .HasField("_recoveryCodes")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
