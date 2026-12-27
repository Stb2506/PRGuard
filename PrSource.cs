using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace PRGuard;

/// <summary>PR ouvertes d'un repo : comptage + numéros (tooltip détaillé).</summary>
public record RepoPrs(string Repo, int Count, IReadOnlyList<int> Numbers);

/// <summary>Une PR référencée par son repo (nameWithOwner) et son numéro.</summary>
public readonly record struct RepoPr(string Repo, int Number);

/// <summary>Une page de réponse GraphQL search : PR + curseur de pagination.</summary>
/// <param name="Prs">PR de la page.</param>
/// <param name="HasNextPage">Il existe une page suivante.</param>
/// <param name="EndCursor">Curseur de la fin de page (null si Absent).</param>
public readonly record struct PrPage(IReadOnlyList<RepoPr> Prs, bool HasNextPage, string? EndCursor);

/// <summary>
/// Source VÉRIFIÉE (SPEC-WIDGETS-ECOSysteme, widget B) : PR ouvertes du compte Stb2506,
/// groupées par repo, via une SEULE requête paginée (jamais une requête par dépôt).
/// <c>gh api graphql</c> search <c>is:pr is:open owner:Stb2506</c>, 100 par page,
/// curseur <c>after</c> jusqu'à page vide — corrige la troncature 100 de l'ancienne
/// <c>gh search prs --limit 100</c>. Pas de <c>fork:false</c> dans la query : vérifié le
/// 27/12/2026, le search GraphQL ne combine PAS un qualificatif owner/user avec fork:false
/// (renvoie 0 résultat). Les forks sont donc exclus côté client (CatalogSource.Parse).
/// Lecture seule, zéro écriture.
/// La logique de parse/groupement est pure et testable (ParsePage / Group) ; seul
/// FetchAsync touche au réseau.
/// </summary>
public static class PrSource
{
    /// <summary>Seuil de la règle « finir avant de commencer » : &gt; 3 PR = alerte.</summary>
    public const int Threshold = 3;

    private const string Owner = "Stb2506";
    private const int PageSize = 100;

    /// <summary>Garde-fou anti-boucle : 100 pages × 100 = 10 000 PR ouvertes (largement suffisant).</summary>
    private const int MaxPages = 100;

    public static async Task<List<RepoPrs>> FetchAsync(CancellationToken ct = default)
    {
        var all = new List<RepoPr>();
        string? cursor = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var result = await FetchPageAsync(cursor, ct);
            all.AddRange(result.Prs);
            if (!result.HasNextPage || result.EndCursor is null)
                break;
            cursor = result.EndCursor;
        }
        return Group(all);
    }

    /// <summary>Une page GraphQL via gh (corps JSON en stdin — pas de quoting d'arguments).</summary>
    private static async Task<PrPage> FetchPageAsync(string? cursor, CancellationToken ct)
    {
        var query =
            "query($cursor:String){" +
            $"search(query:\"is:pr is:open owner:{Owner}\", type:ISSUE, first:{PageSize}, after:$cursor)" +
            "{pageInfo{hasNextPage endCursor} nodes{... on PullRequest{number repository{nameWithOwner}}}}}";
        var body = JsonSerializer.Serialize(new { query, variables = new { cursor } });

        var psi = new ProcessStartInfo
        {
            FileName = "gh",
            Arguments = "api graphql --input -",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("gh introuvable");
        await proc.StandardInput.WriteAsync(body);
        proc.StandardInput.Close();

        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readCts.CancelAfter(TimeSpan.FromSeconds(60));
        string stdout = await proc.StandardOutput.ReadToEndAsync(readCts.Token);
        await proc.WaitForExitAsync(readCts.Token);
        if (proc.ExitCode != 0)
            throw new Exception($"gh a retourné {proc.ExitCode}");

        return ParsePage(stdout);
    }

    /// <summary>Parse une page de réponse GraphQL search (pur, testable).</summary>
    /// <exception cref="JsonException">Réponse malformée ou structure inattendue.</exception>
    public static PrPage ParsePage(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var search = doc.RootElement
            .GetProperty("data").GetProperty("search");
        var prs = new List<RepoPr>();
        foreach (var node in search.GetProperty("nodes").EnumerateArray())
        {
            // Union SearchResultItem : seul ... on PullRequest est demandé (query is:pr).
            if (node.ValueKind != JsonValueKind.Object) continue;
            var repo = node.TryGetProperty("repository", out var rep)
                ? rep.GetProperty("nameWithOwner").GetString()
                : null;
            if (repo is null) continue;
            prs.Add(new RepoPr(repo, node.GetProperty("number").GetInt32()));
        }
        var pageInfo = search.GetProperty("pageInfo");
        var hasNext = pageInfo.TryGetProperty("hasNextPage", out var h) && h.GetBoolean();
        string? endCursor = pageInfo.TryGetProperty("endCursor", out var e) && e.ValueKind == JsonValueKind.String
            ? e.GetString()
            : null;
        return new PrPage(prs, hasNext, endCursor);
    }

    /// <summary>Groupement par repo, tri par comptage décroissant puis nom (pire d'abord).</summary>
    public static List<RepoPrs> Group(IReadOnlyList<RepoPr> prs)
    {
        var byRepo = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pr in prs)
        {
            if (!byRepo.TryGetValue(pr.Repo, out var list))
                byRepo[pr.Repo] = list = new List<int>();
            list.Add(pr.Number);
        }

        return byRepo
            .Select(kv => new RepoPrs(kv.Key, kv.Value.Count, kv.Value))
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Repo, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
