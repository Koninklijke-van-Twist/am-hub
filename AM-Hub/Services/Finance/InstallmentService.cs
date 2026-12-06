using System.Text.Json.Serialization;
using AMHub.Configuration;
using Microsoft.Extensions.Options;

namespace AMHub.Services.Finance;

public sealed class InstallmentLine
{
    [JsonPropertyName("Contract_Type")] public string? ContractType { get; set; }
    [JsonPropertyName("Contract_No")] public string? ContractNumber { get; set; }
    [JsonPropertyName("Contract_Line_No")] public int? ContractLineNumber { get; set; }
    [JsonPropertyName("Line_No")] public int? LineNumber { get; set; }
    [JsonPropertyName("Description")] public string? Description { get; set; }
    [JsonPropertyName("Bill_to_Customer_No")] public string? CustomerNumber { get; set; }
    [JsonPropertyName("Bill_to_Name")] public string? CustomerName { get; set; }
    [JsonPropertyName("Planned_Invoice_Date")] public DateOnly? PlannedInvoiceDate { get; set; }
    [JsonPropertyName("Posted_Invoice_No")] public string? PostedInvoiceNumber { get; set; }
    [JsonPropertyName("Invoice_Amount"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public decimal? InvoiceAmount { get; set; }
}

public sealed class InstallmentService(HttpClient http, IOptionsMonitor<FinanceOptions> configuration)
{
    public async Task<InstallmentLine[]> GetAsync(CancellationToken token = default)
    {
        var options = configuration.CurrentValue;
        if (string.IsNullOrWhiteSpace(options.ApiKey))
            throw new InvalidOperationException("Stel Mimir:ApiKey in om termijnen op te halen.");
        var lines = await new MimirQueryClient(http).ReadAsync<InstallmentLine>(options, "ContractPlanningsregels",
            ["Description", "Bill_to_Customer_No", "Bill_to_Name", "Planned_Invoice_Date", "Posted_Invoice_No", "Invoice_Amount",
                "Contract_Type", "Contract_No", "Contract_Line_No", "Line_No"],
            "Posted_Invoice_No eq ''", FinanceAssignmentKey.Installment, token);
        if (lines.Any(line => line.PostedInvoiceNumber is null))
            throw new InvalidOperationException("Het antwoord mist het factuurnummer voor de controle op openstaande termijnen.");
        // Identical displayed values may belong to separate planning lines: retain every row.
        return lines.Where(line => line.PostedInvoiceNumber == "").ToArray();
    }
}
