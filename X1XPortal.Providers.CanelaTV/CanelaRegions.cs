using X1XPortalClient.Abstractions;

namespace X1XPortalClient.CanelaTV;

/// <summary>Regions Canela.TV serves (verified via App Store data): US, MX, CO.
/// Shared by the VOD, live and EPG plugins so every instance of the plugin
/// declares the same region set.</summary>
internal static class CanelaRegions
{
    public static readonly IReadOnlyList<ProviderRegion> List = new ProviderRegion[]
    {
        new("US", CountryNames.Name("US")),
        new("MX", CountryNames.Name("MX")),
        new("CO", CountryNames.Name("CO")),
    };
}