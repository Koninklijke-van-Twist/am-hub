using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Authorization;

namespace FinanceUiChecks;

internal sealed class BillingFixtureAuth : AuthenticationStateProvider
{
    public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(new ClaimsPrincipal(
        new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "test-user"), new Claim(ClaimTypes.Name, "test@example.test"), new Claim(ClaimTypes.Email, "test@example.test")], "test"))));
}
internal sealed class BillingFixtureHandler : HttpMessageHandler
{
    public static int IdentityQueries;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var root = json.RootElement;
        if (root.GetProperty("table").GetString() == "SalesPersonCard") Interlocked.Increment(ref IdentityQueries);
        object result = root.GetProperty("table").GetString() switch
        {
            "AppSalesPerson" => new { value = new[] { new { Code = "AL", Name = "Alice", Privacy_Blocked = false }, new { Code = "BO", Name = "Bob", Privacy_Blocked = false } } },
            "SalesPersonCard" => new { value = new[] { new { Code = "AL", E_Mail = "test@example.test" } } },
            "LVS_MainEntityCard" => new { value = new[] { new { No = "L1", Description = "Testlocatie", KVT_Address = "Teststraat 1", KVT_City = "Rotterdam", KVT_Post_Code = "1000AA" } } },
            _ => throw new Exception("Unexpected fixture request")
        };
        return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(result), Encoding.UTF8, "application/json") };
    }
}
