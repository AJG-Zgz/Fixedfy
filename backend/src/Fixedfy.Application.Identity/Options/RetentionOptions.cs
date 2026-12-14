namespace Fixedfy.Application.Identity.Options;

/// <summary>
/// Retención de usuarios desactivados (spec 004, US-8/D4): el job de fondo anonimiza a los
/// usuarios inactivos cuyas TODAS sus memberships llevan <c>Deactivated</c> desde hace
/// ≥ <see cref="Days"/>. Sin UI; validación de binding (<c>Days >= 1</c>) en BE-03/BE-04.
/// </summary>
/// <remarks>
/// Binding real (<c>Retention:DeactivatedUsers</c>) en BE-03/BE-04. Defaults de producción:
/// <c>Enabled=true</c>, <c>Days=90</c>. Con <c>Enabled=false</c> el tick es NoOp observable
/// (H-14: sin auditoría, solo log del job).
/// </remarks>
public sealed class RetentionOptions
{
    public const string SectionName = "Retention:DeactivatedUsers";

    public bool Enabled { get; set; } = true;

    /// <summary>Días de gracia tras la desactivación de TODAS las memberships. Mínimo 1 (umbral estricto ≥).</summary>
    public int Days { get; set; } = 90;
}
