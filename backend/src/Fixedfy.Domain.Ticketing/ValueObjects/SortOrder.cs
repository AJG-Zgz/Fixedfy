using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Orden de presentación de una prioridad (spec 005, §3): entero 1..100. Es la base del
/// ordenamiento de la lista (US-2); los empates los rompe Application por <c>NameKey</c>
/// (el dominio no impone orden total entre agregados).
/// </summary>
public sealed class SortOrder : ValueObject
{
    public const int MinValue = 1;
    public const int MaxValue = 100;

    public int Value { get; }

    private SortOrder(int value) => Value = value;

    public static Result<SortOrder> Create(int value)
    {
        if (value < MinValue)
            return Result.Failure<SortOrder>(new Error("SortOrder.BelowMinimum", $"Sort order must be at least {MinValue}"));

        if (value > MaxValue)
            return Result.Failure<SortOrder>(new Error("SortOrder.AboveMaximum", $"Sort order cannot exceed {MaxValue}"));

        return Result.Success(new SortOrder(value));
    }

    public static implicit operator int(SortOrder sortOrder) => sortOrder.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
