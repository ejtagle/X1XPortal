using System.Text.Json;
using System.Text.Json.Nodes;

namespace X1XPortalClient.PrimeVideo;

/// <summary>
/// Prime Video authenticated playback-resource client (from the Unshackle
/// AMZN service, the TV "LivingRoom" flow):
///   1. GET {manifestHost}/lrcedge/.../profiles/profileSelection (device bearer)
///      → default profileId.
///   2. POST api.amazon.com/auth/token (refresh token) → actor_access_token.
///   3. GET {manifestHost}/lrcedge/.../detailsPage/detailsPageATF (actor bearer)
///      → resource.actions[].metadata.playbackExperienceMetadata.playbackEnvelope.
///   4. POST {manifestHost}/playback/prs/GetVodPlaybackResources (device bearer)
///      → vodPlaybackUrls.result.playbackUrls.urlSets[] (+ urlMetadata).
///   5. POST {manifestHost}/playback/drm-vod/GetWidevineLicense
///      → { widevineLicense } (base64) for a CDM challenge.
/// The DASH-CDM proxy that consumes (4)/(5) is a follow-up slice; this class
/// only fetches/parses resources. All parsing is tolerant: malformed or
/// error responses yield null/empty, never throw.
/// </summary>
public static class PrimePlaybackClient
{
    public const string ManifestHostUs = "atv-ps.amazon.com";
    public const string MarketplaceUs = "ATVPDKIKX0DER";

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    // ── Parsers (pure, fixture-tested) ──

    /// <summary>Default (or first) profileId from a profileSelection response.</summary>
    public static string? ParseProfileId(JsonElement root)
    {
        if (!root.TryGetProperty("resource", out var res) ||
            !res.TryGetProperty("profiles", out var profiles) || profiles.ValueKind != JsonValueKind.Array)
            return null;
        JsonElement? fallback = null;
        foreach (var p in profiles.EnumerateArray())
        {
            var id = Str(p, "profileId");
            if (string.IsNullOrEmpty(id)) continue;
            if (p.TryGetProperty("isDefaultProfile", out var d) && d.ValueKind == JsonValueKind.True) return id;
            fallback ??= p;
        }
        return fallback is not null ? Str(fallback.Value, "profileId") : null;
    }

    /// <summary>actor_access_token from an auth/token response.</summary>
    public static string? ParseActorToken(JsonElement root)
    {
        if (!root.TryGetProperty("device_tokens", out var tokens) || tokens.ValueKind != JsonValueKind.Array ||
            tokens.GetArrayLength() == 0) return null;
        var first = tokens[0];
        if (!first.TryGetProperty("actor_access_token", out var a)) return null;
        return Str(a, "token");
    }

    /// <summary>playbackEnvelope string from a detailsPageATF response.</summary>
    public static string? ExtractPlaybackEnvelope(JsonElement root)
    {
        if (!root.TryGetProperty("resource", out var res) ||
            !res.TryGetProperty("actions", out var actions) || actions.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var action in actions.EnumerateArray())
        {
            if (!action.TryGetProperty("metadata", out var md)) continue;
            if (!md.TryGetProperty("playbackExperienceMetadata", out var pem)) continue;
            var envelope = Str(pem, "playbackEnvelope");
            if (!string.IsNullOrEmpty(envelope)) return envelope;
        }
        return null;
    }

    /// <summary>One manifest URL set from vodPlaybackUrls.</summary>
    public sealed record UrlSet(string Url, string? Cdn, string? ConsumptionId);

    /// <summary>urlSets + streaming protocol from a GetVodPlaybackResources response.</summary>
    public static (IReadOnlyList<UrlSet> UrlSets, string? Protocol) ParseUrlSets(JsonElement root)
    {
        var result = new List<UrlSet>();
        string? protocol = null;
        if (root.TryGetProperty("vodPlaybackUrls", out var vod) &&
            vod.TryGetProperty("result", out var res) &&
            res.TryGetProperty("playbackUrls", out var pu))
        {
            if (pu.TryGetProperty("urlMetadata", out var um))
                protocol = Str(um, "streamingProtocol");
            if (pu.TryGetProperty("urlSets", out var sets) && sets.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in sets.EnumerateArray())
                {
                    var url = Str(s, "url");
                    if (string.IsNullOrEmpty(url)) continue;
                    result.Add(new UrlSet(url, Str(s, "cdn"), Str(s, "consumptionId")));
                }
            }
        }
        return (result, protocol);
    }

    /// <summary>base64 Widevine license string from a GetWidevineLicense
    /// response: `widevineLicense` may be a plain string or an object with a
    /// `license` member (both shapes occur in the AMZN reference).</summary>
    public static string? ParseLicense(JsonElement root)
    {
        if (!root.TryGetProperty("widevineLicense", out var v)) return null;
        if (v.ValueKind == JsonValueKind.String) return v.GetString();
        if (v.ValueKind == JsonValueKind.Object) return Str(v, "license");
        return null;
    }

    // ── Request builders (pure, fixture-tested) ──

    /// <summary>auth/token request body for the actor_access_token exchange.</summary>
    public static JsonObject BuildActorTokenRequest(string profileId, string deviceType, string refreshToken) =>
        new()
        {
            ["actor_id"] = profileId,
            ["app_name"] = "AIV",
            ["requested_token_type"] = "actor_access_token",
            ["source_token_type"] = "refresh_token",
            ["source_device_tokens"] = new JsonArray
            {
                new JsonObject
                {
                    ["device_type"] = deviceType,
                    ["account_refresh_token"] = new JsonObject { ["token"] = refreshToken },
                },
            },
        };

    /// <summary>GetVodPlaybackResources body (AndroidPlayer / Widevine DASH
    /// variant from the AMZN reference). `quality` caps maxVideoResolution;
    /// `hdr` selects the dynamic-range format.</summary>
    public static JsonObject BuildManifestPayload(string titleId, string playbackEnvelope,
        string quality = "UHD", string hdr = "None")
    {
        string maxRes = quality.ToUpperInvariant() switch
        {
            "UHD" => "2160p",
            "HD" => "1080p",
            "SD" => "480p",
            _ => "2160p",
        };
        JsonObject Tech() => new()
        {
            ["bitrateAdaptations"] = new JsonArray { "CVBR", "CBR" },
            ["codecs"] = new JsonArray { "H265" },
            ["drmType"] = "Widevine",
            ["drmKeyScheme"] = "DualKey",
            ["drmStrength"] = "L40",
            ["dynamicRangeFormats"] = new JsonArray { hdr },
            ["edgeDeliveryAuthorizationSchemes"] = new JsonArray { "PVExchangeV1", "Transparent" },
            ["fragmentRepresentations"] = new JsonArray { "ByteOffsetRange", "SeparateFile" },
            ["frameRates"] = new JsonArray { "Standard", "High" },
            ["segmentInfoType"] = "Base",
            ["stitchType"] = "MultiPeriod",
            ["timedTextRepresentations"] = new JsonArray { "BurnedIn", "NotInManifestNorStream", "SeparateStreamInManifest" },
            ["trickplayRepresentations"] = new JsonArray { "NotInManifestNorStream" },
            ["variableAspectRatio"] = "supported",
            ["vastTimelineType"] = "Absolute",
            ["manifestThinningToSupportedResolution"] = "Forbidden",
        };
        return new JsonObject
        {
            ["globalParameters"] = new JsonObject
            {
                ["deviceCapabilityFamily"] = "AndroidPlayer",
                ["playbackEnvelope"] = playbackEnvelope,
                ["capabilityDiscriminators"] = new JsonObject
                {
                    ["discriminators"] = new JsonObject { ["software"] = new JsonObject(), ["version"] = 1 },
                },
            },
            ["auditPingsRequest"] = new JsonObject
            {
                ["device"] = new JsonObject { ["category"] = "Tv", ["platform"] = "Android" },
            },
            ["playbackDataRequest"] = new JsonObject(),
            ["timedTextUrlsRequest"] = new JsonObject
            {
                ["supportedTimedTextFormats"] = new JsonArray { "TTMLv2", "DFXP" },
            },
            ["trickplayUrlsRequest"] = new JsonObject(),
            ["transitionTimecodesRequest"] = new JsonObject(),
            ["vodPlaybackUrlsRequest"] = new JsonObject
            {
                ["ads"] = new JsonObject(),
                ["device"] = new JsonObject
                {
                    ["displayBasedVending"] = "supported",
                    ["displayHeight"] = 2304,
                    ["displayWidth"] = 4096,
                    ["streamingTechnologies"] = new JsonObject { ["DASH"] = Tech() },
                    ["acceptedCreativeApis"] = new JsonArray(),
                    ["category"] = "Tv",
                    ["hdcpLevel"] = "2.2",
                    ["maxVideoResolution"] = maxRes,
                    ["platform"] = "Android",
                    ["supportedStreamingTechnologies"] = new JsonArray { "DASH" },
                },
                ["playbackCustomizations"] = new JsonObject(),
                ["playbackSettingsRequest"] = new JsonObject
                {
                    ["firmware"] = "UNKNOWN",
                    ["playerType"] = "xp",
                    ["responseFormatVersion"] = "1.0.0",
                    ["titleId"] = titleId,
                },
            },
            ["vodXrayMetadataRequest"] = new JsonObject
            {
                ["xrayDeviceClass"] = "normal",
                ["xrayPlaybackMode"] = "playback",
                ["xrayToken"] = "XRAY_WEB_2023_V2",
            },
        };
    }

    /// <summary>GetWidevineLicense body (device-token / LivingRoomPlayer variant).</summary>
    public static JsonObject BuildLicensePayload(string playbackEnvelope, string base64Challenge, string? keyId = null)
    {
        var body = new JsonObject
        {
            ["playbackEnvelope"] = playbackEnvelope,
            ["licenseChallenge"] = base64Challenge,
            ["deviceCapabilityFamily"] = "LivingRoomPlayer",
            ["packagingFormat"] = "MPEG_DASH",
            ["includeHdcpTestKey"] = true,
        };
        if (!string.IsNullOrEmpty(keyId)) body["keyId"] = keyId.ToUpperInvariant();
        return body;
    }
}
