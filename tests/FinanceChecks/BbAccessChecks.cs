using System.Net;
using System.Security.Claims;
using System.Text;
using AMHub.Configuration;
using AMHub.Services.Finance;
using AMHub.Services.HubManagement;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging.Abstractions;

internal static class BbAccessChecks
{
    public static async Task RunAsync()
    {
        static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        Check(SettingsLoadError.Describe(new UnauthorizedAccessException(), false).Contains("App_Data")
            && SettingsLoadError.Describe(new InvalidOperationException("De Mímir-API-sleutel ontbreekt."), true).Contains("Mimir:ApiKey ontbreekt")
            && SettingsLoadError.Describe(new HttpRequestException("private error", null, HttpStatusCode.Unauthorized), true).Contains("Mímir weigert")
            && !SettingsLoadError.Describe(new Exception("secret-value"), true).Contains("secret-value"),
            "Live diagnostics distinguish storage, configuration and Mimir access without exposing raw errors");
        var path = Path.Combine(Path.GetTempPath(), "bb-access-" + Guid.NewGuid().ToString("N"));
        var options = new Monitor(new FinanceOptions { ApiKey = "test", BaseUrl = "https://mimir.test/api/", Company = "Test" });
        var store = new BbAccessSettingsStore(new EnvironmentStub(path), options, TimeProvider.System);
        var auth = new Auth();
        using var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("""{"value":[{"Code":"AL","Name":"Alice","E_Mail":"alice@example.test"}]}""", Encoding.UTF8, "application/json") }));
        var directory = new FinanceStaffDirectory(new Factory(handler), options, TimeProvider.System);
        var access = new BbAccessService(auth, store, directory, new FinanceCurrentAssignee(auth, new Factory(handler), options));
        Check((await store.ReadAsync()).Codes.SequenceEqual(new[] { "LL" }), "Lars must always be included without saved configuration");
        ClaimsPrincipal User(string email, bool authenticated = true) => new(new ClaimsIdentity([new Claim(ClaimTypes.Email, email), new Claim(ClaimTypes.NameIdentifier, email)], authenticated ? "test" : null));
        Check(!await access.CanVisitAsync(User("llissenberg@kvt.nl", false)), "Anonymous users cannot impersonate the built-in administrator");
        Check(!await access.CanVisitAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "llissenberg@kvt.nl")], "test"))),
            "An editable display name must never grant built-in administrator access");
        auth.User = User("llissenberg@kvt.nl");
        Check(await access.CanVisitAsync(), "Authenticated Lars has permanent access");
        var denied = false;
        try { await access.SetAsync("LL", false); } catch (InvalidOperationException) { denied = true; }
        Check(denied && (await store.ReadAsync()).Codes.Contains("LL"), "Built-in access cannot be removed");
        var alice = User("alice@example.test");
        Check(!await access.CanVisitAsync(alice), "Other authenticated employees are denied by default");
        await access.SetAsync("AL", true);
        Check(await access.CanVisitAsync(alice), "Selected employee is matched through authenticated email and BC code");
        Check(!await access.CanVisitAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice@example.test")], "test"))),
            "An editable display name cannot impersonate a selected employee");
        var requirement = new BbAccessRequirement();
        var authorized = new AuthorizationHandlerContext([requirement], alice, null);
        await new BbAccessHandler(access, NullLogger<BbAccessHandler>.Instance).HandleAsync(authorized);
        Check(authorized.HasSucceeded, "The HTTP/component policy accepts explicitly selected employees");
        await access.SetAsync("AL", false);
        var revoked = new AuthorizationHandlerContext([requirement], alice, null);
        await new BbAccessHandler(access, NullLogger<BbAccessHandler>.Instance).HandleAsync(revoked);
        Check(!revoked.HasSucceeded, "The policy rejects a revoked user on the next request");
        auth.User = alice;
        denied = false;
        try { await access.SetAsync("AL", true); } catch (UnauthorizedAccessException) { denied = true; }
        Check(denied, "Non-admins cannot give themselves BB access");
        var settingsFile = Directory.GetFiles(Path.Combine(path, "App_Data"), "bb-access-settings-*.json").Single();
        await File.WriteAllTextAsync(settingsFile, "broken");
        auth.User = User("LLISSENBERG@KVT.NL");
        Check(await access.CanVisitAsync(), "Lars remains admitted during storage failures and email matching ignores case");
        Check(typeof(AM_Hub.Components.Pages.BlackBelt.BlackBeltHome).GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .Cast<AuthorizeAttribute>().Any(attribute => attribute.Policy == BbAccessService.Policy), "Every BB page route must require the BB access policy");
        Console.WriteLine("BB access checks passed: permanent administrator, explicit grants, policy, revocation and no self-elevation.");
    }
    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory { public HttpClient CreateClient(string name) => new(handler, false); }
    private sealed class Auth : AuthenticationStateProvider
    {
        public ClaimsPrincipal User { get; set; } = new(new ClaimsIdentity());
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(User));
    }
}
