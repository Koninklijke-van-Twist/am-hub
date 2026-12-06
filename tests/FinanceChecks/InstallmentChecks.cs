using System.Net;
using System.Text;
using System.Text.Json;
using AMHub.Configuration;
using AMHub.Services.Finance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

internal static class InstallmentChecks
{
    private static int nextLine;
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    static object Line(string? posted = "", string? date = "2026-12-01") => new
        { Description = "Termijn", Bill_to_Customer_No = "K001", Bill_to_Name = "Testklant", Planned_Invoice_Date = date, Posted_Invoice_No = posted, Invoice_Amount = 1234.56m,
            Contract_Type = "Onderhoud", Contract_No = "CT1", Contract_Line_No = 0, Line_No = Interlocked.Increment(ref nextLine) };

    public static async Task RunAsync()
    {
        var options = new Monitor(new FinanceOptions { ApiKey = "test", Company = "KVT", BaseUrl = "https://mimir.test/api/" });
        foreach (var scenario in new[] { "success", "empty", "failure", "foreign", "missing-invoice", "cap" })
        {
            var count = 0;
            using var http = new HttpClient(new Handler(async request =>
            {
                count++;
                Check(request.Headers.Authorization?.Scheme == "Bearer", "Installments require Bearer auth");
                if (count == 1)
                {
                    using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                    var root = json.RootElement;
                    Check(root.GetProperty("table").GetString() == "ContractPlanningsregels"
                        && root.GetProperty("filter").GetString() == "Posted_Invoice_No eq ''", "Use requested table and unposted filter only");
                    Check(root.GetProperty("top").GetInt32() == 0, "Read all installments");
                    Check(root.GetProperty("select").EnumerateArray().Select(field => field.GetString()).SequenceEqual(new[] {
                        "Description", "Bill_to_Customer_No", "Bill_to_Name", "Planned_Invoice_Date", "Posted_Invoice_No", "Invoice_Amount",
                        "Contract_Type", "Contract_No", "Contract_Line_No", "Line_No" }), "Read required fields and actual unique keys");
                    if (scenario == "empty") return Json(new { value = Array.Empty<object>() });
                    if (scenario == "missing-invoice") return Json(new { value = new[] { Line(null) } });
                    if (scenario == "cap") return Json(new { value = Enumerable.Range(0, 2000).Select(_ => Line()) });
                    return Json(new Dictionary<string, object> { ["value"] = new[] { Line(), Line(), Line("INVOICE1") },
                        ["@odata.nextLink"] = scenario == "foreign" ? "https://foreign.test/query.php" : "?next=2" });
                }
                return scenario == "failure" ? new HttpResponseMessage(HttpStatusCode.GatewayTimeout)
                    : Json(new { value = new[] { Line("", null) } });
            }));
            var failed = false;
            try
            {
                var rows = await new InstallmentService(http, options).GetAsync();
                if (scenario == "empty") Check(rows.Length == 0, "Empty installments");
                else Check(rows.Length == 3 && rows[0].Description == "Termijn" && rows[1].CustomerNumber == "K001"
                    && rows[0].CustomerName == "Testklant" && rows[0].PlannedInvoiceDate == new DateOnly(2026, 12, 1)
                    && rows[2].PlannedInvoiceDate is null && rows[0].InvoiceAmount == 1234.56m, "Keep identical lines, exclude posted rows and map date/customer/amount fields");
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException) { failed = true; }
            Check(failed == (scenario is not "success" and not "empty"), "Installment scenario " + scenario);
            if (scenario == "foreign") Check(count == 1, "Do not send key to a foreign continuation");
        }
        var fail = false;
        var calls = 0;
        using var handler = new Handler(async request =>
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(50);
            return fail ? new HttpResponseMessage(HttpStatusCode.GatewayTimeout) : Json(new { value = new[] { Line() } });
        });
        var services = new ServiceCollection();
        services.AddTransient(_ => new InstallmentService(new HttpClient(handler, false), options));
        using var provider = services.BuildServiceProvider();
        var path = Path.Combine(Path.GetTempPath(), "installment-checks-" + Guid.NewGuid().ToString("N"));
        InstallmentOverview Worker() => new(provider.GetRequiredService<IServiceScopeFactory>(), new EnvironmentStub(path), options,
            TimeProvider.System, NullLogger<InstallmentOverview>.Instance);
        static async Task Until(Func<bool> condition)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!condition()) await Task.Delay(10, deadline.Token);
        }
        using (var worker = Worker())
        {
            await worker.StartAsync(default);
            await Until(() => worker.State.Refreshing);
            for (var i = 0; i < 20; i++) worker.RequestRefresh();
            await Until(() => worker.State.Snapshot is not null && !worker.State.Refreshing);
            Check(calls == 1, "Installment refresh requests must coalesce");
            var saved = worker.State.Snapshot;
            fail = true;
            worker.RequestRefresh();
            await Until(() => worker.State.Error is not null);
            Check(worker.State.Snapshot == saved, "Failed installment fetch must preserve previous snapshot");
            await worker.StopAsync(default);
        }
        using (var worker = Worker())
        {
            await worker.StartAsync(default);
            await Until(() => worker.State.Error is not null);
            Check(worker.State.Snapshot?.Lines.Single().CustomerName == "Testklant", "Restore installment snapshot on restart");
            Check(worker.State.Snapshot?.Lines.Single().InvoiceAmount == 1234.56m, "Restore invoice amount on restart");
            await worker.StopAsync(default);
        }
        Console.WriteLine("Installment checks passed: query, fields, duplicates, pagination, completeness, shared refresh and persistence.");
    }
}
