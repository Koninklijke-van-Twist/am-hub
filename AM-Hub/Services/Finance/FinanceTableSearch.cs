using System.Globalization;

namespace AMHub.Services.Finance;

public static class FinanceTableSearch
{
    private static readonly CultureInfo Dutch = CultureInfo.GetCultureInfo("nl-NL");

    public static bool Matches<T>(T row, IEnumerable<FinanceTableColumn> columns, Func<T, string, object?> value, string query)
    {
        query = Normalize(query.Trim());
        if (query.Length == 0) return true;
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var texts = columns.SelectMany(column => Texts(value(row, column.Key))).Select(Normalize).ToArray();
        return terms.All(term => texts.Any(text => text.Contains(term, StringComparison.OrdinalIgnoreCase)
            || (term.Contains('€') && text.Replace(" ", "").Contains(term.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))));
    }

    private static string Normalize(string text) => text.Replace('\u00a0', ' ').Replace('\u202f', ' ');
    private static IEnumerable<string> Texts(object? value) => value switch
    {
        null => ["—"],
        DateOnly date when date == DateOnly.MinValue => ["—"],
        DateOnly date => [date.ToString("dd-MM-yyyy"), date.ToString("yyyy-MM-dd")],
        decimal amount => [amount.ToString("C2", Dutch), amount.ToString("N2", Dutch), amount.ToString("0.00", Dutch),
            amount.ToString(CultureInfo.InvariantCulture), amount.ToString("0.00", CultureInfo.InvariantCulture)],
        _ => [string.IsNullOrWhiteSpace(value.ToString()) ? "—" : value.ToString()!]
    };
}
