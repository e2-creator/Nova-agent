using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nova.Providers;

public static class LocalModelCatalogService
{
    public static Uri BuildOllamaApiUri(string localBaseUrl, string relativeEndpoint)
    {
        var raw = string.IsNullOrWhiteSpace(localBaseUrl)
            ? "http://localhost:11434"
            : localBaseUrl.Trim().TrimEnd('/');

        if (raw.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            raw = raw[..^3];

        var ep = relativeEndpoint.TrimStart('/');
        return new Uri($"{raw}/{ep}");
    }

    public static IReadOnlyList<string> ParseOllamaTagsJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            var root = JsonNode.Parse(json);
            if (root?["models"] is not JsonArray arr)
                return [];

            var list = new List<string>();
            foreach (var item in arr)
            {
                var name = item?["name"]?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                    list.Add(name);
            }
            return list;
        }
        catch
        {
            return [];
        }
    }

    public static List<string> MergeModelLists(
        IEnumerable<string> installed,
        IEnumerable<string> saved,
        string? activeModel = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        void AddIfNew(string? name)
        {
            var clean = name?.Trim();
            if (!string.IsNullOrEmpty(clean) && seen.Add(clean))
                result.Add(clean);
        }

        AddIfNew(activeModel);
        foreach (var m in installed) AddIfNew(m);
        foreach (var m in saved) AddIfNew(m);
        return result;
    }

    public static async Task<IReadOnlyList<string>> FetchInstalledModelsAsync(
        string localBaseUrl,
        HttpClient? httpClient = null,
        CancellationToken ct = default)
    {
        var ownClient = httpClient is null;
        var client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        try
        {
            var uri = BuildOllamaApiUri(localBaseUrl, "api/tags");
            using var resp = await client.GetAsync(uri, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return [];

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseOllamaTagsJson(json);
        }
        catch
        {
            return [];
        }
        finally
        {
            if (ownClient)
                client.Dispose();
        }
    }

    public static async Task<(bool Success, string Message)> PullModelAsync(
        string localBaseUrl,
        string modelName,
        HttpClient? httpClient = null,
        CancellationToken ct = default)
    {
        var clean = modelName.Trim();
        if (string.IsNullOrEmpty(clean))
            return (false, "Model name cannot be empty.");

        var ownClient = httpClient is null;
        var client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        try
        {
            var uri = BuildOllamaApiUri(localBaseUrl, "api/pull");
            var body = new JsonObject { ["name"] = clean, ["stream"] = false };
            using var resp = await client.PostAsJsonAsync(uri, body, ct).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return (false, $"Pull failed ({(int)resp.StatusCode}): {text}");

            return (true, $"Pulled '{clean}' from Ollama.");
        }
        catch (Exception ex)
        {
            return (false, $"Pull failed: {ex.Message}");
        }
        finally
        {
            if (ownClient)
                client.Dispose();
        }
    }
}
