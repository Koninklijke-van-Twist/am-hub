using AMHub.Services.Finance;
using FinanceUiChecks;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Playwright;
using Microsoft.AspNetCore.Components.Authorization;

var testRoot = Path.Combine(Path.GetTempPath(), "finance-ui-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(testRoot);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions {
    ContentRootPath = testRoot,
    EnvironmentName = "Development" });
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.Configure<AMHub.Configuration.FinanceOptions>(options => { options.ApiKey = "test"; options.BaseUrl = "https://mimir.test/api/"; });
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<FinanceAssignmentStore>();
builder.Services.AddSingleton<FinanceStaffSettingsStore>();
builder.Services.AddSingleton<FinanceStaffDirectory>();
builder.Services.AddScoped<FinanceStaffSettingsService>();
builder.Services.AddSingleton<FinanceBillingCatalogStore>();
builder.Services.AddScoped<FinanceCurrentAssignee>();
builder.Services.AddSingleton<AMHub.Services.HubManagement.HubSwitcherSettingsStore>();
builder.Services.AddScoped<AMHub.Services.HubManagement.HubSwitcherSettingsService>();
builder.Services.AddSingleton<AMHub.Services.HubManagement.BbAccessSettingsStore>();
builder.Services.AddScoped<AMHub.Services.HubManagement.BbAccessService>();
builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, AMHub.Services.HubManagement.BbAccessHandler>();
builder.Services.AddAuthentication("test").AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, BbTestAuthentication>("test", _ => { });
builder.Services.AddAuthorization(options => options.AddPolicy(AMHub.Services.HubManagement.BbAccessService.Policy,
    policy => policy.RequireAuthenticatedUser().AddRequirements(new AMHub.Services.HubManagement.BbAccessRequirement())));
builder.Services.Configure<AMHub.Configuration.BusinessCentralOptions>(options => { options.BaseUrl = "https://bc.test/ODataV4/"; options.Company = "Test"; });
builder.Services.AddSingleton<AMHub.Services.ServiceCoordination.CoordinatorSettingsStore>();
builder.Services.AddScoped<AMHub.Services.ServiceCoordination.CoordinatorSettingsService>();
builder.Services.AddSingleton<AMHub.Services.ServiceCoordination.CoordinatorReportOverview>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<AMHub.Services.ServiceCoordination.CoordinatorReportOverview>());
builder.Services.AddHttpClient<AMHub.Services.ServiceCoordination.CoordinatorReportService>()
    .ConfigurePrimaryHttpMessageHandler(() => new ScFixtureHandler());
builder.Services.AddHttpClient("FinanceStaff").ConfigurePrimaryHttpMessageHandler(() => new BillingFixtureHandler());
builder.Services.AddSingleton<AuthenticationStateProvider, BillingFixtureAuth>();
builder.Services.AddHttpClient("FinanceBilling").ConfigurePrimaryHttpMessageHandler(() => new BillingFixtureHandler());
builder.Services.AddSingleton<FinanceBillingData>();
builder.Services.AddScoped<FinanceBillingNotesService>();
await using var app = builder.Build();
await app.Services.GetRequiredService<AMHub.Services.HubManagement.BbAccessSettingsStore>().SetAsync("AL", true, "test-setup");
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapGet("/bb-access-probe", () => "BB access granted").RequireAuthorization(AMHub.Services.HubManagement.BbAccessService.Policy);
app.MapStaticAssets();
app.MapRazorComponents<FixtureApp>().AddInteractiveServerRenderMode();
await app.StartAsync();
try
{
    var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using (var client = new HttpClient { BaseAddress = new Uri(address) })
    {
        if ((await client.GetAsync("/bb-access-probe")).StatusCode != System.Net.HttpStatusCode.Unauthorized) throw new Exception("Anonymous BB requests must be rejected");
        foreach (var (email, expected) in new[] {
            ("outsider@example.test", System.Net.HttpStatusCode.Forbidden),
            ("llissenberg@kvt.nl", System.Net.HttpStatusCode.OK),
            ("test@example.test", System.Net.HttpStatusCode.OK) })
        {
            client.DefaultRequestHeaders.Remove("X-Test-Email"); client.DefaultRequestHeaders.Add("X-Test-Email", email);
            if ((await client.GetAsync("/bb-access-probe")).StatusCode != expected) throw new Exception("HTTP BB policy failed for " + email);
        }
    }
    using var playwright = await Playwright.CreateAsync();
    await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
    var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1280, Height = 800 } });
    var errors = new List<string>();
    page.PageError += (_, error) => errors.Add(error);
    await page.GotoAsync(address);
    await page.GetByText("Project één", new() { Exact = true }).WaitForAsync();
    if (await page.GetByRole(AriaRole.Form, new() { Name = "Selectie toewijzen" }).CountAsync() != 0) throw new Exception("Bulk bar should be hidden without a selection");
    if (await page.Locator("tbody select").CountAsync() != 0) throw new Exception("Assignment column must be read-only");
    await page.GetByLabel("Project J1 selecteren", new() { Exact = true }).CheckAsync();
    await page.GetByLabel("Medewerker voor selectie").SelectOptionAsync("staff:AL");
    await page.GetByRole(AriaRole.Button, new() { Name = "Toewijzen", Exact = true }).ClickAsync();
    await page.GetByText("1 opgeslagen", new() { Exact = true }).WaitForAsync();
    await page.GetByLabel("Filter toevoegen voor Naam", new() { Exact = true }).ClickAsync();
    await page.Locator(".column-filter-form").WaitForAsync();
    await page.GetByLabel("Vergelijking", new() { Exact = true }).SelectOptionAsync("bevat");
    await page.GetByLabel("Waarde", new() { Exact = true }).FillAsync("Project");
    await page.GetByRole(AriaRole.Button, new() { Name = "Filter toevoegen", Exact = true }).ClickAsync();
    await page.Locator("thead input[type=checkbox]").CheckAsync();
    await page.GetByText("2 geselecteerd", new() { Exact = true }).WaitForAsync();
    await page.GetByLabel("Medewerker voor selectie").SelectOptionAsync("staff:BO");
    await page.GetByRole(AriaRole.Button, new() { Name = "Toewijzen", Exact = true }).ClickAsync();
    await page.GetByText("2 opgeslagen", new() { Exact = true }).WaitForAsync();
    await page.Locator(".column-filter button").ClickAsync();
    if (await page.GetByLabel("Toegewezen aan J3", new() { Exact = true }).InnerTextAsync() != "Niet toegewezen") throw new Exception("Hidden row was assigned");
    if (await page.GetByLabel("Toegewezen aan J2", new() { Exact = true }).InnerTextAsync() != "Bob") throw new Exception("Bulk assignment not rendered");
    await page.GetByRole(AriaRole.Button, new() { Name = "Tweede tab", Exact = true }).ClickAsync();
    if (await page.GetByLabel("Toegewezen aan J1", new() { Exact = true }).InnerTextAsync() != "Bob") throw new Exception("Project assignment not shared between tabs");
    await page.GetByLabel("Project J1 selecteren", new() { Exact = true }).CheckAsync();
    await page.GetByLabel("Medewerker voor selectie").SelectOptionAsync("clear");
    await page.GetByRole(AriaRole.Button, new() { Name = "Toewijzen", Exact = true }).ClickAsync();
    await page.GetByText("1 opgeslagen", new() { Exact = true }).WaitForAsync();
    await page.ReloadAsync();
    await page.GetByLabel("Toegewezen aan J2", new() { Exact = true }).WaitForAsync();
    await Assertions.Expect(page.GetByLabel("Toegewezen aan J2", new() { Exact = true })).ToHaveTextAsync("Bob");
    await Assertions.Expect(page.GetByLabel("Toegewezen aan J1", new() { Exact = true })).ToHaveTextAsync("Niet toegewezen");
    await page.GotoAsync(address + "/bb/f/facturatieafspraken");
    await page.GetByText("Er zijn nog geen medewerkers toegevoegd.").WaitForAsync();
    await page.GetByLabel("Medewerker toevoegen", new() { Exact = true }).SelectOptionAsync("AL");
    await page.GetByRole(AriaRole.Button, new() { Name = "Toevoegen", Exact = true }).ClickAsync();
    await page.GetByText("Medewerker toegevoegd.", new() { Exact = true }).WaitForAsync();
    await page.GotoAsync(address + "/billing");
    await page.GetByText("Geen servicelocaties met afspraken gevonden.").WaitForAsync();
    await Assertions.Expect(page.GetByLabel("Naam afspraaktype", new() { Exact = true })).ToHaveCountAsync(0);
    await Assertions.Expect(page.GetByLabel("Servicelocatienummer", new() { Exact = true })).ToHaveCountAsync(0);
    await page.GetByRole(AriaRole.Button, new() { Name = "Servicelocatie toevoegen", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByLabel("Servicelocatienummer", new() { Exact = true })).ToHaveCountAsync(1);
    await page.GetByRole(AriaRole.Button, new() { Name = "Afspraaktype toevoegen", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByLabel("Servicelocatienummer", new() { Exact = true })).ToHaveCountAsync(0);
    await page.GetByLabel("Naam afspraaktype", new() { Exact = true }).FillAsync("Coupa");
    await page.GetByRole(AriaRole.Button, new() { Name = "Afspraaktype opslaan", Exact = true }).ClickAsync();
    await page.GetByText("Afspraaktype toegevoegd.", new() { Exact = true }).WaitForAsync();
    await page.GetByLabel("Naam afspraaktype", new() { Exact = true }).FillAsync("Proforma");
    await page.GetByRole(AriaRole.Button, new() { Name = "Afspraaktype opslaan", Exact = true }).ClickAsync();
    await page.GetByText("Afspraaktype toegevoegd.", new() { Exact = true }).WaitForAsync();
    async Task AddLocation()
    {
        await page.GetByRole(AriaRole.Button, new() { Name = "Servicelocatie toevoegen", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByLabel("Naam afspraaktype", new() { Exact = true })).ToHaveCountAsync(0);
        await page.GetByLabel("Servicelocatienummer", new() { Exact = true }).FillAsync("L1");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Coupa", Exact = true }).CheckAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Proforma", Exact = true }).CheckAsync();
        await Assertions.Expect(page.Locator(".agreement-option.selected")).ToHaveCountAsync(2);
        await page.GetByRole(AriaRole.Button, new() { Name = "Toevoegen", Exact = true }).ClickAsync();
        await page.GetByText("Servicelocatie toegevoegd.", new() { Exact = true }).WaitForAsync();
    }
    await AddLocation();
    const string noteText = "Coupa\nProforma";
    await Assertions.Expect(page.Locator(".note-editor")).ToHaveCountAsync(0);
    await Assertions.Expect(page.Locator(".saved-locations tbody tr")).ToHaveCountAsync(1);
    await Assertions.Expect(page.Locator(".saved-locations .column-filter")).ToHaveCountAsync(0);
    await page.GetByRole(AriaRole.Button, new() { Name = "Sorteren op Servicelocatienummer", Exact = true }).ClickAsync();
    await Assertions.Expect(page.Locator(".saved-locations th").First).ToHaveAttributeAsync("aria-sort", "ascending");
    await page.GetByRole(AriaRole.Button, new() { Name = "Filter toevoegen voor Facturatieafspraken", Exact = true }).ClickAsync();
    await page.GetByLabel("Vergelijking", new() { Exact = true }).SelectOptionAsync("bevat");
    await page.GetByLabel("Waarde", new() { Exact = true }).FillAsync("Ontbreekt");
    await page.GetByRole(AriaRole.Button, new() { Name = "Filter toevoegen", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Afspraak toevoegen aan L1", Exact = true })).ToHaveCountAsync(0);
    await page.Locator(".saved-locations .column-filter button").ClickAsync();
    await page.GetByLabel("Zoeken in alle afspraakkolommen").FillAsync("L1 Proforma");
    await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Afspraak toevoegen aan L1", Exact = true })).ToHaveCountAsync(1);
    await page.ReloadAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Proforma verwijderen van L1", Exact = true }).ClickAsync();
    await page.GetByText("Afspraak verwijderd.", new() { Exact = true }).WaitForAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Afspraak toevoegen aan L1", Exact = true }).ClickAsync();
    await Assertions.Expect(page.Locator(".agreement-dropdown button")).ToHaveCountAsync(1);
    await page.Locator(".agreement-dropdown").GetByRole(AriaRole.Button, new() { Name = "Proforma", Exact = true }).ClickAsync();
    await page.GetByText("Afspraak toegevoegd.", new() { Exact = true }).WaitForAsync();
    await page.GotoAsync(address + "/bb/f/facturatieafspraken");
    await page.GetByRole(AriaRole.Button, new() { Name = "Alice verwijderen", Exact = true }).ClickAsync();
    await page.GetByText("Er zijn nog geen medewerkers toegevoegd.").WaitForAsync();
    await page.GotoAsync(address + "/billing");
    await Assertions.Expect(page.GetByLabel("Naam afspraaktype", new() { Exact = true })).ToHaveCountAsync(0);
    await page.GetByRole(AriaRole.Button, new() { Name = "Coupa verwijderen van L1", Exact = true }).ClickAsync();
    await page.GetByText("Afspraak verwijderd.", new() { Exact = true }).WaitForAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Proforma verwijderen van L1", Exact = true }).ClickAsync();
    await page.GetByText("Afspraak verwijderd.", new() { Exact = true }).WaitForAsync();
    await page.GetByText("Geen servicelocaties met afspraken gevonden.").WaitForAsync();
    await AddLocation();
    await page.GotoAsync(address);
    await Assertions.Expect(page.Locator(".contract-notes-fixture .billing-notes")).ToHaveTextAsync(noteText.Replace("\n", ", "));
    await Assertions.Expect(page.Locator(".contract-notes-fixture details")).ToHaveCountAsync(0);
    await page.GotoAsync(address + "/bb/f/te-factureren-werk");
    await page.GetByText("Er zijn nog geen medewerkers toegevoegd.").WaitForAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "AM-hub", Exact = true })).ToHaveAttributeAsync("href", "bb/am");
    await page.GetByLabel("Medewerker toevoegen", new() { Exact = true }).SelectOptionAsync("AL");
    await page.GetByRole(AriaRole.Button, new() { Name = "Toevoegen", Exact = true }).ClickAsync();
    await page.GetByText("Medewerker toegevoegd.", new() { Exact = true }).WaitForAsync();
    await Assertions.Expect(page.Locator("#bb-staff option[value='AL']")).ToHaveCountAsync(0);
    await page.ReloadAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Alice verwijderen", Exact = true }).WaitForAsync();
    using (var scope = app.Services.CreateScope())
        if ((await scope.ServiceProvider.GetRequiredService<FinanceStaffSettingsService>().GetAllowedAsync()).Single().Code != "AL")
            throw new Exception("BB selection must control F-hub staff");
    await page.GetByRole(AriaRole.Button, new() { Name = "Alice verwijderen", Exact = true }).ClickAsync();
    await page.GetByText("Er zijn nog geen medewerkers toegevoegd.").WaitForAsync();
    await Assertions.Expect(page.Locator("#bb-staff option[value='AL']")).ToHaveCountAsync(1);
    using (var scope = app.Services.CreateScope())
        if ((await scope.ServiceProvider.GetRequiredService<FinanceStaffSettingsService>().GetAllowedAsync()).Count != 0)
            throw new Exception("Removed BB staff must disappear from F-hub options");
    await page.GotoAsync(address + "/bb/sc/rapporten");
    await page.GetByText("Er zijn nog geen medewerkers toegevoegd.").WaitForAsync();
    await page.GetByLabel("Medewerker toevoegen", new() { Exact = true }).SelectOptionAsync("AL");
    await page.GetByRole(AriaRole.Button, new() { Name = "Toevoegen", Exact = true }).ClickAsync();
    await page.GetByText("Medewerker toegevoegd.", new() { Exact = true }).WaitForAsync();
    await page.ReloadAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Alice verwijderen", Exact = true }).WaitForAsync();
    using (var scope = app.Services.CreateScope())
        if (!(await scope.ServiceProvider.GetRequiredService<AMHub.Services.ServiceCoordination.CoordinatorSettingsService>().ReadAsync()).Codes.SequenceEqual(new[] { "AL" }))
            throw new Exception("SC selection must persist separately from finance settings");
    await page.GetByRole(AriaRole.Button, new() { Name = "Alice verwijderen", Exact = true }).ClickAsync();
    await page.GetByText("Er zijn nog geen medewerkers toegevoegd.").WaitForAsync();
    await page.GotoAsync(address + "/sc-check");
    await Assertions.Expect(page.Locator(".reports-page .column-filter")).ToHaveCountAsync(0);
    await Assertions.Expect(page.Locator(".reports-page tbody tr")).ToHaveCountAsync(2);
    await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Sorteren op Rapport status", Exact = true })).ToHaveCountAsync(1);
    await page.GetByRole(AriaRole.Button, new() { Name = "Filter toevoegen voor Inkooporder status", Exact = true }).ClickAsync();
    await page.GetByLabel("Waarde", new() { Exact = true }).FillAsync("Besteld");
    await page.GetByRole(AriaRole.Button, new() { Name = "Filter toevoegen", Exact = true }).ClickAsync();
    await Assertions.Expect(page.Locator(".reports-page .child-order")).ToHaveCountAsync(1);
    await Assertions.Expect(page.Locator(".reports-page .child-order")).ToContainTextAsync("Goedgekeurd");
    await page.Locator(".reports-page .column-filter button").ClickAsync();
    await Assertions.Expect(page.Locator(".reports-page .column-filter")).ToHaveCountAsync(0);
    await Assertions.Expect(page.Locator(".reports-page .table-footer")).ToContainTextAsync("Laatst volledig opgehaald:");
    var scReads = ScFixtureHandler.Selections;
    await page.ReloadAsync();
    await Assertions.Expect(page.Locator(".reports-page tbody tr")).ToHaveCountAsync(2);
    if (ScFixtureHandler.Selections != scReads) throw new Exception("Opening a warm SC overview must reuse the snapshot instead of fetching all workorders again");
    await page.GetByRole(AriaRole.Button, new() { Name = "Filter toevoegen voor Taak", Exact = true }).ClickAsync();
    await page.GetByLabel("Waarde", new() { Exact = true }).FillAsync("CO");
    await page.GetByRole(AriaRole.Button, new() { Name = "Filter toevoegen", Exact = true }).ClickAsync();
    await Assertions.Expect(page.Locator(".reports-page tbody tr")).ToHaveCountAsync(2);
    await Assertions.Expect(page.Locator(".reports-page .parent-order")).ToHaveCountAsync(1);
    await Assertions.Expect(page.Locator(".reports-page .parent-order")).ToContainTextAsync("P1");
    await Assertions.Expect(page.Locator(".reports-page .child-order")).ToContainTextAsync("C1");
    await page.GetByLabel("Rapporten zoeken").FillAsync("Schiphol CO");
    await Assertions.Expect(page.Locator(".reports-page tbody tr")).ToHaveCountAsync(2);
    await page.GetByLabel("Rapporten zoeken").FillAsync("");
    await page.GetByRole(AriaRole.Button, new() { Name = "Filter toevoegen voor Datum", Exact = true }).ClickAsync();
    await page.GetByLabel("Vergelijking", new() { Exact = true }).SelectOptionAsync(">");
    await page.GetByLabel("Waarde", new() { Exact = true }).FillAsync("2026-01-01");
    await page.GetByRole(AriaRole.Button, new() { Name = "Filter toevoegen", Exact = true }).ClickAsync();
    await Assertions.Expect(page.Locator(".reports-page .child-order")).ToHaveCountAsync(1);
    await page.GetByRole(AriaRole.Button, new() { Name = "Sorteren op Datum", Exact = true }).ClickAsync();
    await Assertions.Expect(page.Locator(".reports-page th").Nth(6)).ToHaveAttributeAsync("aria-sort", "ascending");
    while (await page.Locator(".reports-page .column-filter button").CountAsync() > 0)
    {
        var count = await page.Locator(".reports-page .column-filter button").CountAsync();
        await page.Locator(".reports-page .column-filter button").First.ClickAsync();
        await Assertions.Expect(page.Locator(".reports-page .column-filter button")).ToHaveCountAsync(count - 1);
    }
    await Assertions.Expect(page.Locator(".reports-page .child-order")).ToHaveCountAsync(0);
    await Assertions.Expect(page.Locator(".reports-page tbody tr")).ToHaveCountAsync(2);
    await page.GotoAsync(address + "/bb/algemeen");
    await Assertions.Expect(page.GetByText("Lars Lissenberg (LL) · llissenberg@kvt.nl", new() { Exact = true })).ToHaveCountAsync(1);
    await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "BB-toegang LL verwijderen", Exact = true })).ToHaveCountAsync(0);
    await page.GetByLabel("Medewerker voor BB-toegang", new() { Exact = true }).SelectOptionAsync("BO");
    await page.GetByRole(AriaRole.Button, new() { Name = "Toegang toevoegen", Exact = true }).ClickAsync();
    await page.GetByText("BB-toegang toegevoegd.", new() { Exact = true }).WaitForAsync();
    await page.ReloadAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "BB-toegang BO verwijderen", Exact = true }).ClickAsync();
    await page.GetByText("BB-toegang verwijderd.", new() { Exact = true }).WaitForAsync();
    await page.GetByText("Er zijn nog geen medewerkers toegevoegd.").WaitForAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Van hub wisselen", Exact = true })).ToHaveCountAsync(0);
    await page.GetByLabel("Medewerker toevoegen", new() { Exact = true }).SelectOptionAsync("AL");
    await page.GetByRole(AriaRole.Button, new() { Name = "Toevoegen", Exact = true }).ClickAsync();
    await page.GetByText("Medewerker toegevoegd.", new() { Exact = true }).WaitForAsync();
    await page.ReloadAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Van hub wisselen", Exact = true }).WaitForAsync();
    var beforeMenuLookup = BillingFixtureHandler.IdentityQueries;
    await page.GetByRole(AriaRole.Button, new() { Name = "Van hub wisselen", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Navigation, new() { Name = "Kies een hub" }).GetByRole(AriaRole.Link)).ToHaveCountAsync(4);
    if (BillingFixtureHandler.IdentityQueries != beforeMenuLookup) throw new Exception("Opening the hub switcher must not make new Mimir identity requests");
    await page.GetByRole(AriaRole.Button, new() { Name = "Van hub wisselen", Exact = true }).ClickAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Alice verwijderen", Exact = true }).ClickAsync();
    await page.GetByText("Toegang tot hubwisselaar verwijderd.").WaitForAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Van hub wisselen", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Van hub wisselen", Exact = true })).ToHaveCountAsync(0);
    await app.Services.GetRequiredService<AMHub.Services.HubManagement.BbAccessSettingsStore>().SetAsync("AL", false, "test-revoke");
    using (var client = new HttpClient { BaseAddress = new Uri(address) })
    {
        client.DefaultRequestHeaders.Add("X-Test-Email", "test@example.test");
        if ((await client.GetAsync("/bb-access-probe")).StatusCode != System.Net.HttpStatusCode.Forbidden)
            throw new Exception("Revoked BB users must be denied on the next HTTP request");
    }
    if (errors.Count > 0) throw new Exception(string.Join("; ", errors));
    Console.WriteLine("Finance UI checks passed: assignments, billing location search/edit/save, audit display, reload and contract note display.");
}
finally { await app.StopAsync(); }
