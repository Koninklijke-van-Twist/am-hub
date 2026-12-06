using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AMHub.Configuration;
using Microsoft.Extensions.Options;

namespace AMHub.Services.Finance;

public sealed record FinanceAssignment(string? Code, string? Name, long Revision, string ChangedBy, DateTimeOffset ChangedAt);
public sealed record FinanceAssignmentSnapshot(long Version, IReadOnlyDictionary<string, FinanceAssignment> Assignments, string Scope = "");
public sealed record FinanceAssignmentAudit(Guid Batch, string Key, string? PreviousCode, string? Code, string Actor, DateTimeOffset At);
public sealed class FinanceAssignmentConflictException() : Exception("Een andere gebruiker heeft een toewijzing gewijzigd. De actuele toewijzingen zijn geladen. Controleer je selectie en probeer opnieuw.");

// Separate durable application data, never part of a Mímir snapshot or cache refresh.
public sealed class FinanceAssignmentStore(IWebHostEnvironment environment, IOptionsMonitor<FinanceOptions> options, TimeProvider clock)
{
    private sealed class Document
    {
        public string Scope { get; set; } = "";
        public long Version { get; set; }
        public Dictionary<string, FinanceAssignment> Assignments { get; set; } = new(StringComparer.Ordinal);
        public List<FinanceAssignmentAudit> History { get; set; } = [];
    }
    private readonly SemaphoreSlim gate = new(1, 1);
    private string Scope => options.CurrentValue.BaseUrl.TrimEnd('/') + "|" + options.CurrentValue.Company;
    private string PathFor(string scope) => Path.Combine(environment.ContentRootPath, "App_Data", "finance-assignments-" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..20] + ".json");

    public Task<FinanceAssignmentSnapshot> ReadAsync(CancellationToken token = default) =>
        WithDocumentAsync(null, null, null, null, token);

    public Task<FinanceAssignmentSnapshot> UpdateAsync(IReadOnlyDictionary<string, long> expectedRevisions,
        string? code, string? name, string actor, CancellationToken token = default)
    {
        if (expectedRevisions.Count is < 1 or > 10000 || expectedRevisions.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value < 0))
            throw new ArgumentException("Ongeldige selectie.");
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        return WithDocumentAsync(expectedRevisions, code, name, actor, token);
    }

    private async Task<FinanceAssignmentSnapshot> WithDocumentAsync(IReadOnlyDictionary<string, long>? expected,
        string? code, string? name, string? actor, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var scope = Scope;
            var path = PathFor(scope);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Also serialize processes that share this directory (e.g. during a rolling restart).
            await using var fileLock = await AcquireLock(path + ".lock", token);
            var doc = File.Exists(path) ? JsonSerializer.Deserialize<Document>(await File.ReadAllTextAsync(path, token))
                ?? throw new InvalidDataException("Ongeldig toewijzingsbestand.") : new Document { Scope = scope };
            if (doc.Scope != scope || doc.Assignments is null || doc.History is null)
                throw new InvalidDataException("Ongeldig toewijzingsbestand.");
            if (expected is not null)
            {
                // All-or-nothing: check every row before changing any assignment.
                foreach (var (key, revision) in expected)
                    if ((doc.Assignments.GetValueOrDefault(key)?.Revision ?? 0) != revision) throw new FinanceAssignmentConflictException();
                var batch = Guid.NewGuid();
                var now = clock.GetUtcNow();
                var changed = false;
                foreach (var (key, _) in expected)
                {
                    var previous = doc.Assignments.GetValueOrDefault(key);
                    if (previous?.Code == code) continue;
                    doc.Assignments[key] = new(code, code is null ? null : name, (previous?.Revision ?? 0) + 1, actor!, now);
                    doc.History.Add(new(batch, key, previous?.Code, code, actor!, now));
                    changed = true;
                }
                if (changed)
                {
                    doc.Version++;
                    var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(doc), token);
                        File.Move(temporary, path, overwrite: true);
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
            }
            return new(doc.Version, new Dictionary<string, FinanceAssignment>(doc.Assignments, StringComparer.Ordinal), scope);
        }
        finally { gate.Release(); }
    }

    private static async Task<FileStream> AcquireLock(string path, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 100) { await Task.Delay(100, token); }
        }
    }
}
