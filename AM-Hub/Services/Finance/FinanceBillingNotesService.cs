using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace AMHub.Services.Finance;

public sealed record BillingAgreementsOverview(BillingCatalogSnapshot Catalog,
    ContractServiceLocation[] Locations);

public sealed class FinanceBillingNotesService(AuthenticationStateProvider authentication, FinanceBillingData data,
    FinanceBillingCatalogStore catalog, FinanceCurrentAssignee identity, FinanceStaffDirectory directory, AMHub.Services.HubManagement.BbAccessService bbAccess)
{
    private async Task<(string Id, string Name)> ActorAsync()
    {
        var user = (await authentication.GetAuthenticationStateAsync()).User;
        if (user.Identity?.IsAuthenticated != true) throw new UnauthorizedAccessException("Meld je opnieuw aan.");
        var id = user.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier") ?? user.FindFirstValue("oid")
            ?? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.Identity.Name;
        if (string.IsNullOrWhiteSpace(id)) throw new UnauthorizedAccessException("De gebruiker kon niet worden vastgesteld.");
        return (id, user.Identity.Name ?? user.FindFirstValue("name") ?? id);
    }
    public async Task<FinanceBillingNotesSnapshot> ReadAsync(CancellationToken token = default)
    {
        await ActorAsync();
        var settings = await catalog.ReadAsync(token);
        var notes = new Dictionary<string, FinanceBillingNote>(StringComparer.Ordinal);
        foreach (var location in settings.Locations.Values)
        {
            var names = settings.Types.Where(type => location.TypeIds.Contains(type.Id, StringComparer.Ordinal)).Select(type => type.Name);
            var text = string.Join("\n", names);
            notes[location.Number] = new(location.Number, text, location.Revision, location.ChangedBy, location.ChangedByName, location.ChangedAt);
        }
        return new(settings.Scope, settings.Version, notes);
    }
    public async Task<BillingCatalogSnapshot> ReadCatalogAsync(CancellationToken token = default)
    { await ActorAsync(); return await catalog.ReadAsync(token); }
    public async Task<BillingCatalogSnapshot> SetEditorAsync(string code, bool selected, CancellationToken token = default)
    {
        await bbAccess.EnsureAsync(token);
        var actor = await ActorAsync();
        if (selected && !(await directory.GetAsync(token)).Any(person => person.Code == code))
            throw new ArgumentException("Deze medewerker is niet beschikbaar in BC.");
        return await catalog.SetEditorAsync(code, selected, actor.Id, token);
    }
    public async Task<bool> CanAddTypesAsync(CancellationToken token = default)
    {
        await ActorAsync();
        var settings = await catalog.ReadAsync(token);
        if (settings.Editors.Length == 0) return false;
        return (await identity.GetCodesAsync(token)).Any(code => settings.Editors.Contains(code, StringComparer.Ordinal));
    }
    public async Task<BillingCatalogSnapshot> AddTypeAsync(string name, CancellationToken token = default)
    {
        var actor = await ActorAsync();
        return await catalog.AddTypeAsync(name, await identity.GetCodesAsync(token), actor.Id, token);
    }
    public async Task<BillingAgreementsOverview> GetOverviewAsync(CancellationToken token = default)
    {
        await ActorAsync();
        var settings = await catalog.ReadAsync(token);
        var locations = settings.Locations.Values.Where(location => location.TypeIds.Length > 0)
            .ToDictionary(location => location.Number, location => new ContractServiceLocation(location.Number, location.Name), StringComparer.Ordinal);
        return new(settings, locations.Values.OrderBy(location => location.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
    }
    public async Task<BillingServiceLocation[]> SearchAsync(string query, CancellationToken token = default)
    { await ActorAsync(); return await data.SearchAsync(query, token); }
    public async Task<BillingServiceLocation> GetLocationAsync(string number, CancellationToken token = default)
    { await ActorAsync(); return await data.GetLocationAsync(number, token); }
    public async Task<BillingCatalogSnapshot> SaveSelectionAsync(string number, string[] ids, long expectedRevision, CancellationToken token = default)
    {
        var actor = await ActorAsync();
        var location = await data.GetLocationAsync(number, token);
        return await catalog.SaveLocationAsync(location, ids, expectedRevision, actor.Id, actor.Name, token);
    }
}
