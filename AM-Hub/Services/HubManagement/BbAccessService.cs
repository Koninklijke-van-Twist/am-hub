using System.Security.Claims;
using AMHub.Services.Finance;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;

namespace AMHub.Services.HubManagement;

public sealed class BbAccessService(AuthenticationStateProvider authentication, BbAccessSettingsStore store,
    FinanceStaffDirectory directory, FinanceCurrentAssignee identity)
{
    public const string Policy = "BbHubAccess";
    public const string BuiltinCode = "LL";
    public const string BuiltinName = "Lars Lissenberg";
    public const string BuiltinEmail = "llissenberg@kvt.nl";
    public async Task<bool> CanVisitAsync(ClaimsPrincipal user, CancellationToken token = default)
    {
        if (user.Identity?.IsAuthenticated != true) return false;
        var claimTypes = new[] { ClaimTypes.Email, "email", "preferred_username", ClaimTypes.Upn, "upn" };
        if (user.Claims.Where(claim => claimTypes.Contains(claim.Type)).Select(claim => claim.Value)
            .Any(email => string.Equals(email.Trim(), BuiltinEmail, StringComparison.OrdinalIgnoreCase))) return true;
        var selected = await store.ReadAsync(token);
        var additional = selected.Codes.Where(code => code != BuiltinCode).ToHashSet(StringComparer.Ordinal);
        if (additional.Count == 0) return false;
        return (await identity.GetCodesAsync(user, token)).Any(additional.Contains);
    }
    public async Task<bool> CanVisitAsync(CancellationToken token = default) =>
        await CanVisitAsync((await authentication.GetAuthenticationStateAsync()).User, token);
    public async Task<string> EnsureAsync(CancellationToken token = default)
    {
        var user = (await authentication.GetAuthenticationStateAsync()).User;
        if (!await CanVisitAsync(user, token)) throw new UnauthorizedAccessException("Je hebt geen toegang tot de BB-hub.");
        return user.FindFirstValue("oid") ?? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.Identity!.Name
            ?? user.FindFirstValue("preferred_username") ?? user.FindFirstValue(ClaimTypes.Email)
            ?? throw new UnauthorizedAccessException("De gebruiker kon niet worden vastgesteld.");
    }
    public async Task<BbAccessSettings> ReadAsync(CancellationToken token = default)
    { await EnsureAsync(token); return await store.ReadAsync(token); }
    public async Task<BbAccessSettings> SetAsync(string code, bool selected, CancellationToken token = default)
    {
        var actor = await EnsureAsync(token);
        if (code == BuiltinCode)
        {
            if (!selected) throw new InvalidOperationException("Lars Lissenberg heeft altijd toegang tot de BB-hub.");
            return await store.ReadAsync(token);
        }
        if (selected && !(await directory.GetAsync(token)).Any(person => person.Code == code))
            throw new ArgumentException("Deze medewerker is niet beschikbaar in BC.");
        return await store.SetAsync(code, selected, actor, token);
    }
}

public sealed class BbAccessRequirement : IAuthorizationRequirement { }
public sealed class BbAccessHandler(BbAccessService access, ILogger<BbAccessHandler> logger) : AuthorizationHandler<BbAccessRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, BbAccessRequirement requirement)
    {
        try { if (await access.CanVisitAsync(context.User)) context.Succeed(requirement); }
        catch (Exception ex) { logger.LogWarning("BB-toegang controleren mislukt ({ErrorType}).", ex.GetType().Name); }
    }
}
