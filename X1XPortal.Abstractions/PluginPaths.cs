namespace X1XPortalClient.Abstractions;

/// <summary>The three plugin kinds.  Each kind lives in its own folder under
/// <c>plugins\</c> beside the executable:
///   <list type="bullet">
///   <item><c>plugins\vod</c>    — VOD / LiveTV content providers (<see cref="IContentProvider"/>,
///         <see cref="ILiveChannelListProvider"/>, <see cref="IEpgProvider"/>, …), loaded by <see cref="ProviderHost"/>.</item>
///   <item><c>plugins\socks5</c> — SOCKS5 list providers (<see cref="ISocks5ListProvider"/>), one plugin per source.</item>
///   <item><c>plugins\cdm</c>    — CDM plugins (<see cref="IWidevineCdm"/>), one plugin per CDM implementation.</item>
///   </list>
/// The portal backend (IPortalBackend) is loaded from <c>plugins\vod</c> as well.</summary>
public enum PluginKind
{
    Vod,
    Socks5,
    Cdm,
}

public static class PluginPaths
{
    public static string Root => Path.Combine(AppContext.BaseDirectory, "plugins");

    public static string Vod => Path.Combine(Root, "vod");
    public static string Socks5 => Path.Combine(Root, "socks5");
    public static string Cdm => Path.Combine(Root, "cdm");

    public static string Directory(PluginKind kind) => kind switch
    {
        PluginKind.Vod => Vod,
        PluginKind.Socks5 => Socks5,
        PluginKind.Cdm => Cdm,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
