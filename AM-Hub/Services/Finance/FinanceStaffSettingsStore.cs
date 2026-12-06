using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AMHub.Configuration;
using Microsoft.Extensions.Options;

namespace AMHub.Services.Finance;

public sealed record FinanceStaffSettings(string Scope, string[] Codes);

// Separate from BC caches and assignments; missing configuration allows nobody.
public sealed class FinanceStaffSettingsStore(IWebHostEnvironment environment, IOptionsMonitor<FinanceOptions> options, TimeProvider clock)
{
    private sealed class Document
    {
        public string Scope { get; set; } = "";
        public HashSet<string> Codes { get; set; } = new(StringComparer.Ordinal);
        public string? ChangedBy { get; set; }
        public DateTimeOffset ChangedAt { get; set; }
    }
    private readonly SemaphoreSlim gate = new(1, 1);
    public Task<FinanceStaffSettings> ReadAsync(CancellationToken token = default) => ProcessAsync(null, false, null, token);
    public Task<FinanceStaffSettings> SetAsync(string code, bool selected, string actor, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        return ProcessAsync(code, selected, actor, token);
    }
    private async Task<FinanceStaffSettings> ProcessAsync(string? code, bool selected, string? actor, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var scope = options.CurrentValue.BaseUrl.TrimEnd('/') + "|" + options.CurrentValue.Company;
            var path = Path.Combine(environment.ContentRootPath, "App_Data", "finance-staff-settings-" +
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
            return new(scope, doc.Codes.Order(StringComparer.Ordinal).ToArray());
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
