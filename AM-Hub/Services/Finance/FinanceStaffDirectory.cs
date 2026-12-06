using System.Text.Json.Serialization;
using AMHub.Configuration;
using Microsoft.Extensions.Options;

namespace AMHub.Services.Finance;

public sealed class FinanceAssignee
{
    [JsonPropertyName("Code")] public string Code { get; set; } = "";
    [JsonPropertyName("Name")] public string? Name { get; set; }
    [JsonPropertyName("Privacy_Blocked")] public bool PrivacyBlocked { get; set; }
    [JsonIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Code : Name;
}

public sealed class FinanceStaffDirectory(IHttpClientFactory clients, IOptionsMonitor<FinanceOptions> options, TimeProvider clock)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private FinanceAssignee[]? cached;
    private string? cachedScope;
    private DateTimeOffset expires;

    public async Task<IReadOnlyList<FinanceAssignee>> GetAsync(CancellationToken token = default)
    {
        await gate.WaitAsync(token);
        try
        {
            var settings = options.CurrentValue;
            var scope = settings.BaseUrl + "|" + settings.Company;
            if (cached is not null && scope == cachedScope && expires > clock.GetUtcNow()) return cached;
            if (string.IsNullOrWhiteSpace(settings.ApiKey)) throw new InvalidOperationException("De Mímir-API-sleutel ontbreekt.");
            using var http = clients.CreateClient("FinanceStaff");
            var rows = await new MimirQueryClient(http).ReadAsync<FinanceAssignee>(settings, "AppSalesPerson",
                ["Code", "Name", "Privacy_Blocked"], null, person => person.Code, token);
            cached = rows.Where(person => !person.PrivacyBlocked && !string.IsNullOrWhiteSpace(person.Code))
                .OrderBy(person => person.DisplayName, StringComparer.CurrentCultureIgnoreCase).ThenBy(person => person.Code, StringComparer.Ordinal).ToArray();
            cachedScope = scope;
            expires = clock.GetUtcNow().AddMinutes(5);
            return cached;
        }
        finally { gate.Release(); }
    }
}
