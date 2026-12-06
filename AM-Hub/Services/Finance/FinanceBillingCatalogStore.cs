using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AMHub.Configuration;
using Microsoft.Extensions.Options;

namespace AMHub.Services.Finance;

public sealed record BillingAgreementType(string Id, string Name, string CreatedBy, DateTimeOffset CreatedAt);
public sealed record BillingLocationAgreements(string Number, string Name, string[] TypeIds, long Revision,
    string ChangedBy, string ChangedByName, DateTimeOffset ChangedAt);
public sealed record BillingCatalogSnapshot(string Scope, long Version, string[] Editors,
    BillingAgreementType[] Types, IReadOnlyDictionary<string, BillingLocationAgreements> Locations);

// Types, permissions and selections share a lock so validation and writes are atomic.
public sealed class FinanceBillingCatalogStore(IWebHostEnvironment environment, IOptionsMonitor<FinanceOptions> options, TimeProvider clock)
{
    private sealed class Document
    {
        public string Scope { get; set; } = "";
        public long Version { get; set; }
        public HashSet<string> Editors { get; set; } = new(StringComparer.Ordinal);
        public List<BillingAgreementType> Types { get; set; } = [];
        public Dictionary<string, BillingLocationAgreements> Locations { get; set; } = new(StringComparer.Ordinal);
        public List<Audit> History { get; set; } = [];
    }
    private sealed record Audit(string Action, string Target, string[] Values, string Actor, DateTimeOffset At);
    private readonly SemaphoreSlim gate = new(1, 1);
    public Task<BillingCatalogSnapshot> ReadAsync(CancellationToken token = default) => ProcessAsync(null, token);
    public Task<BillingCatalogSnapshot> SetEditorAsync(string code, bool selected, string actor, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        return ProcessAsync(doc =>
        {
            if (!(selected ? doc.Editors.Add(code) : doc.Editors.Remove(code))) return false;
            doc.History.Add(new("editor", code, [selected.ToString()], actor, clock.GetUtcNow()));
            return true;
        }, token);
    }
    public Task<BillingCatalogSnapshot> AddTypeAsync(string name, string[] actorCodes, string actor, CancellationToken token = default)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 120 || name.Any(char.IsControl)) throw new ArgumentException("Vul een afspraaktype van maximaal 120 tekens in.");
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        return ProcessAsync(doc =>
        {
            if (!actorCodes.Any(doc.Editors.Contains)) throw new UnauthorizedAccessException("Je hebt geen recht om afspraaktypen toe te voegen.");
            if (doc.Types.Any(type => string.Equals(type.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Dit afspraaktype bestaat al.");
            var type = new BillingAgreementType(Guid.NewGuid().ToString("N"), name, actor, clock.GetUtcNow());
            doc.Types.Add(type);
            doc.History.Add(new("type", type.Id, [name], actor, clock.GetUtcNow()));
            return true;
        }, token);
    }
    public Task<BillingCatalogSnapshot> SaveLocationAsync(BillingServiceLocation location, string[] ids, long revision,
        string actor, string actorName, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(location.Number);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        if (revision < 0) throw new ArgumentException("Ongeldige revisie.");
        ids = ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return ProcessAsync(doc =>
        {
            if (ids.Any(id => !doc.Types.Any(type => type.Id == id))) throw new ArgumentException("Kies uitsluitend bestaande afspraaktypen.");
            var previous = doc.Locations.GetValueOrDefault(location.Number);
            if ((previous?.Revision ?? 0) != revision) throw new FinanceBillingNoteConflictException();
            if ((previous?.TypeIds ?? []).SequenceEqual(ids)) return false;
            doc.Locations[location.Number] = new(location.Number, location.Name ?? location.Number, ids, revision + 1,
                actor, actorName, clock.GetUtcNow());
            doc.History.Add(new("location", location.Number, ids, actor, clock.GetUtcNow()));
            return true;
        }, token);
    }
    private async Task<BillingCatalogSnapshot> ProcessAsync(Func<Document, bool>? change, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var scope = options.CurrentValue.BaseUrl.TrimEnd('/') + "|" + options.CurrentValue.Company;
            var path = Path.Combine(environment.ContentRootPath, "App_Data", "finance-billing-catalog-" +
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..20] + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var fileLock = await LockAsync(path + ".lock", token);
            var doc = File.Exists(path) ? JsonSerializer.Deserialize<Document>(await File.ReadAllTextAsync(path, token))
                ?? throw new InvalidDataException("Ongeldige afspraakinstellingen.") : new Document { Scope = scope };
            if (doc.Scope != scope || doc.Types is null || doc.Editors is null || doc.Locations is null || doc.History is null
                || doc.Types.Select(type => type.Id).Distinct().Count() != doc.Types.Count
                || doc.Locations.Any(pair => pair.Value.Number != pair.Key || pair.Value.TypeIds is null
                    || pair.Value.TypeIds.Any(id => !doc.Types.Any(type => type.Id == id))))
                throw new InvalidDataException("Ongeldige afspraakinstellingen.");
            if (change?.Invoke(doc) == true)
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
            return new(scope, doc.Version, doc.Editors.Order(StringComparer.Ordinal).ToArray(),
                doc.Types.OrderBy(type => type.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(),
                new Dictionary<string, BillingLocationAgreements>(doc.Locations, StringComparer.Ordinal));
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
