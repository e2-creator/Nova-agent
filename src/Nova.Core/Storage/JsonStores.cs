using System.Text.Json;
using System.Text.Json.Serialization;
using Nova.Core.Interfaces;
using Nova.Core.Models;

namespace Nova.Core.Storage;

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };
}

public sealed class JsonSessionStore : ISessionStore
{
    private readonly string _filePath;

    public JsonSessionStore(string? filePath = null)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Nova", "data");
        _filePath = filePath ?? Path.Combine(dir, "sessions.json");
    }

    public async Task<SessionStoreSnapshot> LoadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_filePath))
            return new SessionStoreSnapshot();

        try
        {
            await using var stream = File.OpenRead(_filePath);
            var snapshot = await JsonSerializer.DeserializeAsync<SessionStoreSnapshot>(stream, JsonDefaults.Options, ct).ConfigureAwait(false);
            return snapshot ?? new SessionStoreSnapshot();
        }
        catch
        {
            return new SessionStoreSnapshot();
        }
    }

    public async Task SaveAsync(SessionStoreSnapshot snapshot, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = _filePath + ".tmp";
        await using (var stream = File.Create(tempPath))
        {
            await JsonSerializer.SerializeAsync(stream, snapshot, JsonDefaults.Options, ct).ConfigureAwait(false);
        }
        File.Move(tempPath, _filePath, overwrite: true);
    }
}

public sealed class JsonConfigStore : IConfigStore
{
    private readonly string _filePath;

    public JsonConfigStore(string? filePath = null)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Nova", "data");
        _filePath = filePath ?? Path.Combine(dir, "config.json");
    }

    public AppConfig Load()
    {
        if (!File.Exists(_filePath))
            return new AppConfig();

        try
        {
            var json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<AppConfig>(json, JsonDefaults.Options) ?? new AppConfig();
        }
        catch
        {
            return new AppConfig();
        }
    }

    public void Save(AppConfig config)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(config, JsonDefaults.Options);
        File.WriteAllText(_filePath, json);
    }
}
