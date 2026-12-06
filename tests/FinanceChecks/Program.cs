using System.Net;
using System.Text;
using System.Text.Json;
using AMHub.Configuration;
using AMHub.Services.Finance;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static HttpResponseMessage Json(object data) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(data), Encoding.UTF8, "application/json") };
static object Contract(string number) => new { Contract_No = number, Description = "Omschrijving " + number };
static object Order(string number, string contract, string status) => new { No = number, Contract_No = contract, Status = status, End_Date = "2026-11-20", Main_Entity = "L1", Main_Entity_Description = "Locatie één" };
var options = new Monitor(new FinanceOptions { ApiKey = "test", BaseUrl = "https://mimir.test/api/", Company = "KVT" });
var grouped = InvoiceableContractService.SelectReadyContracts([
    new() { ContractNumber = "A", Status = "Gecontroleerd" }, new() { ContractNumber = "A", Status = "Geannuleerd" },
    new() { ContractNumber = "B", Status = "Gecontroleerd" }, new() { ContractNumber = "B", Status = "OPEN" },
    new() { ContractNumber = "C", Status = null }, new() { ContractNumber = "D", Status = "Completed" },
    new() { ContractNumber = " ", Status = "Gecontroleerd" }]);
Check(grouped.SequenceEqual(new[] { "A" }), "All workorders must have allowed statuses");
var cancellationCases = InvoiceableContractService.SelectReadyContracts([
    new() { ContractNumber = "CANCELED-ONLY", Status = "Geannuleerd" },
    new() { ContractNumber = "CANCELED-ONLY", Status = "Geannuleerd" },
    new() { ContractNumber = "CHECKED-ONLY", Status = "Gecontroleerd" },
    new() { ContractNumber = "MIXED", Status = "Gecontroleerd" },
    new() { ContractNumber = "MIXED", Status = "Geannuleerd" }]);
Check(cancellationCases.SequenceEqual(new[] { "CHECKED-ONLY", "MIXED" }),
    "Fully canceled contracts must be excluded; checked and mixed contracts remain eligible");
var dates = InvoiceableContractService.SelectReadyContractDetails([
    new() { ContractNumber = "A", Status = "Gecontroleerd", EndDate = new(2026, 11, 1) },
    new() { ContractNumber = "A", Status = "Gecontroleerd", EndDate = new(2026, 11, 20) },
    new() { ContractNumber = "A", Status = "Geannuleerd", EndDate = new(2026, 12, 31) },
    new() { ContractNumber = "A", Status = "Gecontroleerd", EndDate = null },
    new() { ContractNumber = "B", Status = "Gecontroleerd", EndDate = DateOnly.MinValue },
    new() { ContractNumber = "B", Status = "Geannuleerd", EndDate = new(2026, 12, 31) }]);
Check(dates[0].LastMaintenanceDate == new DateOnly(2026, 11, 20), "Use latest non-canceled End_Date");
Check(dates[1].LastMaintenanceDate is null, "Missing or BC zero dates must remain empty");
var excludingPd = InvoiceableContractService.SelectReadyContractDetails([
    new() { ContractNumber = "A", TaskCode = "OH", Status = "Gecontroleerd", EndDate = new(2026, 11, 20), LocationNumber = "L1", LocationName = "Locatie één" },
    new() { ContractNumber = "A", TaskCode = "OH", Status = "Gecontroleerd", LocationNumber = "L1", LocationName = "Locatie één" },
    new() { ContractNumber = "A", TaskCode = "PD", Status = "Open", EndDate = new(2026, 12, 31), LocationNumber = "L-PD", LocationName = "Uitgesloten PD" },
    new() { ContractNumber = "A", TaskCode = "OH", Status = "Geannuleerd", LocationNumber = "L-CANCEL", LocationName = "Uitgesloten geannuleerd" },
    new() { ContractNumber = "PD-ONLY", TaskCode = "PD", Status = "Gecontroleerd" },
    new() { ContractNumber = "BLOCKED", TaskCode = "OH", Status = "Open" },
    new() { ContractNumber = "BLOCKED", TaskCode = "PD", Status = "Gecontroleerd" },
    new() { ContractNumber = "CANCELED", TaskCode = "OH", Status = "Geannuleerd" },
    new() { ContractNumber = "CANCELED", TaskCode = "PD", Status = "Gecontroleerd" }]);
Check(excludingPd.Count == 1 && excludingPd[0].Number == "A" && excludingPd[0].LastMaintenanceDate == new DateOnly(2026, 11, 20),
    "PD must not block readiness, supply a checked workorder, or affect maintenance dates");
Check(excludingPd[0].Locations is { Length: 1 } && excludingPd[0].Locations![0].Number == "L1",
    "Use workorder Main_Entity, deduplicate locations, and exclude PD/canceled locations from contracts");
var pdPriceHandler = new Handler(async request =>
{
    using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
    var root = body.RootElement;
    if (root.GetProperty("table").GetString() == "Onderhoudscontract") return Json(new { value = new[] { Contract("A"), Contract("PD-ONLY") } });
    if (root.GetProperty("table").GetString() == "AppWerkorders")
    {
        Check(root.GetProperty("select").EnumerateArray().Any(field => field.GetString() == "Task_Code"), "Request Task_Code from Mimir");
        return Json(new { value = new[] {
            new { No = "OH1", Contract_No = "A", Task_Code = "OH", Status = "Gecontroleerd", End_Date = "2026-11-20" },
            new { No = "PD1", Contract_No = "A", Task_Code = "PD", Status = "Open", End_Date = "2026-12-31" },
            new { No = "PD2", Contract_No = "PD-ONLY", Task_Code = "PD", Status = "Gecontroleerd", End_Date = "2026-12-31" }
        } });
    }
    var filter = root.GetProperty("filter").GetString()!;
    Check(filter.Contains("'OH1'") && !filter.Contains("'PD1'") && !filter.Contains("'PD2'"), "Do not even request PD prices in Contract tab");
    return Json(new { value = new[] { new { LVS_Work_Order_No = "OH1", Line_Type = "factureerbaar", Unit_Price = 12.34m } } });
});
var withoutPdPrices = await new InvoiceableContractService(new HttpClient(pdPriceHandler), options).GetAsync();
Check(withoutPdPrices.Count == 1 && withoutPdPrices[0].Number == "A" && withoutPdPrices[0].Amount == 12.34m,
    "Ignore PD throughout the contract fetch and total price calculation");

var names = Enumerable.Range(0, 81).Select(i => $"C{i:000}").Append("C'quote").ToArray();
var batches = new List<string[]>();
var priceBatches = 0;
var handler = new Handler(async request =>
{
    Check(request.Method == HttpMethod.Post && request.Headers.Authorization?.Scheme == "Bearer", "POST/Bearer required");
    using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
    var root = body.RootElement;
    Check(root.GetProperty("top").GetInt32() == 0 && root.GetProperty("max_age").GetInt32() == 300, "No total cap, 5 minute cache");
    Check(root.GetProperty("route").GetString() == "odata", "OData route required");
    if (root.GetProperty("table").GetString() == "Onderhoudscontract")
    {
        Check(root.GetProperty("select").EnumerateArray().Any(field => field.GetString() == "Description"), "Request contract Description");
        return Json(new { value = names.Reverse().Select(Contract) });
    }
    if (root.GetProperty("table").GetString() == "LVS_JobPlanningLinesSub")
    {
        priceBatches++;
        var priceFilter = root.GetProperty("filter").GetString()!;
        Check(!priceFilter.Contains("C001-WO"), "Do not request prices of unready contracts");
        var requested = names.Count(name => priceFilter.Contains($"LVS_Work_Order_No eq '{name.Replace("'", "''")}-WO'"));
        Check(requested is > 0 and <= 40, "Batch planning line requests by at most 40 workorders");
        return Json(new { value = Array.Empty<object>() });
    }
    Check(root.GetProperty("table").GetString() == "AppWerkorders", "Use list webservice");
    Check(root.GetProperty("select").EnumerateArray().Any(field => field.GetString() == "End_Date"), "Request End_Date");
    Check(root.GetProperty("select").EnumerateArray().Any(field => field.GetString() == "Main_Entity"), "Request workorder service location");
    var filter = root.GetProperty("filter").GetString()!;
    Check(!filter.Contains("Status") && !filter.Contains(" ne "), "No broad or status filter");
    var chunk = names.Where(name => filter.Contains($"Contract_No eq '{name.Replace("'", "''")}'")).ToArray();
    batches.Add(chunk);
    Check(chunk.Length is > 0 and <= 40, "40 contracts per batch");
    return Json(new { value = chunk.Select((name, i) => Order(name + "-WO", name, name == "C001" ? "OPEN" : "Gecontroleerd")) });
});
var result = await new InvoiceableContractService(new HttpClient(handler), options).GetAsync();
Check(batches.Count == 3 && batches.Sum(batch => batch.Length) == names.Length && result.Count == 81 && !result.Any(contract => contract.Number == "C001"), "Batching/escaping/readiness failed");
Check(result.All(contract => contract.LastMaintenanceDate == new DateOnly(2026, 11, 20)), "End_Date JSON mapping failed");
Check(result.All(contract => contract.Amount == 0), "No matching planning lines must mean zero amount");
Check(result.All(contract => contract.Locations?.Single().Number == "L1"), "Carry workorder location metadata into contract result");
Check(result.All(contract => contract.Description == "Omschrijving " + contract.Number), "Description must match by Contract_No regardless of input order");
Check(priceBatches == 3, "81 eligible workorders require three price batches");

foreach (var scenario in new[] { "sum", "failure", "missing-price", "unexpected-order", "unexpected-type" })
{
    var lineCalls = 0;
    var priceHandler = new Handler(async request =>
    {
        if (request.Method == HttpMethod.Get)
        {
            lineCalls++;
            if (scenario == "failure") return new HttpResponseMessage(HttpStatusCode.GatewayTimeout);
            return Json(new { value = new object[] {
                new { LVS_Work_Order_No = "W2", Line_Type = "factureerbaar", Unit_Price = -2.50m },
                new { LVS_Work_Order_No = "W3", Line_Type = "Factureerbaar", Unit_Price = "0.20" }
            } });
        }
        using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        var root = doc.RootElement;
        switch (root.GetProperty("table").GetString())
        {
            case "Onderhoudscontract": return Json(new { value = new[] { Contract("A"), Contract("B"), Contract("NOT-READY"), Contract("CANCELED") } });
            case "AppWerkorders": return Json(new { value = new[] {
                Order("W1", "A", "Gecontroleerd"), Order("W2", "A", "Gecontroleerd"), Order("W-CANCEL", "A", "Geannuleerd"),
                Order("W3", "B", "Gecontroleerd"), Order("W-OPEN", "NOT-READY", "OPEN"), Order("W-ALL-CANCEL", "CANCELED", "Geannuleerd")
            } });
        }
        Check(root.GetProperty("table").GetString() == "LVS_JobPlanningLinesSub", "Price table required");
        var filter = root.GetProperty("filter").GetString()!;
        Check(filter.Contains("LVS_Work_Order_No eq 'W1'") && filter.Contains("LVS_Work_Order_No eq 'W2'")
            && filter.Contains("LVS_Work_Order_No eq 'W3'"), "Fetch all non-canceled workorders of ready contracts");
        Check(!filter.Contains("W-CANCEL") && !filter.Contains("W-ALL-CANCEL") && !filter.Contains("W-OPEN"),
            "Do not even request prices for canceled or unready workorders");
        Check(filter.Contains("and (Line_Type eq 'Budget en factureerbaar' or Line_Type eq 'factureerbaar')"), "Line type filter must be grouped");
        Check(root.GetProperty("top").GetInt32() == 0, "Do not limit price lines to 100");
        lineCalls++;
        if (scenario == "missing-price") return Json(new { value = new[] { new { LVS_Work_Order_No = "W1", Line_Type = "factureerbaar" } } });
        if (scenario == "unexpected-order") return Json(new { value = new[] { new { LVS_Work_Order_No = "W-CANCEL", Line_Type = "factureerbaar", Unit_Price = 100 } } });
        if (scenario == "unexpected-type") return Json(new { value = new[] { new { LVS_Work_Order_No = "W1", Line_Type = "Budget", Unit_Price = 100 } } });
        // Identical prices on different lines are legitimate; count every row, even beyond 100.
        return Json(new Dictionary<string, object> {
            ["value"] = Enumerable.Range(0, 105).Select(i => new { LVS_Work_Order_No = "W1", Line_Type = "factureerbaar", Unit_Price = 0.10m, Quantity = 99 }),
            ["@odata.nextLink"] = "?pricepage=2"
        });
    });
    var failed = false;
    try
    {
        var priced = await new InvoiceableContractService(new HttpClient(priceHandler), options).GetAsync();
        Check(priced.Count == 2 && priced[0].Number == "A" && priced[0].Amount == 8m
            && priced[1].Number == "B" && priced[1].Amount == 0.20m, "Sum unit prices by contract using decimal; do not multiply quantity");
        Check(lineCalls == 2, "Price continuation must be fetched");
    }
    catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { failed = true; }
    Check(failed == (scenario != "sum"), $"Price scenario {scenario} failed");
}

foreach (var scenario in new[] { "next", "meta", "failure", "foreign", "cycle", "missing", "error", "cap" })
{
    var calls = 0;
    var pageHandler = new Handler(async request =>
    {
        calls++;
        if (calls == 1) return Json(new { value = new[] { Contract("A") } });
        if (calls == 2)
        {
            if (scenario == "missing") return Json(new { });
            if (scenario == "error") return Json(new { error = "no data" });
            if (scenario == "cap") return Json(new { value = Enumerable.Range(0, 2000).Select(i => Order($"W{i}", "A", "Gecontroleerd")) });
            if (scenario == "meta") return Json(new { value = new[] { Order("W1", "A", "Gecontroleerd") }, meta = new { next = "?page=2" } });
            return Json(new Dictionary<string, object> { ["value"] = new[] { Order("W1", "A", "Gecontroleerd") },
                ["@odata.nextLink"] = scenario == "foreign" ? "https://foreign.test/api/query.php" : "?page=2" });
        }
        Check(request.Method == HttpMethod.Get, "Continuation uses GET");
        if (scenario == "failure") return new HttpResponseMessage(HttpStatusCode.GatewayTimeout);
        if (scenario == "cycle") return Json(new Dictionary<string, object> { ["value"] = new[] { Order("W2", "A", "Gecontroleerd") }, ["@odata.nextLink"] = "?page=2" });
        await Task.Yield();
        return Json(new { value = new[] { Order("W2", "A", "OPEN") } });
    });
    var failed = false;
    try
    {
        var rows = await new InvoiceableContractService(new HttpClient(pageHandler), options).GetAsync();
        Check(rows.Count == 0, "Later page must disqualify contract");
    }
    catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException) { failed = true; }
    Check(failed == (scenario is not "next" and not "meta"), $"Scenario {scenario} failed");
    if (scenario == "foreign") Check(calls == 2, "Do not forward key to foreign nextLink");
}

// Exercise the actual hosted worker: requests coalesce, last good data persists,
// and a restart reads it even when the upstream API is unavailable.
var temporaryRoot = Path.Combine(Path.GetTempPath(), "finance-checks-" + Guid.NewGuid().ToString("N"));
var fail = false;
var workerCalls = 0;
var workerHandler = new Handler(async request =>
{
    Interlocked.Increment(ref workerCalls);
    await Task.Delay(50);
    using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
    if (doc.RootElement.GetProperty("table").GetString() == "LVS_JobPlanningLinesSub")
        return fail ? new HttpResponseMessage(HttpStatusCode.GatewayTimeout)
            : Json(new { value = new[] { new { LVS_Work_Order_No = "W", Line_Type = "factureerbaar", Unit_Price = 12.34m } } });
    return doc.RootElement.GetProperty("table").GetString() == "Onderhoudscontract"
        ? Json(new { value = new[] { Contract("A") } }) : Json(new { value = new[] { Order("W", "A", "Gecontroleerd") } });
});
var services = new ServiceCollection();
services.AddSingleton<IOptionsMonitor<FinanceOptions>>(options);
services.AddTransient(_ => new InvoiceableContractService(new HttpClient(workerHandler, false), options));
using var provider = services.BuildServiceProvider();
FinanceContractOverview Worker() => new(provider.GetRequiredService<IServiceScopeFactory>(), new EnvironmentStub(temporaryRoot), options, TimeProvider.System, NullLogger<FinanceContractOverview>.Instance);
static async Task Until(Func<bool> condition)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    while (!condition()) await Task.Delay(10, timeout.Token);
}
using (var worker = Worker())
{
    await worker.StartAsync(default);
    await Until(() => worker.State.Refreshing);
    for (var i = 0; i < 20; i++) worker.RequestRefresh();
    await Until(() => worker.State.Snapshot is not null && !worker.State.Refreshing);
    Check(workerCalls == 3, "Concurrent refresh requests should share one fetch");
    var saved = worker.State.Snapshot;
    fail = true;
    worker.RequestRefresh();
    await Until(() => worker.State.Error is not null);
    Check(worker.State.Snapshot == saved, "Failure must preserve last good overview");
    await worker.StopAsync(default);
}
using (var worker = Worker())
{
    await worker.StartAsync(default);
    await Until(() => worker.State.Error is not null);
    Check(worker.State.Snapshot?.Contracts.SequenceEqual(new[] { "A" }) == true, "Restart must restore saved overview");
    Check(worker.State.Snapshot?.LastMaintenanceDates?["A"] == new DateOnly(2026, 11, 20), "Restart must restore maintenance dates");
    Check(worker.State.Snapshot?.Amounts?["A"] == 12.34m, "Restart must restore contract amounts after a price fetch failure");
    Check(worker.State.Snapshot?.Descriptions?["A"] == "Omschrijving A", "Restart must restore descriptions");
    Check(worker.State.Snapshot?.Locations?["A"].Single().Number == "L1", "Persist workorder location metadata with contract snapshot");
    await worker.StopAsync(default);
}
// The temporary artifact contains only synthetic data and can be inspected after the check.
await ProjectChecks.RunAsync();
await TableChecks.RunAsync();
await InstallmentChecks.RunAsync();
await AssignmentChecks.RunAsync();
await BillingChecks.RunAsync();
await BbAccessChecks.RunAsync();
Console.WriteLine("Finance checks passed: statuses, batches, pagination, truncation, shared refresh, failure retention and restart persistence.");

sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
}
sealed class Monitor(FinanceOptions value) : IOptionsMonitor<FinanceOptions>
{
    public FinanceOptions CurrentValue => value;
    public FinanceOptions Get(string? name) => value;
    public IDisposable? OnChange(Action<FinanceOptions, string?> listener) => null;
}
sealed class EnvironmentStub(string path) : IWebHostEnvironment
{
    public string ContentRootPath { get; set; } = path;
    public string WebRootPath { get; set; } = path;
    public string ApplicationName { get; set; } = "FinanceChecks";
    public string EnvironmentName { get; set; } = "Testing";
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
}
