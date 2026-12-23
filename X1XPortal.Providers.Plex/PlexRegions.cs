using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Plex;

/// <summary>Regions Plex serves (global service; these are the regions with
/// their own catalog/FAST-lineup routing). Shared by the VOD and live plugins.</summary>
internal static class PlexRegions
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
        new("AU", CountryNames.Name("AU")),
        new("NZ", CountryNames.Name("NZ")),
    };
}