using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Infrastructure.Tests.TestSupport;

/// <summary>
/// Fábrica de tests (spec 004): usuario <c>User</c> enrolado y confirmado (2FA activo),
/// construido SIEMPRE por la raíz del agregado — jamás seteando estado interno.
/// </summary>
public static class TwoFactorTestUsers
{
    public static User CreateEnrolledAndConfirmed(IDateTimeProvider clock, string email)
    {
        var user = User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash("hash"),
            clock).Value;

        var enrolled = user.BeginTwoFactorEnrollment(
            TwoFactorSecret.Create("cipher-opaca").Value,
            clock);
        Assert.True(enrolled.IsSuccess, $"BeginTwoFactorEnrollment falló: {enrolled.Error.Code}");

        var confirmed = user.ConfirmTwoFactor(clock);
        Assert.True(confirmed.IsSuccess, $"ConfirmTwoFactor falló: {confirmed.Error.Code}");

        return user;
    }
}
