using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AMHub.Configuration;
using Microsoft.Extensions.Options;

namespace AMHub.Services.Finance;

public sealed record TrialWorkOrderSnapshot(string Scope, DateTimeOffset FetchedAt, InvoiceableProject[] Projects);
public sealed record TrialWorkOrderState(TrialWorkOrderSnapshot? Snapshot, bool Refreshing, string? Error);

// Independent from the contract worker so failures and long reads do not block this tab.
public sealed class TrialWorkOrderOverview(IServiceScopeFactory scopes, IWebHostEnvironment environment,
    IOptionsMonitor<FinanceOptions> options, TimeProvider clock, ILogger<TrialWorkOrderOverview> logger) : BackgroundService
{
    private readonly SemaphoreSlim wake = new(0, 1);
    private TrialWorkOrderState state = new(null, false, null);
    private string Scope => options.CurrentValue.BaseUrl.TrimEnd('/') + "|" + options.CurrentValue.Company;
    private string CachePath => Path.Combine(environment.ContentRootPath, "App_Data", "finance-trial-projects-" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Scope)))[..20] + ".json");
    public TrialWorkOrderState State
    {
        get
        {
            var current = Volatile.Read(ref state);
            return current.Snapshot is { } snapshot && snapshot.Scope != Scope ? current with { Snapshot = null } : current;
        }
    }

    public void RequestRefresh()
    {
        if (State.Refreshing) return;
        try { wake.Release(); } catch (SemaphoreFullException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            if (File.Exists(CachePath))
            {
                var saved = JsonSerializer.Deserialize<TrialWorkOrderSnapshot>(await File.ReadAllTextAsync(CachePath, stoppingToken));
                if (saved is not null && saved.Scope == Scope && saved.Projects is not null && saved.FetchedAt <= clock.GetUtcNow())
                    Volatile.Write(ref state, new(saved, false, null));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        { logger.LogWarning("Het opgeslagen proefdraaioverzicht kon niet worden geladen ({ErrorType}).", ex.GetType().Name); }

        while (!stoppingToken.IsCancellationRequested)
        {
            await RefreshAsync(stoppingToken);
            try { await wake.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(options.CurrentValue.RefreshIntervalSeconds, 60, 86400)), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    private async Task RefreshAsync(CancellationToken token)
    {
        var previous = State.Snapshot;
        Volatile.Write(ref state, new(previous, true, null));
        try
        {
            var scopeKey = Scope;
            var path = CachePath;
            using var scope = scopes.CreateScope();
            var orders = await scope.ServiceProvider.GetRequiredService<TrialWorkOrderService>().GetAsync(token);
            if (scopeKey != Scope) throw new InvalidOperationException("De Mímir-configuratie is gewijzigd.");
            var snapshot = new TrialWorkOrderSnapshot(scopeKey, clock.GetUtcNow(), orders);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(snapshot), token);
            File.Move(temporary, path, overwrite: true);
            Volatile.Write(ref state, new(snapshot, false, null));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogWarning("Proefdraaien verversen mislukt ({ErrorType}).", ex.GetType().Name);
            var message = string.IsNullOrWhiteSpace(options.CurrentValue.ApiKey)
                ? "De Mímir-API-sleutel is nog niet ingesteld. Vul Mimir:ApiKey in de lokale configuratie in."
                : previous is null ? "De werkorders voor proefdraaien konden niet volledig worden opgehaald. Probeer het opnieuw."
                : "Proefdraaien kon niet volledig worden vernieuwd. Het vorige overzicht blijft staan; de gegevens kunnen verouderd zijn.";
            Volatile.Write(ref state, new(previous, false, message));
        }
    }
}
