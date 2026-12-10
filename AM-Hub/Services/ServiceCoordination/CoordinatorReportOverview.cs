using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AMHub.Configuration;
using Microsoft.Extensions.Options;

namespace AMHub.Services.ServiceCoordination;

public sealed record CoordinatorReportSnapshot(string Scope, string Code, DateTimeOffset FetchedAt, ReportWorkOrder[] Orders);
public sealed record CoordinatorReportState(CoordinatorReportSnapshot? Snapshot, bool Refreshing, string? Error);

// Only the list is cached. Callers must resolve the authorized coordinator before requesting it.
public sealed class CoordinatorReportOverview(IServiceScopeFactory scopes, IWebHostEnvironment environment,
    IOptions<FinanceOptions> options, TimeProvider clock, ILogger<CoordinatorReportOverview> logger) : BackgroundService
{
    private sealed class Entry(string code)
    {
        public string Code { get; } = code;
        public readonly SemaphoreSlim LoadGate = new(1, 1);
        public bool Loaded;
        public int Queued;
        public CoordinatorReportState State = new(null, false, null);
    }
    private readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<Entry> pending = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private string Scope => options.Value.BaseUrl.TrimEnd('/') + "|" + options.Value.Company;
    private TimeSpan Interval => TimeSpan.FromSeconds(Math.Clamp(options.Value.RefreshIntervalSeconds, 60, 86400));
    private string PathFor(string code) => Path.Combine(environment.ContentRootPath, "App_Data", "sc-reports-" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Scope + "|" + code)))[..20] + ".json");

    public async Task<CoordinatorReportState> GetStateAsync(string code, bool refresh = false, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        code = code.Trim().ToUpperInvariant();
        var entry = entries.GetOrAdd(code, key => new Entry(key));
        await entry.LoadGate.WaitAsync(token);
        try
        {
            if (!entry.Loaded)
            {
                try
                {
                    var path = PathFor(code);
                    if (File.Exists(path))
                    {
                        var saved = JsonSerializer.Deserialize<CoordinatorReportSnapshot>(await File.ReadAllTextAsync(path, token));
                        if (saved is not null && saved.Scope == Scope && saved.Code == code && saved.Orders is not null
                            && saved.FetchedAt <= clock.GetUtcNow()) entry.State = new(saved, false, null);
                    }
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                { logger.LogWarning("Opgeslagen SC-overzicht laden mislukt ({ErrorType}).", ex.GetType().Name); }
                entry.Loaded = true;
            }
        }
        finally { entry.LoadGate.Release(); }
        var current = Volatile.Read(ref entry.State);
        if (refresh || current.Snapshot is null && current.Error is null
            || current.Snapshot is { } snapshot && clock.GetUtcNow() - snapshot.FetchedAt >= Interval && current.Error is null)
            Queue(entry);
        return Volatile.Read(ref entry.State);
    }

    private void Queue(Entry entry)
    {
        if (Interlocked.CompareExchange(ref entry.Queued, 1, 0) != 0) return;
        var state = Volatile.Read(ref entry.State);
        Volatile.Write(ref entry.State, state with { Refreshing = true, Error = null });
        pending.Enqueue(entry);
        try { wake.Release(); } catch (SemaphoreFullException) { }
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var work = new List<Entry>();
                while (pending.TryDequeue(out var entry)) work.Add(entry);
                if (work.Count > 0)
                {
                    await Parallel.ForEachAsync(work, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = stoppingToken },
                        async (entry, token) => await RefreshAsync(entry, token));
                    continue;
                }
                if (!await wake.WaitAsync(Interval, stoppingToken))
                    foreach (var entry in entries.Values) Queue(entry);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
    private async Task RefreshAsync(Entry entry, CancellationToken token)
    {
        var previous = Volatile.Read(ref entry.State).Snapshot;
        try
        {
            using var scope = scopes.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<CoordinatorReportService>();
            var orders = await service.FetchForCoordinatorAsync(entry.Code, token);
            var snapshot = new CoordinatorReportSnapshot(Scope, entry.Code, clock.GetUtcNow(), orders.ToArray());
            var path = PathFor(entry.Code);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(snapshot), token);
                File.Move(temporary, path, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            Volatile.Write(ref entry.State, new(snapshot, false, null));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { Volatile.Write(ref entry.State, new(previous, false, null)); }
        catch (Exception ex)
        {
            logger.LogWarning("SC-overzicht vernieuwen mislukt ({ErrorType}).", ex.GetType().Name);
            Volatile.Write(ref entry.State, new(previous, false, previous is null
                ? "Het rapportenoverzicht kon niet volledig worden opgehaald. Probeer opnieuw via Vernieuwen."
                : "Vernieuwen is mislukt. Het laatst volledig opgehaalde overzicht blijft staan en kan verouderd zijn."));
        }
        finally { Interlocked.Exchange(ref entry.Queued, 0); }
    }
}
