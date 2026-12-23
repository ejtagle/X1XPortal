using X1XPortalClient.Abstractions;

namespace X1XPortalClient.PlutoTV;

/// <summary>Regions Pluto TV geo-serves per egress IP (the boot call returns
/// the per-country stitcher). Shared by the VOD, live and EPG plugins so every
/// instance of the plugin declares the same region set.</summary>
internal static class PlutoRegions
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
        new("IT", CountryNames.Name("IT")),
        new("DE", CountryNames.Name("DE")),
        new("FR", CountryNames.Name("FR")),
        new("UK", CountryNames.Name("UK")),
        new("CA", CountryNames.Name("CA")),
    };
}