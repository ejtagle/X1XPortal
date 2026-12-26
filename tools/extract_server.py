#!/usr/bin/env python3
"""Extract DashLoopbackServer from FlowDashCdm.cs into the shared DashCdm
library (as DashResolved + DashPlan), and re-point Flow/Prime onto it."""
import re

ROOT = r"G:\workspace\X1XPortal"

def read(p):
    with open(p, encoding="utf-8") as f:
        return f.read()

def write(p, s):
    with open(p, "w", encoding="utf-8", newline="") as f:
        f.write(s)

def extract_between(text, start_marker, end_marker):
    i = text.index(start_marker)
    j = text.index(end_marker, i)
    return text[i:j], text[:i] + text[j:]

# ── 1. Extract the loopback server from Flow ────────────────────────────────
flow_path = f"{ROOT}\\X1XPortal.Providers.Flow\\FlowDashCdm.cs"
flow = read(flow_path)
i = flow.index("internal sealed class DashLoopbackServer")
server = flow[i:]
flow = flow[:i]

server = server.replace("internal sealed class DashLoopbackServer", "public sealed class DashLoopbackServer")
server = server.replace("private readonly FlowClient _client;\n    ", "")
server = server.replace(
    "    public DashLoopbackServer(FlowClient client, FlowDashCdm.Resolved resolved)\n    {\n        _client = client;\n        _resolved = resolved;",
    "    public DashLoopbackServer(DashResolved resolved)\n    {\n        _resolved = resolved;")
server = server.replace("private readonly FlowDashCdm.Resolved _resolved;", "private readonly DashResolved _resolved;")
server = server.replace("FlowDashCdm.TrackPlan? plan", "DashTrackPlan? plan")
server = server.replace("FlowDashCdm.TrackPlan plan", "DashTrackPlan plan")
server = server.replace("var data = await _client.DownloadAsync(url, ct).ConfigureAwait(false);",
                        "var data = await _resolved.Download(url, ct).ConfigureAwait(false);")
assert "_client" not in server, "leftover _client in server"
assert "FlowDashCdm" not in server, "leftover FlowDashCdm in server"

# ── 2. Append DashPlan + DashResolved + server to the shared file ───────────
dash_path = f"{ROOT}\\X1XPortal.Providers.DashCdm\\DashCdm.cs"
dash = read(dash_path)
dash += """
/// <summary>One resolved plan: the selected video/audio tracks and the
/// synthesized clear manifest.</summary>
public sealed record DashPlan(
    IReadOnlyList<DashTrackPlan> Tracks,
    IReadOnlyList<DashTrackPlan> AudioTracks,
    int SelectedAudioIndex,
    string SynthesizedMpd);

/// <summary>Everything resolved for one playback (shared by the provider CDM
/// stacks): clear inits, the licensed CDM, and a download delegate for
/// segments.</summary>
public sealed record DashResolved(
    DashPlan Plan,
    byte[] VideoInitClear,
    IReadOnlyDictionary<int, byte[]> AudioInitClear,
    IWidevineCdm Cdm,
    string? SubtitlePath,
    Func<string, CancellationToken, Task<byte[]>> Download);

"""
dash += server
write(dash_path, dash)

# ── 3. Re-point Flow ────────────────────────────────────────────────────────
# Remove nested Plan + Resolved records.
plan_i = flow.index("    public sealed record Plan(")
res_i = flow.index("    /// <summary>Everything resolved for one playback.</summary>")
flow = flow[:plan_i] + flow[res_i:]
res_j = flow.index("    /// <summary>Resolve playback:")
flow = flow[:res_i] + flow[res_j:]

flow = flow.replace("public static async Task<Resolved?> ResolveAsync(",
                    "public static async Task<DashResolved?> ResolveAsync(")
flow = flow.replace("return new Resolved(plan, videoInitClear, audioInits, cdm, subtitlePath);",
                    "return new DashResolved(new DashPlan(new[] { videoPlan }, audioPlans, selectedAudio,\n"
                    "                    PrimeDashMpdSynth(mpdText, new[] { videoPlan }, audioPlans, mpdBase)),\n"
                    "                videoInitClear, audioInits, cdm, subtitlePath,\n"
                    "                (url, c) => client.DownloadAsync(url, c));")
# The Plan construction above used the old var; remove the old 'var plan = new Plan(...)' block.
flow = re.sub(r"            var plan = new Plan\(.*?BuildLicenseHeaders\(client, source\)\);\n",
              "", flow, flags=re.S)
flow = flow.replace("PrimeDashMpdSynth(mpdText", "DashMpd.Synthesize(mpdText")
flow = flow.replace("DashMpd.Synthesize(mpdText, new[] { videoPlan }, audioPlans, mpdBase),\n"
                    "                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));",
                    "DashMpd.Synthesize(mpdText, new[] { videoPlan }, audioPlans, mpdBase));")
flow = flow.replace("public static ProviderPlaybackSession Start(FlowClient client, Resolved resolved,",
                    "public static ProviderPlaybackSession Start(DashResolved resolved,")
flow = flow.replace("var server = new DashLoopbackServer(client, resolved);",
                    "var server = new DashLoopbackServer(resolved);")
# Manifest download via the same delegate (bytes -> text).
flow = flow.replace("try { mpdText = await client.DownloadManifestAsync(source.ContentUrl, ct).ConfigureAwait(false); }",
                    "try { mpdText = System.Text.Encoding.UTF8.GetString(await client.DownloadAsync(source.ContentUrl, ct).ConfigureAwait(false)); }")
# BuildLicenseHeaders is now unused (Plan no longer carries it); drop it.
if "private static Dictionary<string, string> BuildLicenseHeaders" in flow:
    bi = flow.index("    /// <summary>Build the license POST headers")
    bj = flow.index("    private sealed class CdmSession", bi)
    flow = flow[:bi] + flow[bj:]
write(flow_path, flow)

# ── 4. Re-point Prime ───────────────────────────────────────────────────────
prime_path = f"{ROOT}\\X1XPortal.Providers.PrimeVideo\\PrimeDashCdm.cs"
prime = read(prime_path)
plan_i = prime.index("    public sealed record Plan(")
res_i = prime.index("    /// <summary>Everything resolved for one playback.</summary>")
prime = prime[:plan_i] + prime[res_i:]
res_j = prime.index("    /// <summary>Resolve playback:")
prime = prime[:res_i] + prime[res_j:]

prime = prime.replace("public static async Task<Resolved?> ResolveAsync(",
                      "public static async Task<DashResolved?> ResolveAsync(")
prime = prime.replace("return new Resolved(plan, videoInitClear, audioInits, cdm, null, source.Download);",
                      "return new DashResolved(plan, videoInitClear, audioInits, cdm, null, source.Download);")
prime = prime.replace("var plan = new Plan(", "var plan = new DashPlan(")
prime = prime.replace("                null,\n                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));",
                      "                );")
prime = prime.replace("public static ProviderPlaybackSession Start(Resolved resolved,",
                      "public static ProviderPlaybackSession Start(DashResolved resolved,")
prime = prime.replace("var server = new PrimeDashLoopbackServer(resolved);",
                      "var server = new DashLoopbackServer(resolved);")
# Remove Prime's local loopback server (now shared).
i = prime.index("internal sealed class PrimeDashLoopbackServer")
prime = prime[:i]
write(prime_path, prime)

# ── 5. FlowProvider call site ───────────────────────────────────────────────
fp_path = f"{ROOT}\\X1XPortal.Providers.Flow\\FlowProvider.cs"
fp = read(fp_path)
fp = fp.replace("return FlowDashCdm.Start(_client, resolved);", "return FlowDashCdm.Start(resolved);")
write(fp_path, fp)

print("server extraction done")
