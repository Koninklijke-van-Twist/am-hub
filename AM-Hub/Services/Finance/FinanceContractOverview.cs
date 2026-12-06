using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AMHub.Configuration;
using Microsoft.Extensions.Options;

namespace AMHub.Services.Finance;

public sealed record ContractSnapshot(string Scope, DateTimeOffset FetchedAt, string[] Contracts,
    Dictionary<string, DateOnly?>? LastMaintenanceDates = null,
    Dictionary<string, decimal>? Amounts = null,
    Dictionary<string, string?>? Descriptions = null,
    Dictionary<string, ContractServiceLocation[]>? Locations = null);
public sealed record ContractOverviewState(ContractSnapshot? Snapshot, bool Refreshing, string? Error);

// One worker per application instance: page visits never start separate BC reads.
public sealed class FinanceContractOverview(IServiceScopeFactory scopes, IWebHostEnvironment environment,
    IOptionsMonitor<FinanceOptions> options, TimeProvider clock, ILogger<FinanceContractOverview> logger) : BackgroundService
{
    private readonly SemaphoreSlim wake = new(0, 1);
    private ContractOverviewState state = new(null, false, null);
    private string Scope => options.CurrentValue.BaseUrl.TrimEnd('/') + "|" + options.CurrentValue.Company;
    private string CachePath => Path.Combine(environment.ContentRootPath, "App_Data", "finance-contracts-" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Scope)))[..20] + ".json");
    public ContractOverviewState State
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
                var saved = JsonSerializer.Deserialize<ContractSnapshot>(await File.ReadAllTextAsync(CachePath, stoppingToken));
                if (saved is not null && saved.Scope == Scope && saved.Contracts is not null && saved.FetchedAt <= clock.GetUtcNow())
                    Volatile.Write(ref state, new(saved, false, null));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        { logger.LogWarning("Het opgeslagen F-hub-overzicht kon niet worden geladen ({ErrorType}).", ex.GetType().Name); }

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
            var contracts = await scope.ServiceProvider.GetRequiredService<InvoiceableContractService>().GetAsync(token);
            if (scopeKey != Scope) throw new InvalidOperationException("De Mímir-configuratie is gewijzigd.");
            var snapshot = new ContractSnapshot(scopeKey, clock.GetUtcNow(),
                contracts.Select(contract => contract.Number).ToArray(),
                contracts.ToDictionary(contract => contract.Number, contract => contract.LastMaintenanceDate, StringComparer.Ordinal),
                contracts.ToDictionary(contract => contract.Number, contract => contract.Amount, StringComparer.Ordinal),
                contracts.ToDictionary(contract => contract.Number, contract => contract.Description, StringComparer.Ordinal),
                contracts.ToDictionary(contract => contract.Number, contract => contract.Locations ?? [], StringComparer.Ordinal));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(snapshot), token);
            File.Move(temporary, path, overwrite: true);
            Volatile.Write(ref state, new(snapshot, false, null));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogWarning("F-hub verversen mislukt ({ErrorType}).", ex.GetType().Name);
            var message = string.IsNullOrWhiteSpace(options.CurrentValue.ApiKey)
                ? "De Mímir-API-sleutel is nog niet ingesteld. Vul Mimir:ApiKey in de lokale configuratie in."
                : previous is null ? "Het eerste overzicht kon niet volledig worden opgehaald. Probeer het opnieuw."
                : "Het overzicht kon niet volledig worden vernieuwd. Het vorige overzicht blijft staan; de gegevens kunnen verouderd zijn.";
            Volatile.Write(ref state, new(previous, false, message));
        }
    }
}
