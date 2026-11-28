namespace Fixedfy.Api.Contracts;

/// <summary>
/// Contrato de <c>GET /</c> (spec 001 §4). Se serializa en kebab-case por convención global:
/// <c>service-name</c>, <c>api-version</c>, <c>docs-url</c>, <c>health-url</c>.
/// </summary>
public sealed record ServiceInfo(
    string ServiceName,
    string ApiVersion,
    string DocsUrl,
    string HealthUrl);
