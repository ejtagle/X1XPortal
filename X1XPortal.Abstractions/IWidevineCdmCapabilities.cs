namespace X1XPortalClient.Abstractions;

/// <summary>Optional capability of a CDM plugin (see <see cref="IWidevineCdm"/>):
/// KIDs that the CDM reported as usable after the last <c>Update</c>.  Used by
/// providers (e.g. MercadoPlay) to pick the video track whose KID the licence
/// actually covers, without depending on a concrete CDM class.</summary>
public interface IWidevineKeyInventory
{
    IReadOnlyList<byte[]> UsableKeyIds { get; }
}

/// <summary>Optional capability of a CDM plugin: a human-readable name shown
/// in the status bar / CDM info dialog.</summary>
public interface IWidevineCdmInfo
{
    string DisplayName { get; }
}
