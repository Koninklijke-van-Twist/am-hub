using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AMHub.Configuration;
using Microsoft.Extensions.Options;

namespace AMHub.Services.HubManagement;

public sealed record BbAccessSettings(string Scope, string[] Codes);

// Central navigation permission; an empty selection allows nobody.
public sealed class BbAccessSettingsStore(IWebHostEnvironment environment, IOptionsMonitor<FinanceOptions> options, TimeProvider clock)
{
    private sealed class Document
    {
        public string Scope { get; set; } = "";
        public HashSet<string> Codes { get; set; } = new(StringComparer.Ordinal);
        public string? ChangedBy { get; set; }
        public DateTimeOffset ChangedAt { get; set; }
    }
    private readonly SemaphoreSlim gate = new(1, 1);
    public Task<BbAccessSettings> ReadAsync(CancellationToken token = default) => ProcessAsync(null, false, null, token);
    public Task<BbAccessSettings> SetAsync(string code, bool selected, string actor, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        if (code == BbAccessService.BuiltinCode && !selected) throw new InvalidOperationException("Lars Lissenberg heeft altijd toegang tot de BB-hub.");
        return ProcessAsync(code, selected, actor, token);
    }
    private async Task<BbAccessSettings> ProcessAsync(string? code, bool selected, string? actor, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var scope = options.CurrentValue.BaseUrl.TrimEnd('/') + "|" + options.CurrentValue.Company;
            var path = Path.Combine(environment.ContentRootPath, "App_Data", "bb-access-settings-" +
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..20] + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var fileLock = await LockAsync(path + ".lock", token);
            var doc = File.Exists(path) ? JsonSerializer.Deserialize<Document>(await File.ReadAllTextAsync(path, token))
                ?? throw new InvalidDataException("Ongeldige medewerkerinstellingen.") : new Document { Scope = scope };
            if (doc.Scope != scope || doc.Codes is null || doc.Codes.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("Ongeldige medewerkerinstellingen.");
            if (code is not null && (selected ? doc.Codes.Add(code) : doc.Codes.Remove(code)))
            {
                doc.ChangedBy = actor;
                doc.ChangedAt = clock.GetUtcNow();
                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(doc), token);
                    File.Move(temporary, path, overwrite: true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            return new(scope, doc.Codes.Append(BbAccessService.BuiltinCode).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
        }
        finally { gate.Release(); }
    }
    private static async Task<FileStream> LockAsync(string path, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 100) { await Task.Delay(100, token); }
        }
    }
}
