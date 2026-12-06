using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace AMHub.Services.Finance;

public sealed class FinanceStaffSettingsService(AuthenticationStateProvider authentication,
    FinanceStaffSettingsStore settings, FinanceStaffDirectory directory, AMHub.Services.HubManagement.BbAccessService bbAccess)
{
    private async Task<string> ActorAsync()
    {
        var user = (await authentication.GetAuthenticationStateAsync()).User;
        if (user.Identity?.IsAuthenticated != true) throw new UnauthorizedAccessException("Meld je opnieuw aan.");
        return user.FindFirstValue("oid") ?? user.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier")
            ?? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.Identity.Name
            ?? throw new UnauthorizedAccessException("De gebruiker kon niet worden vastgesteld.");
    }
    public async Task<FinanceStaffSettings> ReadAsync(CancellationToken token = default)
    { await ActorAsync(); return await settings.ReadAsync(token); }
    public async Task<FinanceStaffSettings> SetAsync(string code, bool selected, CancellationToken token = default)
    {
        await bbAccess.EnsureAsync(token);
        var actor = await ActorAsync();
        if (selected && !(await directory.GetAsync(token)).Any(person => person.Code == code))
            throw new InvalidOperationException("Deze medewerker is niet beschikbaar in BC.");
        return await settings.SetAsync(code, selected, actor, token);
    }
    public async Task<IReadOnlyList<FinanceAssignee>> GetAllowedAsync(CancellationToken token = default)
    {
        var selected = await ReadAsync(token);
        if (selected.Codes.Length == 0) return [];
        return (await directory.GetAsync(token)).Where(person => selected.Codes.Contains(person.Code, StringComparer.Ordinal)).ToArray();
    }
}
