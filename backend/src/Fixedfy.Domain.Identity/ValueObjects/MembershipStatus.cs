using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Identity.ValueObjects;

/// <summary>
/// Estado del ciclo de vida de una <c>Membership</c> (spec 003, §3).
/// Transiciones válidas: <c>Invited → Active</c> y <c>Active ⇄ Deactivated</c>;
/// las valida la entidad <c>Membership</c> vía la raíz <c>Organization</c>.
/// Nombres sensibles a mayúsculas y coincidentes con el contrato API (<c>status</c> en JSON).
/// </summary>
public sealed class MembershipStatus : ValueObject
{
    public static readonly MembershipStatus Invited = new("Invited");
    public static readonly MembershipStatus Active = new("Active");
    public static readonly MembershipStatus Deactivated = new("Deactivated");

    private static readonly MembershipStatus[] All = [Invited, Active, Deactivated];

    public string Value { get; }

    private MembershipStatus(string value) => Value = value;

    public static Result<MembershipStatus> Create(string status)
    {
        if (string.IsNullOrWhiteSpace(status))
            return Result.Failure<MembershipStatus>(new Error("MembershipStatus.Empty", "Status is required"));

        var match = All.FirstOrDefault(candidate => string.Equals(candidate.Value, status, StringComparison.Ordinal));

        return match is null
            ? Result.Failure<MembershipStatus>(new Error("MembershipStatus.Unknown", $"Unknown status '{status}'"))
            : Result.Success(match);
    }

    public static implicit operator string(MembershipStatus status) => status.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
