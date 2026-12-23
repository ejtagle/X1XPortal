using X1XPortalClient.Abstractions;

namespace X1XPortalClient.MercadoPlay;

/// <summary>Mercado Play's markets (Mercado Libre's eight streaming
/// countries).</summary>
internal static class MercadoPlayRegions
{
    public static readonly IReadOnlyList<ProviderRegion> List = new ProviderRegion[]
    {
        new("AR", CountryNames.Name("AR")),
        new("BR", CountryNames.Name("BR")),
        new("MX", CountryNames.Name("MX")),
        new("CL", CountryNames.Name("CL")),
        new("CO", CountryNames.Name("CO")),
        new("UY", CountryNames.Name("UY")),
        new("PE", CountryNames.Name("PE")),
        new("EC", CountryNames.Name("EC")),
    };
}