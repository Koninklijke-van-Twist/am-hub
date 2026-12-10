using System.Net;
using System.Text;
using System.Text.Json;
using AMHub.Configuration;
using AMHub.Services.ServiceCoordination;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static class OverviewChecks
{
    public static async Task RunAsync()
    {
        static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        var env = new CoordinatorSettingsFixture.TestEnvironment();
        var options = CoordinatorSettingsFixture.MimirOptions;
        using var handler = new Source();
        using var http = new HttpClient(handler);
        var services = new ServiceCollection();
        services.AddSingleton(http);
        services.AddSingleton<AuthenticationStateProvider, NoUser>();
        services.AddSingleton(options);
        services.AddSingleton(Options.Create(new BusinessCentralOptions { BaseUrl = "https://bc.test/ODataV4/", Company = "Test" }));
        services.AddSingleton(CoordinatorSettingsFixture.Create(false));
        services.AddScoped<CoordinatorReportService>();
        using var provider = services.BuildServiceProvider();
        CoordinatorReportOverview Worker() => new(provider.GetRequiredService<IServiceScopeFactory>(), env, options,
            TimeProvider.System, NullLogger<CoordinatorReportOverview>.Instance);
        async Task<CoordinatorReportState> Wait(CoordinatorReportOverview worker, string code, Func<CoordinatorReportState, bool> condition)
        {
            for (var i = 0; i < 500; i++)
            {
                var state = await worker.GetStateAsync(code);
                if (condition(state)) return state;
                await Task.Delay(10);
            }
            throw new Exception("SC overview did not finish");
        }
        using (var worker = Worker())
        {
            await worker.StartAsync(default);
            var first = await worker.GetStateAsync("A");
            Check(first.Snapshot is null && first.Refreshing, "First read queues work without waiting for Mimir");
            await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => worker.GetStateAsync("A", true)));
            Check(handler.Selections == 1, "Concurrent visitors share one background refresh");
            handler.Release.TrySetResult();
            var a = await Wait(worker, "A", state => state.Snapshot is not null && !state.Refreshing);
            Check(a.Snapshot!.Orders.Single().Number == "A-1", "Only a complete fetched overview is published");
            Check(a.Snapshot.Orders.Single().ReportStatus == "Goedgekeurd" && a.Snapshot.Orders.Single().PurchaseOrderStatus == "Besteld", "Additional workorder status fields must be fetched and published");
            await worker.GetStateAsync("B");
            var b = await Wait(worker, "B", state => state.Snapshot is not null && !state.Refreshing);
            Check(b.Snapshot!.Orders.Single().Number == "B-1" && a.Snapshot.Code == "A", "Snapshots are isolated by coordinator");
            await worker.StopAsync(default);
        }
        using (var restored = Worker())
        {
            await restored.StartAsync(default);
            var before = handler.Selections;
            var saved = await restored.GetStateAsync("A");
            Check(saved.Snapshot?.Orders.Single().Number == "A-1" && handler.Selections == before,
                "A fresh persisted snapshot is available after restart without waiting for the source");
            Check(saved.Snapshot!.Orders.Single().ReportStatus == "Goedgekeurd" && saved.Snapshot.Orders.Single().PurchaseOrderStatus == "Besteld", "Additional statuses survive snapshot persistence");
            handler.Fail = true;
            var refreshing = await restored.GetStateAsync("A", true);
            Check(refreshing.Snapshot is not null && refreshing.Refreshing, "Refresh preserves visible rows");
            var failed = await Wait(restored, "A", state => state.Error is not null && !state.Refreshing);
            Check(failed.Snapshot?.Orders.Single().Number == "A-1", "Failure retains the last complete snapshot");
            await restored.StopAsync(default);
        }
        Console.WriteLine("SC overview checks passed: nonblocking reads, shared refresh, coordinator isolation, persistence and failure retention.");
    }
    private sealed class NoUser : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => throw new Exception("Background list refresh must not access a request user");
    }
    private sealed class Source : HttpMessageHandler
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Selections;
        public bool Fail;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var root = json.RootElement;
            var fields = root.GetProperty("select").EnumerateArray().Select(field => field.GetString()).ToArray();
            if (!fields.Contains("KVT_Report_Status") || !fields.Contains("KVT_Status_Purchase_Order")) throw new Exception("Both additional status fields must be selected for all workorder queries");
            var filter = root.GetProperty("filter").GetString()!;
            if (filter.StartsWith("Parent_Work_Order_No")) return Reply(new { value = Array.Empty<object>() });
            Interlocked.Increment(ref Selections);
            Started.TrySetResult();
            await Release.Task.WaitAsync(token);
            if (Fail) return new(HttpStatusCode.ServiceUnavailable);
            var code = filter.Contains("eq 'A'") ? "A" : "B";
            return Reply(new { value = new[] { new { No = code + "-1", Status = "Uitgevoerd", KVT_Service_Coordinator = code, KVT_Report_Status = "Goedgekeurd", KVT_Status_Purchase_Order = "Besteld" } } });
        }
        private static HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK)
            { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    }
}
