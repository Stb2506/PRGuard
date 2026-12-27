namespace PRGuard.Tests;

/// <summary>Données simulées : JAMAIS de PR artificielles sur de vrais repos (exigence brief).</summary>
internal static class TestData
{
    public static CatalogRepo Repo(string name, string? id = null, bool isPrivate = false,
        bool isArchived = false, bool isFork = false) =>
        new(name, $"Stb2506/{name}", isPrivate, isArchived, isFork,
            id ?? $"id-{name}", $"https://github.com/Stb2506/{name}");

    public static RepoPrs Prs(string repoName, int count) =>
        new($"Stb2506/{repoName}", count, Enumerable.Range(1, Math.Max(count, 0)).ToList());

    /// <summary>JSON d'une page GraphQL search (format gh api graphql, union PullRequest).</summary>
    public static string PageJson(IEnumerable<(string Repo, int Number)> prs, bool hasNext, string? endCursor)
    {
        var nodes = string.Join(",", prs.Select(p =>
            $"{{\"number\":{p.Number},\"repository\":{{\"nameWithOwner\":\"Stb2506/{p.Repo}\"}}}}"));
        var cursor = endCursor is null ? "null" : $"\"{endCursor}\"";
        return $"{{\"data\":{{\"search\":{{\"pageInfo\":{{\"hasNextPage\":{(hasNext ? "true" : "false")},\"endCursor\":{cursor}}},\"nodes\":[{nodes}]}}}}}}";
    }
}
