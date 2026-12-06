namespace AMHub.Services.Finance;

public static class FinanceBillingSummary
{
    public static string Format(IEnumerable<ContractServiceLocation> locations, IReadOnlyDictionary<string, FinanceBillingNote> notes) =>
        string.Join(", ", locations.Select(location => notes.GetValueOrDefault(location.Number)?.Text ?? "")
            .SelectMany(text => text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase));
}
