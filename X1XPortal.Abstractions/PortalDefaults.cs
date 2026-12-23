using System.Text.Json.Serialization;

namespace X1XPortalClient.Portal;

/// <summary>One pooled anonymous seed (userId/userToken/sn) — shared contract
/// between the portal plugin and the session state in Abstractions.</summary>
public sealed class SeedEntry
{
    [JsonPropertyName("userId")]    public string UserId    { get; set; } = "";
    [JsonPropertyName("userToken")] public string UserToken { get; set; } = "";
    [JsonPropertyName("sn")]        public string Sn        { get; set; } = "";
    [JsonPropertyName("customer")]  public string Customer  { get; set; } = "";
    [JsonPropertyName("jwtToken")]  public string JwtToken  { get; set; } = "";
    [JsonPropertyName("exp")]       public long   Exp       { get; set; }  // unix seconds, 0 = no expiry
}

/// <summary>The default portal servers offered in the sign-in form (kept in the
/// contracts so the app can list them without referencing the backend plugin).</summary>
public static class PortalDefaults
{
    public static readonly string[] Servers =
    {
        "fuxok.nguvmqhpk.com",
        "mptec.dhkrxuzcy.com",
    };
}

/// <summary>Outcome of a portal account login (the plugin's internal envelope
/// result projected onto the contract, so the app never sees PortalResult&lt;T&gt;).</summary>
public sealed record PortalLoginResult(string ReturnCode, LoginData? Data, string? ErrorMessage);
