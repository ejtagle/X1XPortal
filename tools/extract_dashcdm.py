#!/usr/bin/env python3
"""Extract shared DASH helpers from FlowDashCdm.cs into X1XPortal.Providers.DashCdm
and re-point FlowDashCdm.cs / PrimeDashCdm.cs at the shared library."""
import re

ROOT = r"G:\workspace\X1XPortal"

def read(p):
    with open(p, encoding="utf-8") as f:
        return f.read()

def extract_between(text, start_marker, end_marker):
    """Return (extracted, remainder) removing [start_marker, end_marker) from text."""
    i = text.index(start_marker)
    j = text.index(end_marker, i)
    return text[i:j], text[:i] + text[j:]

# ── 1. Extract from Flow ────────────────────────────────────────────────────
flow_path = f"{ROOT}\\X1XPortal.Providers.Flow\\FlowDashCdm.cs"
flow = read(flow_path)

trackplan, flow = extract_between(flow,
    "    /// <summary>One selected track: loopback route index, template and key info.</summary>",
    "    public sealed record Plan(")

init_helpers, flow = extract_between(flow,
    "    /// <summary>Find the first pssh box",
    "    private sealed class CdmSession")

dash_mpd, flow = extract_between(flow,
    "/// <summary>MPD parsing + clear-manifest synthesis for the loopback server.</summary>",
    "/// <summary>The tenc box of an encrypted sample entry")

tenc, flow = extract_between(flow,
    "/// <summary>The tenc box of an encrypted sample entry",
    "/// <summary>Loopback HTTP server")

# ── 2. Build the shared file ────────────────────────────────────────────────
trackplan = trackplan.replace("TrackPlan(", "DashTrackPlan(")
dash_mpd = (dash_mpd
    .replace("internal static class DashMpd", "public static class DashMpd")
    .replace("FlowDashCdm.TrackPlan", "DashTrackPlan")
    .replace("List<FlowDashCdm.TrackPlan>", "List<DashTrackPlan>")
    .replace("IReadOnlyList<FlowDashCdm.TrackPlan>", "IReadOnlyList<DashTrackPlan>"))
tenc = (tenc
    .replace("internal sealed class TencInfo", "public sealed class DashTencInfo")
    .replace("new TencInfo {", "new DashTencInfo {"))
init_helpers = (init_helpers
    .replace("    private static byte[]? FindPssh(", "    public static byte[]? FindPssh(")
    .replace("    internal static byte[] ConvertInitToClear(", "    public static byte[] ConvertInitToClear("))

shared = (
    "// Shared Widevine-DASH helpers for the provider CDM stacks (Flow, Prime\n"
    "// Video, ...): MPD track selection + clear-manifest synthesis, tenc\n"
    "// parsing, and init-segment rewriting (encv/enca -> avc1/mp4a, drop sinf).\n"
    "// The loopback servers and license glue stay per-provider (they are\n"
    "// coupled to each provider's client). Extracted from FlowDashCdm;\n"
    "// PrimeDashCdm shares this copy now.\n"
    "using System.Buffers.Binary;\n"
    "using System.Globalization;\n"
    "using System.Text;\n"
    "using System.Text.RegularExpressions;\n\n"
    "namespace X1XPortalClient.DashCdm;\n\n"
    "/// <summary>One selected track: loopback route index, template and key info.</summary>\n"
    + trackplan +
    "\n"
    + dash_mpd +
    "\n"
    + tenc +
    "\n/// <summary>Init-segment / box helpers shared by the CDM stacks.</summary>\n"
    "public static class DashInit\n{\n"
    + init_helpers +
    "}\n"
)
with open(f"{ROOT}\\X1XPortal.Providers.DashCdm\\DashCdm.cs", "w", encoding="utf-8", newline="") as f:
    f.write(shared)

# ── 3. Re-point Flow ────────────────────────────────────────────────────────
flow = flow.replace("using X1XPortalClient.Abstractions;",
                    "using X1XPortalClient.Abstractions;\nusing X1XPortalClient.DashCdm;")
flow = flow.replace("private const string WidevinePss = \"edef8ba9-79d6-4ace-a3c8-27dcd51d21ed\";",
                    "private const string WidevinePss = \"edef8ba9-79d6-4ace-a3c8-27dcd51d21ed\"; // shared via DashInit.FindPssh")
flow = re.sub(r"\bTrackPlan\b", "DashTrackPlan", flow)
flow = flow.replace("TencInfo.Parse", "DashTencInfo.Parse")
flow = flow.replace("ConvertInitToClear(", "DashInit.ConvertInitToClear(")
flow = flow.replace("FindPssh(", "DashInit.FindPssh(")
flow = flow.replace("DashDashMpd", "DashMpd")  # safety, in case of double prefix
with open(flow_path, "w", encoding="utf-8", newline="") as f:
    f.write(flow)

# ── 4. Re-point Prime ───────────────────────────────────────────────────────
prime_path = f"{ROOT}\\X1XPortal.Providers.PrimeVideo\\PrimeDashCdm.cs"
prime = read(prime_path)
prime = prime.replace("using X1XPortalClient.Abstractions;",
                      "using X1XPortalClient.Abstractions;\nusing X1XPortalClient.DashCdm;")
# Remove Prime's duplicated sections (same markers as Flow).
_, prime = extract_between(prime,
    "    /// <summary>One selected track: loopback route index, template and key info.</summary>",
    "    public sealed record Plan(")
_, prime = extract_between(prime,
    "    /// <summary>Find the first pssh box",
    "    private sealed class CdmSession")
_, prime = extract_between(prime,
    "/// <summary>MPD parsing + clear-manifest synthesis for the loopback server.</summary>",
    "/// <summary>The tenc box of an encrypted sample entry")
_, prime = extract_between(prime,
    "/// <summary>The tenc box of an encrypted sample entry",
    "/// <summary>Loopback HTTP server")
prime = re.sub(r"\bTrackPlan\b", "DashTrackPlan", prime)
prime = prime.replace("PrimeDashMpd.", "DashMpd.")
prime = prime.replace("PrimeTencInfo.Parse", "DashTencInfo.Parse")
prime = prime.replace("ConvertInitToClear(", "DashInit.ConvertInitToClear(")
prime = prime.replace("FindPssh(", "DashInit.FindPssh(")
with open(prime_path, "w", encoding="utf-8", newline="") as f:
    f.write(prime)

print("extraction done")
print("shared file lines:", shared.count("\n"))
print("flow lines:", flow.count("\n"), " prime lines:", prime.count("\n"))
