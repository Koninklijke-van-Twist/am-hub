using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AM_Hub.Components.Shared;
using AMHub.Configuration;
using AMHub.Services.Finance;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class BillingChecks
{
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    public static async Task RunAsync()
    {
        var options = new Monitor(new FinanceOptions { ApiKey = "test", Company = "KVT", BaseUrl = "https://mimir.test/api/" });
        var reads = 0;


        using var handler = new Handler(async request =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var root = json.RootElement;
            Check(request.Headers.Authorization?.Scheme == "Bearer", "Billing requests need authentication");
            if (root.GetProperty("table").GetString() == "AppSalesPerson")
                return Json(new { value = new[] { new { Code = "AL", Name = "Alice", Privacy_Blocked = false } } });
            if (root.GetProperty("table").GetString() == "SalesPersonCard")
                return Json(new { value = new[] { new { Code = "AL", E_Mail = "alice@example.test" } } });
            var filter = root.GetProperty("filter").GetString()!;
            if (root.GetProperty("table").GetString() == "LVS_MainEntityCard")
            {
                Interlocked.Increment(ref reads);
                Check(root.GetProperty("top").GetInt32() is 1 or 200, "Bound location lookups, do not load all locations");
                if (filter.StartsWith("No eq"))
                    return filter == "No eq '100209'" ? Json(new { value = new[] { new { No = "100209", Description = "Testlocatie" } } }) : Json(new { value = Array.Empty<object>() });
                Check(filter.Contains("O''Brien") && !filter.Contains(" or "), "Search separate fields with escaped terms; never use unsupported cross-field OR");
                return Json(new { value = new[] { new { No = "L1", Description = "O'Brien Rotterdam", KVT_Address = "Straat 1", KVT_City = "Rotterdam", KVT_Post_Code = "1000AA" } } });
            }
            throw new Exception("Unexpected table: " + root.GetProperty("table").GetString());
        });
        var data = new FinanceBillingData(new Factory(handler), options, TimeProvider.System);
        var matches = await data.SearchAsync("O'Brien Rotterdam");
        Check(matches.Single().Number == "L1" && (await data.GetLocationAsync("L1")).City == "Rotterdam" && reads == 5, "Merge field searches, then populate exact-location cache");
        Check((await data.SearchAsync("100209")).Single().Number == "100209" && reads == 6, "A full location number must use one fast equality lookup");
        using (var crossField = new Handler(_ => Task.FromResult(Json(new { value = new[] { new { No = "L99", Description = "Liquin", KVT_City = "Rotterdam" } } }))))
        {
            var search = new FinanceBillingData(new Factory(crossField), options, TimeProvider.System);
            Check((await search.SearchAsync("Liquin Rotterdam")).Single().Number == "L99", "Terms can match different fields without sending cross-field OR to BC");
        }
        var anchorCalls = 0;
        using (var capped = new Handler(async request =>
        {
            Interlocked.Increment(ref anchorCalls);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var filter = json.RootElement.GetProperty("filter").GetString()!;
            return filter.Contains("'needle'") ? Json(new { value = new[] { new { No = "FOUND", Description = "anchor needle" } } })
                : Json(new { value = Enumerable.Range(0, 200).Select(i => new { No = "L" + i, Description = "anchor" }) });
        }))
        {
            var search = new FinanceBillingData(new Factory(capped), options, TimeProvider.System);
            Check((await search.SearchAsync("anchor needle")).Single().Number == "FOUND" && anchorCalls == 10,
                "A capped broad search must try another term rather than incorrectly reporting no match");
        }
        var mapping = WorkOrderLocations.From([("L1", "Locatie één"), ("L1", "Locatie één"), ("L2", "Locatie twee"), (null, null)]);
        Check(mapping.Length == 2, "Deduplicate workorder locations and skip empty locations");

        var path = Path.Combine(Path.GetTempPath(), "billing-checks-" + Guid.NewGuid().ToString("N"));
        var env = new EnvironmentStub(path);
        Directory.CreateDirectory(Path.Combine(path, "App_Data"));
        var obsoleteFile = Path.Combine(path, "App_Data", "finance-billing-notes-obsolete.json");
        await File.WriteAllTextAsync(obsoleteFile, "obsolete free text must never be read");
        var auth = new Auth();
        var catalog = new FinanceBillingCatalogStore(env, options, TimeProvider.System);
        var directory = new FinanceStaffDirectory(new Factory(handler), options, TimeProvider.System);
        var identity = new FinanceCurrentAssignee(auth, new Factory(handler), options);
        var bbAccess = new AMHub.Services.HubManagement.BbAccessService(auth,
            new AMHub.Services.HubManagement.BbAccessSettingsStore(env, options, TimeProvider.System), directory, identity);
        var service = new FinanceBillingNotesService(auth, data, catalog, identity, directory, bbAccess);
        var denied = false;
        try { await service.ReadAsync(); } catch (UnauthorizedAccessException) { denied = true; }
        Check(denied, "Anonymous users cannot read notes");
        auth.User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "actor3"), new Claim(ClaimTypes.Name, "Derde gebruiker"), new Claim(ClaimTypes.Email, "alice@example.test"), new Claim("email", "llissenberg@kvt.nl")], "test"));
        denied = false;
        try { await service.SaveSelectionAsync("UNKNOWN", [], 0); } catch (InvalidOperationException) { denied = true; }
        Check(denied && !(await service.ReadAsync()).Notes.ContainsKey("UNKNOWN"), "Only existing service locations can receive notes");
        denied = false;
        try { await service.AddTypeAsync("Coupa"); } catch (UnauthorizedAccessException) { denied = true; }
        Check(denied && !await service.CanAddTypesAsync(), "Empty editor configuration rejects type creation on server");
        await service.SetEditorAsync("AL", true);
        Check(await service.CanAddTypesAsync(), "Resolve BC editor permission via authenticated email");
        var types = await service.AddTypeAsync("Coupa");
        var id = types.Types.Single().Id;
        denied = false;
        try { await service.AddTypeAsync(" coupa "); } catch (ArgumentException) { denied = true; }
        Check(denied, "Reject duplicate type names ignoring case and whitespace");
        await service.SetEditorAsync("AL", false);
        denied = false;
        try { await service.AddTypeAsync("Proforma"); } catch (UnauthorizedAccessException) { denied = true; }
        Check(denied, "Revoked rights reject stale browser type creation");
        var update = await service.SaveSelectionAsync("L1", [id, id], 0);
        Check(update.Locations["L1"].ChangedBy == "actor3" && update.Locations["L1"].TypeIds.Length == 1,
            "Ordinary authenticated users may select existing types with server audit and deduplication");
        Check((await service.ReadAsync()).Notes["L1"].Text == "Coupa", "Invoice notes contain catalog choices only");
        Check((await service.GetOverviewAsync()).Locations.Length == 1, "Obsolete notes do not create table rows");
        denied = false;
        try { await service.SaveSelectionAsync("L1", ["invented text"], 1); } catch (ArgumentException) { denied = true; }
        Check(denied, "Free text or unknown type IDs cannot be saved");
        denied = false;
        try { await service.SaveSelectionAsync("L1", [], 0); } catch (FinanceBillingNoteConflictException) { denied = true; }
        Check(denied, "Reject concurrent location overwrites");
        await service.SaveSelectionAsync("L1", [], 1);
        Check((await service.ReadAsync()).Notes["L1"].Text == "" && (await service.GetOverviewAsync()).Locations.Length == 0, "Removing choices leaves no old text or rows");
        Check((await new FinanceBillingCatalogStore(env, options, TimeProvider.System).ReadAsync()).Types.Single().Id == id,
            "Catalog and location revisions survive restart");
        await Task.WhenAll(catalog.SetEditorAsync("A", true, "actor"),
            new FinanceBillingCatalogStore(env, options, TimeProvider.System).SetEditorAsync("B", true, "actor"));
        Check((await catalog.ReadAsync()).Editors.SequenceEqual(new[] { "A", "B" }), "Concurrent permission additions do not overwrite each other");
        var restored = new FinanceBillingNotesSnapshot("test", 1, new Dictionary<string, FinanceBillingNote>
        {
            ["L1"] = new("L1", "Coupa", 1, "actor", "Gebruiker", DateTimeOffset.UtcNow),
            ["L2"] = new("L2", "<script>alert(1)</script>", 1, "actor", "Gebruiker", DateTimeOffset.UtcNow)
        });
        using var provider = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<FinanceContractNotes>(ParameterView.FromDictionary(
            new Dictionary<string, object?> { ["Ready"] = true, ["Locations"] = mapping, ["Notes"] = restored.Notes }))).ToHtmlString());
        Check(html.Contains("Coupa, &lt;script&gt;") && !html.Contains("<script>") && !html.Contains("<details>") && !html.Contains("Locatie twee"), "Display only comma-separated notes safely without location names or expansion");
        Check(FinanceBillingSummary.Format(mapping, new Dictionary<string, FinanceBillingNote>
        {
            ["L1"] = new("L1", "Coupa\nbtw-verlegd", 1, "actor", "Gebruiker", DateTimeOffset.UtcNow),
            ["L2"] = new("L2", "Coupa\nMandagenstaat", 1, "actor", "Gebruiker", DateTimeOffset.UtcNow)
        }) == "Coupa, btw-verlegd, Mandagenstaat", "Deduplicate each agreement across all linked service locations");
        var catalogFile = Directory.GetFiles(Path.Combine(path, "App_Data"), "finance-billing-catalog-*.json").Single();
        await File.WriteAllTextAsync(catalogFile, "broken");
        denied = false;
        try { await service.ReadAsync(); } catch (JsonException) { denied = true; }
        Check(denied && await File.ReadAllTextAsync(catalogFile) == "broken", "Unreadable catalog is not treated as an empty list or overwritten");
        Console.WriteLine("Billing checks passed: location search, workorder locations, deduplication, persistence, conflicts, audit, authentication and safe rendering.");
    }
    sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory { public HttpClient CreateClient(string name) => new(handler, false); }
    sealed class Auth : AuthenticationStateProvider
    {
        public ClaimsPrincipal User { get; set; } = new(new ClaimsIdentity());
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(User));
    }
}
