using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Identity.ValueObjects;

/// <summary>
/// VO de política de contraseñas (spec 003, §6): mínimo 8 caracteres con mayúscula + minúscula +
/// dígito + símbolo. Validada en Domain, no en UI; el seed dev <c>Admin123!</c> la cumple.
/// </summary>
/// <remarks>
/// <para>
/// <b>Importante (seguridad):</b> este VO contiene la contraseña <b>en claro</b> de forma
/// TRANSITORIA: nace del comando de Application, se valida aquí y se hashea de inmediato con
/// Argon2id. <see cref="PasswordHash"/> sigue siendo el único VO persistible (el hash); una
/// <see cref="Password"/> jamás se persiste, se loguea ni aparece en diffs de auditoría (§8).
/// </para>
/// </remarks>
public sealed class Password : ValueObject
{
    /// <summary>Longitud mínima exigida por la política.</summary>
    public const int MinimumLength = 8;

    /// <summary>Techo generoso para acotar el trabajo de Argon2id ante entradas enormes.</summary>
    public const int MaximumLength = 128;

    public string Value { get; }

    private Password(string value) => Value = value;

    public static Result<Password> Create(string password)
    {
        if (string.IsNullOrWhiteSpace(password))
            return Result.Failure<Password>(new Error("Password.Empty", "Password is required"));

        if (password.Length < MinimumLength)
            return Result.Failure<Password>(new Error("Password.TooShort", $"Password must be at least {MinimumLength} characters"));

        if (password.Length > MaximumLength)
            return Result.Failure<Password>(new Error("Password.TooLong", $"Password cannot exceed {MaximumLength} characters"));

        if (!password.Any(char.IsUpper))
            return Result.Failure<Password>(new Error("Password.MissingUppercase", "Password must contain an uppercase letter"));

        if (!password.Any(char.IsLower))
            return Result.Failure<Password>(new Error("Password.MissingLowercase", "Password must contain a lowercase letter"));

        if (!password.Any(char.IsDigit))
            return Result.Failure<Password>(new Error("Password.MissingDigit", "Password must contain a digit"));

        if (!password.Any(IsSymbolCharacter))
            return Result.Failure<Password>(new Error("Password.MissingSymbol", "Password must contain a symbol"));

        return Result.Success(new Password(password));
    }

    /// <summary>Símbolo: puntuación o símbolo Unicode explícito (los espacios no cuentan).</summary>
    private static bool IsSymbolCharacter(char character) =>
        char.IsPunctuation(character) || char.IsSymbol(character);

    /// <summary>Nunca expone la contraseña en claro (ni en logs ni en mensajes de fallo de tests).</summary>
    public override string ToString() => "[PROTECTED]";

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }
}
