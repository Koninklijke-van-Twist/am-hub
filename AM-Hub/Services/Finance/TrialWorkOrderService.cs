using System.Text.Json.Serialization;
using AMHub.Configuration;
using Microsoft.Extensions.Options;

namespace AMHub.Services.Finance;

public sealed class TrialWorkOrder
{
    [JsonPropertyName("No")] public string Number { get; set; } = "";
    [JsonPropertyName("End_Date")] public DateOnly? EndDate { get; set; }
    [JsonPropertyName("Bill_to_Customer_No")] public string? BillToCustomerNumber { get; set; }
    [JsonPropertyName("Task_Code")] public string? TaskCode { get; set; }
    [JsonPropertyName("Status")] public string? Status { get; set; }
    [JsonPropertyName("Job_No")] public string? JobNumber { get; set; }
    [JsonPropertyName("Main_Entity")] public string? LocationNumber { get; set; }
    [JsonPropertyName("Main_Entity_Description")] public string? LocationName { get; set; }
}

public sealed record InvoiceableProject(string JobNumber, DateOnly? LastMaintenanceDate,
    string BillToCustomerNumber, decimal Amount, string TypeLabel, ContractServiceLocation[]? Locations = null);

public sealed class TrialWorkOrderService(HttpClient http, IOptionsMonitor<FinanceOptions> configuration)
{
    public Task<InvoiceableProject[]> GetAsync(CancellationToken token = default) => GetForTaskCodesAsync(["PD"], token);

    internal async Task<InvoiceableProject[]> GetForTaskCodesAsync(string[] taskCodes, CancellationToken token)
    {
        var options = configuration.CurrentValue;
        if (string.IsNullOrWhiteSpace(options.ApiKey))
            throw new InvalidOperationException("Stel Mimir:ApiKey in om werkorders op te halen.");
        var taskFilter = string.Join(" or ", taskCodes.Select(code => $"Task_Code eq '{code.Replace("'", "''")}'"));
        if (taskCodes.Length > 1) taskFilter = "(" + taskFilter + ")";
        var orders = await new MimirQueryClient(http).ReadAsync<TrialWorkOrder>(options, "LVS_MainWorkOrderCard",
            ["No", "Job_No", "Task_Code", "Status"],
            taskFilter + " and Status eq 'Gecontroleerd'", order => order.Number, token);
        var selected = orders.Where(order => taskCodes.Contains(order.TaskCode, StringComparer.Ordinal)
            && order.Status == "Gecontroleerd" && !string.IsNullOrWhiteSpace(order.JobNumber)).ToArray();
        var jobNumbers = selected.Select(order => order.JobNumber!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var related = new List<TrialWorkOrder>();
        foreach (var chunk in jobNumbers.Chunk(40))
        {
            var filter = string.Join(" or ", chunk.Select(job => $"Job_No eq '{job.Replace("'", "''")}'"));
            var rows = await new MimirQueryClient(http).ReadAsync<TrialWorkOrder>(options, "LVS_MainWorkOrderCard",
                ["No", "Job_No", "End_Date", "Bill_to_Customer_No", "Task_Code", "Status", "Main_Entity", "Main_Entity_Description"], filter, order => order.Number, token);
            if (rows.Any(row => !chunk.Contains(row.JobNumber, StringComparer.Ordinal)))
                throw new InvalidOperationException("Werkorders komen niet overeen met de aangevraagde projecten.");
            related.AddRange(rows);
        }
        var byNumber = related.ToDictionary(order => order.Number, StringComparer.Ordinal);
        if (selected.Any(order => !byNumber.TryGetValue(order.Number, out var found) || found.JobNumber != order.JobNumber))
            throw new InvalidOperationException("Niet alle geselecteerde werkorders zijn in de projectgegevens teruggevonden.");
        var groups = related.GroupBy(order => order.JobNumber!, StringComparer.Ordinal)
            .Where(group => group.Any(order => order.Status == "Gecontroleerd" && taskCodes.Contains(order.TaskCode, StringComparer.Ordinal)))
            .OrderBy(group => group.Key, StringComparer.Ordinal).ToArray();
        var active = groups.SelectMany(group => group.Where(order => order.Status != "Geannuleerd")).ToArray();
        var amounts = await new WorkOrderPriceReader(http).ReadAsync(options, active.Select(order => order.Number), token);
        return groups.Select(group =>
        {
            var included = group.Where(order => order.Status != "Geannuleerd").ToArray();
            var date = included.Where(order => order.EndDate > DateOnly.MinValue).Select(order => order.EndDate).Max();
            var customers = string.Join(", ", included.Select(order => order.BillToCustomerNumber)
                .Where(number => !string.IsNullOrWhiteSpace(number)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
            var types = string.Join(", ", group.Select(order => order.TaskCode).Where(code => !string.IsNullOrWhiteSpace(code))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(code => code switch { "CO" => "Correctief", "ST" => "Storing", "PD" => "Proefdraaien", _ => code }));
            return new InvoiceableProject(group.Key, date, customers, included.Sum(order => amounts[order.Number]), types,
                WorkOrderLocations.From(included.Select(order => (order.LocationNumber, order.LocationName))));
        }).ToArray();
    }
}
