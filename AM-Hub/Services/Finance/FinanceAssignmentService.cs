using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace AMHub.Services.Finance;

public sealed class FinanceAssignmentService(AuthenticationStateProvider authentication, FinanceAssignmentStore store,
    FinanceStaffSettingsService staff, FinanceContractOverview contracts, TrialWorkOrderOverview trials,
    CorrectiveWorkOrderOverview corrective, InstallmentOverview installments)
{
    private async Task<string> ActorAsync()
    {
        var user = (await authentication.GetAuthenticationStateAsync()).User;
        if (user.Identity?.IsAuthenticated != true) throw new UnauthorizedAccessException("Meld je opnieuw aan.");
        return user.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier")
            ?? user.FindFirstValue("oid") ?? user.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? user.Identity.Name ?? throw new UnauthorizedAccessException("De gebruiker kon niet worden vastgesteld.");
    }

    public async Task<FinanceAssignmentSnapshot> ReadAsync(CancellationToken token = default)
    { await ActorAsync(); return await store.ReadAsync(token); }

    public async Task<FinanceAssignmentSnapshot> AssignAsync(IReadOnlyDictionary<string, long> expected, string? code,
        CancellationToken token = default)
    {
        var actor = await ActorAsync();
        var allowed = (contracts.State.Snapshot?.Contracts.Select(FinanceAssignmentKey.Contract) ?? [])
            .Concat(trials.State.Snapshot?.Projects.Select(project => FinanceAssignmentKey.Project(project.JobNumber)) ?? [])
            .Concat(corrective.State.Snapshot?.Projects.Select(project => FinanceAssignmentKey.Project(project.JobNumber)) ?? [])
            .Concat(installments.State.Snapshot?.Lines.Select(FinanceAssignmentKey.Installment).OfType<string>() ?? [])
            .ToHashSet(StringComparer.Ordinal);
        if (expected.Count == 0 || expected.Keys.Any(key => !allowed.Contains(key)))
            throw new InvalidOperationException("Een geselecteerde regel staat niet meer in het overzicht. Ververs je selectie.");
        FinanceAssignee? person = null;
        if (code is not null)
            person = (await staff.GetAllowedAsync(token)).SingleOrDefault(person => person.Code == code)
                ?? throw new InvalidOperationException("Deze medewerker is niet meer beschikbaar. Kies een andere medewerker.");
        return await store.UpdateAsync(expected, person?.Code, person?.DisplayName, actor, token);
    }
}
