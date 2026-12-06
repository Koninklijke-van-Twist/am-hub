using System.Security.Claims;
using AMHub.Services.Finance;
using Microsoft.AspNetCore.Components.Authorization;

namespace AMHub.Services.HubManagement;

public sealed class HubSwitcherSettingsService(AuthenticationStateProvider authentication,
    HubSwitcherSettingsStore store, FinanceStaffDirectory directory, FinanceCurrentAssignee identity, BbAccessService bbAccess)
{
    private async Task<string> ActorAsync()
    {
        var user = (await authentication.GetAuthenticationStateAsync()).User;
        if (user.Identity?.IsAuthenticated != true) throw new UnauthorizedAccessException("Meld je opnieuw aan.");
        return user.FindFirstValue("oid") ?? user.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier")
            ?? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.Identity.Name
            ?? throw new UnauthorizedAccessException("De gebruiker kon niet worden vastgesteld.");
    }
    public async Task<HubSwitcherSettings> ReadAsync(CancellationToken token = default)
    { await ActorAsync(); return await store.ReadAsync(token); }
    public async Task<HubSwitcherSettings> SetAsync(string code, bool selected, CancellationToken token = default)
    {
        await bbAccess.EnsureAsync(token);
        var actor = await ActorAsync();
        if (selected && !(await directory.GetAsync(token)).Any(person => person.Code == code))
            throw new ArgumentException("Deze medewerker is niet beschikbaar in BC.");
        return await store.SetAsync(code, selected, actor, token);
    }
    public async Task<bool> CanSwitchAsync(CancellationToken token = default)
    {
        if ((await authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated != true) return false;
        var settings = await store.ReadAsync(token);
        if (settings.Codes.Length == 0) return false;
        return (await identity.GetCodesAsync(token)).Any(code => settings.Codes.Contains(code, StringComparer.Ordinal));
    }
}
