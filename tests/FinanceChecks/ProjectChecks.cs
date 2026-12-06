using System.Net;
using System.Text;
using System.Text.Json;
using AMHub.Configuration;
using AMHub.Services.BusinessCentral;
using AMHub.Services.Finance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

internal static class ProjectChecks
{
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    static object Order(string no, string? job, string code, string status, string? end = "2026-11-20", string? customer = "K001") =>
        new { No = no, Job_No = job, Task_Code = code, Status = status, End_Date = end, Bill_to_Customer_No = customer,
            Main_Entity = no.StartsWith("CANCEL") ? "L-CANCEL" : no == "RELATED-OPEN" ? "L2" : "L1", Main_Entity_Description = "Locatie " + no };

    public static async Task RunAsync()
    {
        var options = new Monitor(new FinanceOptions { ApiKey = "test", Company = "KVT", BaseUrl = "https://mimir.test/api/" });
        foreach (var corrective in new[] { false, true })
        {
            var task = corrective ? "CO" : "PD";
            var query = corrective ? "(Task_Code eq 'CO' or Task_Code eq 'ST') and Status eq 'Gecontroleerd'"
                : "Task_Code eq 'PD' and Status eq 'Gecontroleerd'";
            foreach (var scenario in new[] { "success", "empty", "missing-job", "related-failure", "missing-seed", "price-failure", "foreign", "cap" })
            {
                var calls = 0;
                using var http = new HttpClient(new Handler(async request =>
                {
                    calls++;
                    Check(request.Headers.Authorization?.Scheme == "Bearer", "Project requests need Bearer auth");
                    if (request.Method == HttpMethod.Get)
                        return Json(new { value = new[] { Order("RELATED-OPEN", "J'1", "ST", "Open", "2026-11-25", "K002"),
                            Order("CANCELED", "J'1", "OH", "Geannuleerd", "2026-12-31"),
                            Order("ZERO", "J2", task, "Gecontroleerd", null, null) } });
                    using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                    var root = json.RootElement;
                    Check(root.GetProperty("top").GetInt32() == 0, "Never cap project or price reads at 100");
                    var filter = root.GetProperty("filter").GetString()!;
                    if (calls == 1)
                    {
                        Check(root.GetProperty("table").GetString() == "LVS_MainWorkOrderCard" && filter == query, "Preserve tab selection");
                        Check(root.GetProperty("select").EnumerateArray().Any(field => field.GetString() == "Job_No"), "Request project key");
                        if (scenario == "empty") return Json(new { value = Array.Empty<object>() });
                        if (scenario == "missing-job") return Json(new { value = new[] { Order("EMPTY", "", task, "Gecontroleerd") } });
                        if (scenario == "cap") return Json(new { value = Enumerable.Range(0, 2000).Select(i => Order("W" + i, "J" + i, task, "Gecontroleerd")) });
                        return Json(new { value = new[] { Order("SEED", "J'1", task, "Gecontroleerd"),
                            Order("SEED2", "J'1", task, "Gecontroleerd"), Order("ZERO", "J2", task, "Gecontroleerd"),
                            Order("BAD", "J-BAD", "OH", "Gecontroleerd"), Order("CANCEL-SEED", "J-BAD", task, "Geannuleerd") } });
                    }
                    if (root.GetProperty("table").GetString() == "LVS_MainWorkOrderCard")
                    {
                        Check(root.GetProperty("select").EnumerateArray().Any(field => field.GetString() == "Main_Entity"), "Read locations of all related project workorders");
                        Check(filter == "Job_No eq 'J''1' or Job_No eq 'J2'", "Read all workorders for each unique job, with escaped keys and no status/task filter");
                        if (scenario == "related-failure") return new HttpResponseMessage(HttpStatusCode.GatewayTimeout);
                        return Json(new Dictionary<string, object> {
                            ["value"] = scenario == "missing-seed" ? new[] { Order("SEED2", "J'1", task, "Gecontroleerd") }
                                : new[] { Order("SEED", "J'1", task, "Gecontroleerd"), Order("SEED2", "J'1", task, "Gecontroleerd") },
                            ["@odata.nextLink"] = scenario == "foreign" ? "https://foreign.test/query.php" : "?related=2"
                        });
                    }
                    Check(root.GetProperty("table").GetString() == "LVS_JobPlanningLinesSub", "Project price endpoint");
                    Check(filter.Contains("'SEED'") && filter.Contains("'SEED2'") && filter.Contains("'RELATED-OPEN'")
                        && filter.Contains("'ZERO'") && !filter.Contains("CANCELED"), "Include unchecked related workorders, exclude canceled ones");
                    if (scenario == "price-failure") return new HttpResponseMessage(HttpStatusCode.GatewayTimeout);
                    return Json(new { value = Enumerable.Range(0, 105).Select(i => new { LVS_Work_Order_No = "SEED", Line_Type = "factureerbaar", Unit_Price = 0.1m })
                        .Concat(new[] { new { LVS_Work_Order_No = "RELATED-OPEN", Line_Type = "Budget en factureerbaar", Unit_Price = 12.5m } }) });
                }));
                var failed = false;
                try
                {
                    var result = corrective ? await new CorrectiveWorkOrderService(http, options).GetAsync() : await new TrialWorkOrderService(http, options).GetAsync();
                    if (scenario is "empty" or "missing-job") Check(result.Length == 0 && calls == 1, "No empty job grouping or unnecessary related/price calls");
                    else
                    {
                        Check(result.Length == 2 && result[0].JobNumber == "J'1" && result[0].Amount == 23m, "One row per project, sum every non-canceled workorder");
                        Check(result[0].LastMaintenanceDate == new DateOnly(2026, 11, 25), "Use latest non-canceled date, including unchecked workorders");
                        Check(result[0].BillToCustomerNumber == "K001, K002", "Deduplicate customer numbers without choosing arbitrary customer");
                        Check(result[0].TypeLabel == (corrective ? "Correctief, OH, Storing" : "OH, Proefdraaien, Storing"), "Unique workorder types across entire project");
                        Check(result[1].Amount == 0 && result[1].LastMaintenanceDate is null, "No price lines means zero; no date remains empty");
                        Check(result[0].Locations?.Select(location => location.Number).SequenceEqual(new[] { "L1", "L2" }) == true,
                            "Include non-canceled related workorder locations, including open workorders, once per project");
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException) { failed = true; }
                Check(failed == (scenario is not "success" and not "empty" and not "missing-job"), "Project scenario " + scenario);
            }
            // Persist the project shape in both independent workers, and retain it on errors.
            var fail = false;
            var count = 0;
            using var workerHttp = new HttpClient(new Handler(async request =>
            {
                Interlocked.Increment(ref count);
                await Task.Delay(40);
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                var root = json.RootElement;
                if (root.GetProperty("table").GetString() == "LVS_JobPlanningLinesSub")
                    return fail ? new HttpResponseMessage(HttpStatusCode.GatewayTimeout)
                        : Json(new { value = new[] { new { LVS_Work_Order_No = "W", Line_Type = "factureerbaar", Unit_Price = 12.34m } } });
                return Json(new { value = new[] { Order("W", "J1", task, "Gecontroleerd") } });
            }));
            var services = new ServiceCollection();
            services.AddTransient(_ => new TrialWorkOrderService(workerHttp, options));
            services.AddTransient(_ => new CorrectiveWorkOrderService(workerHttp, options));
            using var provider = services.BuildServiceProvider();
            var path = Path.Combine(Path.GetTempPath(), "project-checks-" + Guid.NewGuid().ToString("N"));
            var scopes = provider.GetRequiredService<IServiceScopeFactory>();
            var env = new EnvironmentStub(path);
            Microsoft.Extensions.Hosting.BackgroundService Worker() => corrective
                ? new CorrectiveWorkOrderOverview(scopes, env, options, TimeProvider.System, NullLogger<CorrectiveWorkOrderOverview>.Instance)
                : new TrialWorkOrderOverview(scopes, env, options, TimeProvider.System, NullLogger<TrialWorkOrderOverview>.Instance);
            TrialWorkOrderState State(Microsoft.Extensions.Hosting.BackgroundService worker) => worker is TrialWorkOrderOverview trial ? trial.State : ((CorrectiveWorkOrderOverview)worker).State;
            void Refresh(Microsoft.Extensions.Hosting.BackgroundService worker) { if (worker is TrialWorkOrderOverview trial) trial.RequestRefresh(); else ((CorrectiveWorkOrderOverview)worker).RequestRefresh(); }
            static async Task Until(Func<bool> condition)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (!condition()) await Task.Delay(10, deadline.Token);
            }
            using (var worker = Worker())
            {
                await worker.StartAsync(default);
                await Until(() => State(worker).Refreshing);
                for (var i = 0; i < 20; i++) Refresh(worker);
                await Until(() => State(worker).Snapshot is not null && !State(worker).Refreshing);
                Check(count == 3, "Coalesce refreshes across the entire project round");
                var saved = State(worker).Snapshot;
                fail = true;
                Refresh(worker);
                await Until(() => State(worker).Error is not null);
                Check(State(worker).Snapshot == saved, "Retain last complete project snapshot on price errors");
                await worker.StopAsync(default);
            }
            using (var worker = Worker())
            {
                await worker.StartAsync(default);
                await Until(() => State(worker).Error is not null);
                Check(State(worker).Snapshot?.Projects.Single().JobNumber == "J1" && State(worker).Snapshot?.Projects.Single().Amount == 12.34m,
                    "Restore grouped project snapshot on restart");
                Check(State(worker).Snapshot?.Projects.Single().Locations?.Single().Number == "L1", "Restore project service locations on restart");
                await worker.StopAsync(default);
            }
        }
        var link = Uri.UnescapeDataString(BusinessCentralRecordUrl.Build(88, "J1"));
        Check(link.Contains("page=88") && link.Contains("'No.' IS 'J1'"), "BC project link");
        Console.WriteLine("Project checks passed: PD/CO/ST selection, Job_No grouping, related orders, dates, types, prices, failures and persistence.");
    }
}
