using System.Security.Claims;
using AMHub.Configuration;
using AMHub.Models.BusinessCentral;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Options;

namespace AMHub.Services.Finance;

public sealed class FinanceCurrentAssignee(AuthenticationStateProvider authentication,
    IHttpClientFactory clients, IOptionsMonitor<FinanceOptions> configuration)
{
    // Scoped to the current Blazor circuit (or HTTP request), never shared between sessions.
    private readonly SemaphoreSlim lookupGate = new(1, 1);
    private (string BaseUrl, string Company, string ApiKey, string User)? cachedKey;
    private string[] cachedCodes = [];
    public async Task<string[]> GetCodesAsync(CancellationToken token = default)
    {
        var user = (await authentication.GetAuthenticationStateAsync()).User;
        return await GetCodesAsync(user, token);
    }
    public async Task<string[]> GetCodesAsync(ClaimsPrincipal user, CancellationToken token = default)
    {
        if (user.Identity?.IsAuthenticated != true) throw new UnauthorizedAccessException("Meld je opnieuw aan.");
        var types = new[] { ClaimTypes.Email, "email", "preferred_username", ClaimTypes.Upn, "upn" };
        var emails = user.Claims.Where(claim => types.Contains(claim.Type)).Select(claim => claim.Value)
            .Select(value => value.Trim())
            .Where(value => value.Contains('@')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (emails.Length == 0) return [];
        var options = configuration.CurrentValue;
        var userKey = System.Text.Json.JsonSerializer.Serialize(user.Claims
            .Where(claim => types.Contains(claim.Type) || claim.Type is "oid" or "tid" or "sub"
                || claim.Type == ClaimTypes.NameIdentifier || claim.Type == "http://schemas.microsoft.com/identity/claims/objectidentifier")
            .Select(claim => new[] { claim.Type, claim.Value }).OrderBy(pair => pair[0], StringComparer.Ordinal).ThenBy(pair => pair[1], StringComparer.Ordinal));
        var key = (options.BaseUrl, options.Company, options.ApiKey, userKey);
        await lookupGate.WaitAsync(token);
        try
        {
            if (cachedKey == key) return [.. cachedCodes];
            using var http = clients.CreateClient("FinanceStaff");
            var filter = string.Join(" or ", emails.Select(email => $"E_Mail eq '{email.Replace("'", "''")}'"));
            var people = await new MimirQueryClient(http).ReadAsync<SalesPersonCard>(options,
                "SalesPersonCard", ["Code", "E_Mail"], filter, person => person.Code, token);
            var codes = people.Where(person => !string.IsNullOrWhiteSpace(person.Code)
                    && emails.Contains(person.Email?.Trim(), StringComparer.OrdinalIgnoreCase))
                .Select(person => person.Code!).Distinct(StringComparer.Ordinal).ToArray();
            cachedCodes = codes;
            cachedKey = key;
            return [.. codes];
        }
        finally { lookupGate.Release(); }
    }
    public static bool Matches(bool enabled, IEnumerable<string> codes, FinanceAssignment? assignment) =>
        !enabled || assignment?.Code is { } code && codes.Contains(code, StringComparer.Ordinal);
}
