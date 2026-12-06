using System.Text.Json.Serialization;
using AMHub.Configuration;
using Microsoft.Extensions.Options;

namespace AMHub.Services.Finance;

public sealed class ContractWorkOrder
{
    [JsonPropertyName("No")] public string? Number { get; set; }
    [JsonPropertyName("Contract_No")] public string? ContractNumber { get; set; }
    [JsonPropertyName("Status")] public string? Status { get; set; }
    [JsonPropertyName("Task_Code")] public string? TaskCode { get; set; }
    [JsonPropertyName("End_Date")] public DateOnly? EndDate { get; set; }
    [JsonPropertyName("Main_Entity")] public string? LocationNumber { get; set; }
    [JsonPropertyName("Main_Entity_Description")] public string? LocationName { get; set; }
}

public sealed class MaintenanceContract
{
    [JsonPropertyName("Contract_No")] public string? Number { get; set; }
    [JsonPropertyName("Description")] public string? Description { get; set; }
}

public sealed record InvoiceableContract(string Number, DateOnly? LastMaintenanceDate, decimal Amount = 0, string? Description = null,
    ContractServiceLocation[]? Locations = null);

public sealed class ContractPlanningLine
{
    [JsonPropertyName("LVS_Work_Order_No")] public string? WorkOrderNumber { get; set; }
    [JsonPropertyName("Line_Type")] public string? LineType { get; set; }
    [JsonPropertyName("Unit_Price"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public decimal? UnitPrice { get; set; }
}

public sealed class InvoiceableContractService(HttpClient http, IOptionsMonitor<FinanceOptions> configuration)
{
    public async Task<IReadOnlyList<InvoiceableContract>> GetAsync(CancellationToken token = default)
    {
        var options = configuration.CurrentValue;
        if (string.IsNullOrWhiteSpace(options.ApiKey))
            throw new InvalidOperationException("Stel Mimir:ApiKey in om de contracten op te halen.");
        var contracts = await ReadAsync<MaintenanceContract>(options, "Onderhoudscontract", ["Contract_No", "Description"], null, row => row.Number, token);
        var descriptions = contracts.ToDictionary(contract => contract.Number!, contract => contract.Description, StringComparer.Ordinal);
        var numbers = contracts.Select(row => row.Number).Where(number => !string.IsNullOrWhiteSpace(number))
            .Select(number => number!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var orders = new List<ContractWorkOrder>();
        foreach (var chunk in numbers.Chunk(40))
        {
            var filter = string.Join(" or ", chunk.Select(number => $"Contract_No eq '{Escape(number)}'"));
            var rows = await ReadAsync<ContractWorkOrder>(options, "AppWerkorders", ["No", "Contract_No", "Status", "Task_Code", "End_Date", "Main_Entity", "Main_Entity_Description"], filter, row => row.Number, token);
            if (rows.Any(row => string.IsNullOrWhiteSpace(row.Number) || !chunk.Contains(row.ContractNumber, StringComparer.Ordinal)))
                throw new InvalidOperationException("Werkorders komen niet overeen met de aangevraagde contracten.");
            orders.AddRange(rows);
        }
        if (numbers.Length > 0 && orders.Count == 0)
            throw new InvalidOperationException("Contracten gevonden, maar geen gekoppelde werkorders.");
        var ready = SelectReadyContractDetails(orders);
        var readyNumbers = ready.Select(contract => contract.Number).ToHashSet(StringComparer.Ordinal);
        var billableOrders = orders.Where(order => order.TaskCode != "PD" && order.Status != "Geannuleerd" && readyNumbers.Contains(order.ContractNumber!))
            .ToDictionary(order => order.Number!, order => order.ContractNumber!, StringComparer.Ordinal);
        var amounts = ready.ToDictionary(contract => contract.Number, _ => 0m, StringComparer.Ordinal);
        var workOrderAmounts = await new WorkOrderPriceReader(http).ReadAsync(options, billableOrders.Keys, token);
        foreach (var (number, amount) in workOrderAmounts) amounts[billableOrders[number]] += amount;
        return ready.Select(contract => contract with
        {
            Amount = amounts[contract.Number],
            Description = descriptions[contract.Number]
        }).ToArray();
    }

    private static string Escape(string value) => value.Replace("'", "''");

    private Task<List<T>> ReadAsync<T>(FinanceOptions options, string table, string[] select,
        string? filter, Func<T, string?>? keySelector, CancellationToken token) =>
        new MimirQueryClient(http).ReadAsync(options, table, select, filter, keySelector, token);

    public static IReadOnlyList<string> SelectReadyContracts(IEnumerable<ContractWorkOrder> orders) =>
        SelectReadyContractDetails(orders).Select(contract => contract.Number).ToArray();

    public static IReadOnlyList<InvoiceableContract> SelectReadyContractDetails(IEnumerable<ContractWorkOrder> orders) => orders
        .Where(order => order.TaskCode != "PD" && !string.IsNullOrWhiteSpace(order.ContractNumber))
        .GroupBy(order => order.ContractNumber!, StringComparer.Ordinal)
        .Where(group => group.All(order => order.Status is "Gecontroleerd" or "Geannuleerd")
            && group.Any(order => order.Status == "Gecontroleerd"))
        .Select(group => new InvoiceableContract(group.Key, group
            .Where(order => order.Status != "Geannuleerd" && order.EndDate > DateOnly.MinValue)
            .Select(order => order.EndDate).Max(), Locations: WorkOrderLocations.From(group
                .Where(order => order.Status != "Geannuleerd").Select(order => (order.LocationNumber, order.LocationName)))))
        .OrderBy(contract => contract.Number, StringComparer.Ordinal).ToArray();
}
