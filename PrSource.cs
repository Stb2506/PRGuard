using System.Diagnostics;
using System.Text.Json;

namespace PRGuard;

/// <summary>PR ouvertes d'un repo : comptage + numéros (tooltip détaillé).</summary>
public record RepoPrs(string Repo, int Count, IReadOnlyList<int> Numbers);

/// <summary>
/// Source VÉRIFIÉE (SPEC-WIDGETS-ECOSysteme, widget B) :
/// <c>gh search prs --owner Stb2506 --state open --limit 100</c>, groupement par repo.
/// Parsing en JSON (<c>--json repository,number</c>) plutôt que tableau texte :
/// le champ <c>repository.nameWithOwner</c> est stable, contrairement aux colonnes
/// du tableau (titre avec espaces, troncature). Lecture seule, zéro écriture.
/// Limite assumée (SPEC) : au-delà de 100 PR ouvertes le comptage serait
/// sous-estimé ; sans objet en pratique (&lt; 100 observées).
/// </summary>
public static class PrSource
{
    /// <summary>Seuil de la règle « finir avant de commencer » : &gt; 3 PR = alerte.</summary>
    public const int Threshold = 3;

    private const string Owner = "Stb2506";

    public static async Task<List<RepoPrs>> FetchAsync()
    {
        var psi = new ProcessStartInfo
        {
            FileName = "gh",
            Arguments = $"search prs --owner {Owner} --state open --limit 100 --json repository,number",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var proc = Process.Start(psi)!;
        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string stdout = await proc.StandardOutput.ReadToEndAsync(readCts.Token);
        using var exitCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await proc.WaitForExitAsync(exitCts.Token);
        if (proc.ExitCode != 0)
            throw new Exception($"gh a retourné {proc.ExitCode}");

        return Parse(stdout);
    }

    /// <summary>Groupement par repo, tri par comptage décroissant puis nom (pire d'abord).</summary>
    public static List<RepoPrs> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var byRepo = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var repo = el.GetProperty("repository").GetProperty("nameWithOwner").GetString();
            var number = el.GetProperty("number").GetInt32();
            if (repo is null) continue;
            if (!byRepo.TryGetValue(repo, out var list))
                byRepo[repo] = list = new List<int>();
            list.Add(number);
        }

        return byRepo
            .Select(kv => new RepoPrs(kv.Key, kv.Value.Count, kv.Value))
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Repo, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
