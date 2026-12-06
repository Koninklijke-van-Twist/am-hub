using AMHub.Configuration;

namespace AMHub.Services.Finance;

public sealed class WorkOrderPriceReader(HttpClient http)
{
    public async Task<Dictionary<string, decimal>> ReadAsync(FinanceOptions options, IEnumerable<string> workOrderNumbers,
        CancellationToken token)
    {
        var amounts = workOrderNumbers.Distinct(StringComparer.Ordinal).ToDictionary(number => number, _ => 0m, StringComparer.Ordinal);
        foreach (var chunk in amounts.Keys.Order(StringComparer.Ordinal).Chunk(40))
        {
            var filter = "(" + string.Join(" or ", chunk.Select(number => $"LVS_Work_Order_No eq '{number.Replace("'", "''")}'"))
                + ") and (Line_Type eq 'Budget en factureerbaar' or Line_Type eq 'factureerbaar')";
            var lines = await new MimirQueryClient(http).ReadAsync<ContractPlanningLine>(options, "LVS_JobPlanningLinesSub",
                ["LVS_Work_Order_No", "Line_Type", "Unit_Price"], filter, null, token);
            foreach (var line in lines)
            {
                if (line.WorkOrderNumber is null || !chunk.Contains(line.WorkOrderNumber, StringComparer.Ordinal)
                    || !(string.Equals(line.LineType, "Budget en factureerbaar", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(line.LineType, "factureerbaar", StringComparison.OrdinalIgnoreCase)) || line.UnitPrice is null)
                    throw new InvalidOperationException("Onvolledige of onverwachte prijsregel voor een werkorder.");
                amounts[line.WorkOrderNumber] += line.UnitPrice.Value;
            }
        }
        return amounts;
    }
}
