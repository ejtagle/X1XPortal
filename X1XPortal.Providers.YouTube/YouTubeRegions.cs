using X1XPortalClient.Abstractions;

namespace X1XPortalClient.YouTube;

/// <summary>Regions YouTube serves; the country mainly affects the catalog and
/// trending (YouTube itself is global).</summary>
internal static class YouTubeRegions
{
    public static readonly IReadOnlyList<ProviderRegion> List = new ProviderRegion[]
    {
        new("US", CountryNames.Name("US")),
        new("AR", CountryNames.Name("AR")),
        new("MX", CountryNames.Name("MX")),
        new("CO", CountryNames.Name("CO")),
        new("CL", CountryNames.Name("CL")),
        new("PE", CountryNames.Name("PE")),
        new("BR", CountryNames.Name("BR")),
        new("ES", CountryNames.Name("ES")),
        new("UK", CountryNames.Name("UK")),
        new("DE", CountryNames.Name("DE")),
        new("FR", CountryNames.Name("FR")),
        new("IT", CountryNames.Name("IT")),
        new("CA", CountryNames.Name("CA")),
        new("JP", CountryNames.Name("JP")),
        new("IN", CountryNames.Name("IN")),
        new("AU", CountryNames.Name("AU")),
    };
}