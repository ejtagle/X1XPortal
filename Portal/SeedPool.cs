using System.Text.Json;
using System.Text.Json.Serialization;

namespace X1XPortalClient.Portal;

public sealed class SeedEntry
{
    [JsonPropertyName("userId")]    public string UserId    { get; set; } = "";
    [JsonPropertyName("userToken")] public string UserToken { get; set; } = "";
    [JsonPropertyName("sn")]        public string Sn        { get; set; } = "";
    [JsonPropertyName("customer")]  public string Customer  { get; set; } = "";
    [JsonPropertyName("jwtToken")]  public string JwtToken  { get; set; } = "";
    [JsonPropertyName("exp")]       public long   Exp       { get; set; }  // unix seconds, 0 = no expiry
}

/// <summary>Port of magis.js seedPool + deadSeeds. Persisted to JSON under
/// %APPDATA%\X1XPortalClient\. Used as the last-resort fallback for anonymous
/// session acquisition when both device activation and shared login fail.</summary>
public sealed class SeedPool
{
    private List<SeedEntry> _pool = new();
    private long _poolAtMs;
    private readonly Dictionary<string, long> _dead = new(StringComparer.Ordinal);
    private readonly string _poolPath;
    private readonly string _deadPath;
    private readonly object _gate = new();

    public SeedPool(string? poolPath = null, string? deadPath = null)
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "X1XPortalClient");
        Directory.CreateDirectory(dir);
        _poolPath = poolPath ?? Path.Combine(dir, AnonymousConstants.SeedPoolFile);
        _deadPath = deadPath ?? Path.Combine(dir, AnonymousConstants.SeedDeadFile);
        Load();
    }

    public int Count { get { lock (_gate) return _pool.Count; } }
    public long PoolFreshAtMs { get { lock (_gate) return _poolAtMs; } }

    public void Load()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_poolPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(_poolPath));
                    if (doc.RootElement.TryGetProperty("seeds", out var s))
                        _pool = JsonSerializer.Deserialize<List<SeedEntry>>(s.GetRawText()) ?? new();
                    if (doc.RootElement.TryGetProperty("at", out var a))
                        _poolAtMs = a.GetInt64();
                }
                if (File.Exists(_deadPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(_deadPath));
                    var dead = JsonSerializer.Deserialize<Dictionary<string, long>>(doc.RootElement.GetRawText());
                    if (dead is not null) foreach (var kv in dead) _dead[kv.Key] = kv.Value;
                }
            }
            catch { /* start empty */ }
        }
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_poolPath,
                JsonSerializer.Serialize(new { at = _poolAtMs, seeds = _pool }));
            File.WriteAllText(_deadPath, JsonSerializer.Serialize(_dead));
        }
        catch { /* persistence is best-effort */ }
    }

    public static string SeedIdentity(SeedEntry s)
    {
        var tail = s.UserToken.Length > 6 ? s.UserToken[^6..] : s.UserToken;
        return $"{s.Sn}|{tail}";
    }

    private bool IsDead(SeedEntry s)
    {
        if (_dead.TryGetValue(SeedIdentity(s), out var t))
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - t < AnonymousConstants.DeadSeedMs;
        return false;
    }

    public List<SeedEntry> UsableSeeds(bool includeExpired = false)
    {
        var usable = new List<SeedEntry>();
        var all = new List<SeedEntry>();
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_gate)
        {
            foreach (var s in _pool)
            {
                if (string.IsNullOrWhiteSpace(s.UserId) || string.IsNullOrWhiteSpace(s.UserToken)) continue;
                if (IsDead(s)) continue;
                all.Add(s);
                var expired = s.Exp > 0 && (s.Exp * 1000 - nowMs < AnonymousConstants.SeedMinLifeMs);
                if (!expired) usable.Add(s);
            }
        }
        if (usable.Count > 0) return usable;
        return includeExpired ? all : new List<SeedEntry>();
    }

    public void Store(IEnumerable<SeedEntry> incoming)
    {
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_gate)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var fresh = new List<SeedEntry>();
            var expiring = new List<SeedEntry>();
            var combined = incoming.Concat(_pool);

            foreach (var s in combined)
            {
                if (string.IsNullOrWhiteSpace(s.UserId) || string.IsNullOrWhiteSpace(s.UserToken)) continue;
                var tok = s.UserToken.Trim();
                var key = $"{s.UserId.Trim()}|{(tok.Length > 6 ? tok[^6..] : tok)}";
                if (!seen.Add(key)) continue;
                var expired = s.Exp > 0 && (s.Exp * 1000 - nowMs < AnonymousConstants.SeedMinLifeMs);
                (expired ? expiring : fresh).Add(s);
            }

            var merged = fresh.Count >= AnonymousConstants.SeedMax
                ? fresh
                : fresh.Concat(expiring).ToList();

            var rng = Random.Shared;
            for (var i = merged.Count - 1; i > 0; i--)
            {
                var j = rng.Next(i + 1);
                (merged[i], merged[j]) = (merged[j], merged[i]);
            }

            _pool = merged.Take(AnonymousConstants.SeedMax).ToList();
            _poolAtMs = nowMs;
            Save();
        }
    }

    public void MarkDead(SeedEntry s)
    {
        lock (_gate)
        {
            var key = SeedIdentity(s);
            if (string.IsNullOrEmpty(key) || key == "|") return;
            _dead[key] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (_dead.Count > AnonymousConstants.SeedMax)
            {
                var keep = _dead.OrderByDescending(kv => kv.Value).Take(AnonymousConstants.SeedMax).ToList();
                _dead.Clear();
                foreach (var kv in keep) _dead[kv.Key] = kv.Value;
            }
            Save();
        }
    }

    public void PurgeDead()
    {
        lock (_gate)
        {
            _dead.Clear();
            try { File.Delete(_deadPath); } catch { }
        }
    }

    /// <summary>Random pick that skips any identity already in <paramref name="tried"/>.
    /// Matches magis.js pickSeed — including the "purge dead and retry" fallback.</summary>
    public SeedEntry? Pick(HashSet<string>? tried = null)
    {
        var pool = UsableSeeds();
        if (pool.Count == 0) pool = UsableSeeds(includeExpired: true);
        if (pool.Count == 0 && Count > 0)
        {
            PurgeDead();
            pool = UsableSeeds(includeExpired: true);
        }
        if (pool.Count == 0) return null;

        var shuffled = pool.OrderBy(_ => Random.Shared.Next()).ToList();
        if (tried is not null)
            foreach (var s in shuffled)
                if (!tried.Contains(SeedIdentity(s))) return s;
        return shuffled.FirstOrDefault();
    }

    public (int usable, int total, long freshAtMs, int dead) Status()
    {
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        int deadCount;
        lock (_gate) deadCount = _dead.Values.Count(v => nowMs - v < AnonymousConstants.DeadSeedMs);
        return (UsableSeeds().Count, Count, PoolFreshAtMs, deadCount);
    }
}