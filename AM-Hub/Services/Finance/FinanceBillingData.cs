using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using AMHub.Configuration;
using Microsoft.Extensions.Options;

namespace AMHub.Services.Finance;

public sealed class BillingServiceLocation
{
    [JsonPropertyName("No")] public string Number { get; set; } = "";
    [JsonPropertyName("Description")] public string? Name { get; set; }
    [JsonPropertyName("KVT_Address")] public string? Address { get; set; }
    [JsonPropertyName("KVT_City")] public string? City { get; set; }
    [JsonPropertyName("KVT_Post_Code")] public string? PostCode { get; set; }
}
public sealed class FinanceBillingData(IHttpClientFactory clients, IOptionsMonitor<FinanceOptions> configuration, TimeProvider clock)
{
    private sealed record Entry<T>(T Value, DateTimeOffset Expires);
    private readonly ConcurrentDictionary<(string Scope, string Number), Entry<BillingServiceLocation>> locations = new();
    private readonly SemaphoreSlim searchGate = new(2, 2);
    private static readonly string[] LocationFields = ["No", "Description", "KVT_Address", "KVT_City", "KVT_Post_Code"];
    private static string Scope(FinanceOptions options) => options.BaseUrl.TrimEnd('/') + "|" + options.Company;
    private static string Escape(string value) => value.Replace("'", "''");
    private FinanceOptions Settings()
    {
        var options = configuration.CurrentValue;
        if (string.IsNullOrWhiteSpace(options.ApiKey)) throw new InvalidOperationException("De Mímir-API-sleutel ontbreekt.");
        return options;
    }

    public async Task<BillingServiceLocation[]> SearchAsync(string query, CancellationToken token = default)
    {
        query = query.Trim();
        if (query.Length is < 2 or > 200) throw new ArgumentException("Vul minimaal 2 en maximaal 200 tekens in.");
        var options = Settings();
        var scope = Scope(options);
        if (query.All(char.IsDigit))
        {
            var exact = await FindLocationAsync(options, query, token);
            if (exact is not null) return [exact];
        }
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var anchor in terms)
        {
            // BC does not support OR across different fields. Read each field separately,
            // merge by location number, then require every term locally across all fields.
            var batches = await Task.WhenAll(LocationFields.Select(async field =>
            {
                await searchGate.WaitAsync(token);
                try
                {
                    using var http = clients.CreateClient("FinanceBilling");
                    return await new MimirQueryClient(http).ReadAsync<BillingServiceLocation>(options, "LVS_MainEntityCard",
                        LocationFields, $"contains({field},'{Escape(anchor)}')", row => row.Number, token, top: 200);
                }
                finally { searchGate.Release(); }
            }));
            var candidates = batches.SelectMany(batch => batch).DistinctBy(row => row.Number, StringComparer.Ordinal);
            var result = candidates.Where(row => terms.All(term => new[] { row.Number, row.Name, row.Address, row.City, row.PostCode }
                    .Any(value => value?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)))
                .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(row => row.Number, StringComparer.Ordinal).Take(50).ToArray();
            // A capped anchor might miss matching rows. Try a more selective term rather
            // than reporting a false empty/complete result from truncated candidates.
            if (result.Length == 50 || batches.All(batch => batch.Count < 200))
            {
                foreach (var row in result) locations[(scope, row.Number)] = new(row, clock.GetUtcNow().AddMinutes(5));
                return result;
            }
        }
        throw new ArgumentException("Er zijn te veel servicelocaties voor deze zoekopdracht. Voeg een specifieker woord of het volledige locatienummer toe.");
    }

    public async Task<BillingServiceLocation> GetLocationAsync(string number, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        var options = Settings();
        var scope = Scope(options);
        if (locations.TryGetValue((scope, number), out var entry) && entry.Expires > clock.GetUtcNow()) return entry.Value;
        return await FindLocationAsync(options, number, token) ?? throw new InvalidOperationException("Deze servicelocatie kon niet worden gevonden.");
    }

    private async Task<BillingServiceLocation?> FindLocationAsync(FinanceOptions options, string number, CancellationToken token)
    {
        var scope = Scope(options);
        if (locations.TryGetValue((scope, number), out var entry) && entry.Expires > clock.GetUtcNow()) return entry.Value;
        using var http = clients.CreateClient("FinanceBilling");
        var rows = await new MimirQueryClient(http).ReadAsync<BillingServiceLocation>(options, "LVS_MainEntityCard",
            LocationFields, $"No eq '{Escape(number)}'", row => row.Number, token, top: 1);
        if (rows.Count == 0) return null;
        if (rows.Count != 1 || rows[0].Number != number) throw new InvalidOperationException("Onverwacht antwoord bij het zoeken van een servicelocatie.");
        locations[(scope, number)] = new(rows[0], clock.GetUtcNow().AddMinutes(5));
        return rows[0];
    }

}
