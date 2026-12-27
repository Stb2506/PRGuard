using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PRGuard;

/// <summary>
/// Un dépôt du compte (catalogue <c>gh repo list</c>).
/// <see cref="Id"/> = node ID GraphQL stable (survit aux renommages) ; 0/null si inconnu.
/// </summary>
public sealed record CatalogRepo(
    string Name,
    string NameWithOwner,
    bool IsPrivate,
    bool IsArchived,
    bool IsFork,
    string Id,
    string Url)
{
    /// <summary>Clé stable de préférence : node ID si connu, sinon nom exact.</summary>
    public string Key => !string.IsNullOrEmpty(Id) ? Id : NameWithOwner;
}

/// <summary>Cache horodaté du catalogue (%APPDATA%\PRGuard\catalog.json).</summary>
public sealed class CatalogCache
{
    public DateTime FetchedAt { get; set; }
    public List<CatalogRepo> Repos { get; set; } = new();
}

/// <summary>
/// Catalogue des dépôts accessibles (publics + privés, y compris 0 PR) :
/// <c>gh repo list Stb2506 --limit 500 --json name,nameWithOwner,isPrivate,isArchived,isFork,id,url</c>.
/// Les forks sont exclus du catalogue (ne sont jamais sélectionnables ni visibles en vue globale).
/// Cache JSON horodaté ; rafraîchi à l'ouverture des paramètres et via bouton manuel.
/// Parse pur testable (<see cref="Parse"/>), FetchAsync seul côté réseau.
/// </summary>
public static class CatalogSource
{
    private const string Owner = "Stb2506";

    private static readonly JsonSerializerOptions CacheJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PRGuard", "catalog.json");

    /// <summary>Catalogue complet (une page, limite 500 &gt; 115 dépôts observés).</summary>
    public static async Task<List<CatalogRepo>> FetchAsync(CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "gh",
            Arguments = $"repo list {Owner} --limit 500 --json name,nameWithOwner,isPrivate,isArchived,isFork,id,url",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("gh introuvable");
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readCts.CancelAfter(TimeSpan.FromSeconds(60));
        string stdout = await proc.StandardOutput.ReadToEndAsync(readCts.Token);
        await proc.WaitForExitAsync(readCts.Token);
        if (proc.ExitCode != 0)
            throw new Exception($"gh a retourné {proc.ExitCode}");

        return Parse(stdout);
    }

    /// <summary>Parse le JSON de gh repo list (pur, testable).</summary>
    public static List<CatalogRepo> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var repos = new List<CatalogRepo>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var name = el.GetProperty("name").GetString();
            var nameWithOwner = el.GetProperty("nameWithOwner").GetString();
            if (name is null || nameWithOwner is null) continue;
            var isFork = el.TryGetProperty("isFork", out var f) && f.GetBoolean();
            if (isFork) continue; // les forks ne sont jamais surveillés
            repos.Add(new CatalogRepo(
                name,
                nameWithOwner,
                el.TryGetProperty("isPrivate", out var p) && p.GetBoolean(),
                el.TryGetProperty("isArchived", out var a) && a.GetBoolean(),
                isFork,
                el.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                el.TryGetProperty("url", out var u) ? u.GetString() ?? "" : ""));
        }
        return repos;
    }

    /// <summary>Cache : renvoie le catalogue caché s'il existe (sinon null).</summary>
    public static List<CatalogRepo>? TryLoadCache()
    {
        try
        {
            if (!File.Exists(CachePath)) return null;
            var cache = JsonSerializer.Deserialize<CatalogCache>(File.ReadAllText(CachePath), CacheJson);
            return cache is { Repos.Count: > 0 } ? cache.Repos : null;
        }
        catch
        {
            // Cache corrompu : on traitera comme absent (refetch).
            return null;
        }
    }

    /// <summary>Écrit le cache (atomique tmp + move, best effort).</summary>
    public static void SaveCache(List<CatalogRepo> repos)
    {
        try
        {
            var dir = Path.GetDirectoryName(CachePath)!;
            Directory.CreateDirectory(dir);
            var tmp = CachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(
                new CatalogCache { FetchedAt = DateTime.Now, Repos = repos }, CacheJson));
            File.Move(tmp, CachePath, overwrite: true);
        }
        catch
        {
            // Non bloquant : le catalogue restera en mémoire pour la session.
        }
    }

    /// <summary>
    /// Cache d'abord (sauf force), fetch + mise en cache sinon.
    /// Échec réseau sans cache : l'exception remonte (l'appelant garde la dernière collecte valide).
    /// </summary>
    public static async Task<List<CatalogRepo>> LoadOrFetchAsync(bool force, CancellationToken ct = default)
    {
        if (!force)
        {
            var cached = TryLoadCache();
            if (cached is not null) return cached;
        }
        var repos = await FetchAsync(ct);
        SaveCache(repos);
        return repos;
    }
}
