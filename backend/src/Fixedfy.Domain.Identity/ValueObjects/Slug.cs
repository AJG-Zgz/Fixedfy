using Fixedfy.Domain.Common;
using System.Text.RegularExpressions;

namespace Fixedfy.Domain.Identity.ValueObjects;

/// <summary>
/// Slug global de organización (spec 003, §3): minúsculas <c>[a-z0-9]</c>, guiones internos,
/// 3–50 caracteres. Sin normalizaciones creativas: lo que no cumpla el patrón se rechaza (400).
/// La unicidad global la arbitra el índice único en BD (F-05), no el dominio.
/// </summary>
public sealed class Slug : ValueObject
{
    /// <summary>Longitud mínima admitida (implícita también en la regex).</summary>
    public const int MinLength = 3;

    /// <summary>Longitud máxima admitida (implícita también en la regex).</summary>
    public const int MaxLength = 50;

    private static readonly Regex SlugRegex = new(
        @"^[a-z0-9](?:[a-z0-9-]{1,48}[a-z0-9])$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Slugs reservados no admitidos (decisión aprobada 2026-12-10, F-04):
    /// evitan colisiones con rutas/infraestructura de plataforma.
    /// </summary>
    public static readonly IReadOnlyList<string> ReservedSlugs =
    [
        "api", "admin", "www", "mail", "static", "auth", "support", "help", "app"
    ];

    public string Value { get; }

    private Slug(string value) => Value = value;

    public static Result<Slug> Create(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
            return Result.Failure<Slug>(new Error("Slug.Empty", "Slug is required"));

        if (slug.Length < MinLength)
            return Result.Failure<Slug>(new Error("Slug.TooShort", $"Slug must be at least {MinLength} characters"));

        if (slug.Length > MaxLength)
            return Result.Failure<Slug>(new Error("Slug.TooLong", $"Slug cannot exceed {MaxLength} characters"));

        if (!SlugRegex.IsMatch(slug))
            return Result.Failure<Slug>(new Error("Slug.InvalidFormat", "Slug format is invalid (lowercase letters, digits and internal hyphens)"));

        if (ReservedSlugs.Contains(slug, StringComparer.Ordinal))
            return Result.Failure<Slug>(new Error("Slug.Reserved", "Slug is reserved and cannot be used"));

        return Result.Success(new Slug(slug));
    }

    public static implicit operator string(Slug slug) => slug.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
