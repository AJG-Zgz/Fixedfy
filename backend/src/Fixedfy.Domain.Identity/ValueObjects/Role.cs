using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Identity.ValueObjects;

/// <summary>
/// Rol de una <c>Membership</c> (spec 003, §2). Es la asignación en la membership la que otorga
/// permisos (resueltos por BD por petición); este VO solo modela el rol. Los nombres son
/// sensibles a mayúsculas y coinciden con el contrato API (<c>role</c> en JSON).
/// </summary>
public sealed class Role : ValueObject
{
    public static readonly Role TenantAdmin = new("TenantAdmin");
    public static readonly Role Agent = new("Agent");
    public static readonly Role Reporter = new("Reporter");

    private static readonly Role[] All = [TenantAdmin, Agent, Reporter];

    public string Value { get; }

    private Role(string value) => Value = value;

    public static Result<Role> Create(string role)
    {
        if (string.IsNullOrWhiteSpace(role))
            return Result.Failure<Role>(new Error("Role.Empty", "Role is required"));

        var match = All.FirstOrDefault(candidate => string.Equals(candidate.Value, role, StringComparison.Ordinal));

        return match is null
            ? Result.Failure<Role>(new Error("Role.Unknown", $"Unknown role '{role}'"))
            : Result.Success(match);
    }

    /// <summary>El rol administra la organización (puede gestionar usuarios y roles).</summary>
    public bool IsTenantAdmin => string.Equals(Value, TenantAdmin.Value, StringComparison.Ordinal);

    public static implicit operator string(Role role) => role.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
