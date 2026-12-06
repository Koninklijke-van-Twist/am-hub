using System.Globalization;

namespace AMHub.Services.Finance;

public enum FinanceColumnKind { Text, Number, Date }
public sealed record FinanceTableColumn(string Key, string Label, FinanceColumnKind Kind = FinanceColumnKind.Text);
public sealed record FinanceColumnFilter(Guid Id, string ColumnKey, string Operator, object Value, string DisplayValue);
public sealed record FinanceTableDisplayFilter(string Id, string ColumnKey, string Label);

// Per-tab UI state; comparisons use original values rather than formatted table cells.
public sealed class FinanceTableState(IReadOnlyList<FinanceTableColumn> columns)
{
    public IReadOnlyList<FinanceTableColumn> Columns { get; } = columns;
    private readonly List<FinanceColumnFilter> filters = [];
    public IReadOnlyList<FinanceColumnFilter> Filters => filters;
    public string? SortKey { get; private set; }
    public bool Descending { get; private set; }
    public string? DraftColumn { get; set; }
    public string DraftOperator { get; set; } = "=";
    public string DraftValue { get; set; } = "";
    public string? Error { get; private set; }
    public FinanceTableColumn? SelectedColumn => Columns.FirstOrDefault(column => column.Key == DraftColumn);
    public static readonly string[] Comparisons = ["=", "≠", ">", "<", "≥", "≤"];

    public void Sort(string key)
    {
        if (!Columns.Any(column => column.Key == key)) return;
        Descending = SortKey == key && !Descending;
        SortKey = key;
    }

    public void OpenFilter(string key)
    {
        DraftColumn = key;
        DraftOperator = "=";
        DraftValue = "";
        Error = null;
    }

    public void CloseFilter() { DraftColumn = null; Error = null; }
    public void RemoveFilter(Guid id) => filters.RemoveAll(filter => filter.Id == id);

    public bool AddFilter()
    {
        Error = null;
        var column = SelectedColumn;
        if (column is null) { Error = "Kies een kolom."; return false; }
        if (!Comparisons.Contains(DraftOperator) && !(column.Kind == FinanceColumnKind.Text && DraftOperator is "bevat" or "bevat niet"))
        { Error = "Kies een geldige vergelijking."; return false; }
        var input = DraftValue.Trim();
        if (input.Length == 0) { Error = "Vul een waarde in."; return false; }
        object parsed = input;
        var display = input;
        if (column.Kind == FinanceColumnKind.Number)
        {
            var culture = input.Contains(',') ? CultureInfo.GetCultureInfo("nl-NL") : CultureInfo.InvariantCulture;
            if (!decimal.TryParse(input, NumberStyles.Number, culture, out var number))
            { Error = "Vul een geldig bedrag in, bijvoorbeeld 1234,56."; return false; }
            parsed = number;
            display = number.ToString("N2", CultureInfo.GetCultureInfo("nl-NL"));
        }
        if (column.Kind == FinanceColumnKind.Date)
        {
            if (!DateOnly.TryParseExact(input, ["yyyy-MM-dd", "dd-MM-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            { Error = "Vul een geldige datum in."; return false; }
            parsed = date;
            display = date.ToString("dd-MM-yyyy");
        }
        filters.Add(new(Guid.NewGuid(), column.Key, DraftOperator, parsed, display));
        CloseFilter();
        DraftValue = "";
        return true;
    }

    public T[] Apply<T>(IEnumerable<T> rows, Func<T, string, object?> value)
    {
        var selected = rows.Where(row => filters.All(filter => Matches(value(row, filter.ColumnKey), filter)));
        return SortRows(selected, value);
    }

    public T[] SortRows<T>(IEnumerable<T> rows, Func<T, string, object?> value)
    {
        var selected = rows;
        if (SortKey is not { } key) return selected.ToArray();
        var kind = Columns.Single(column => column.Key == key).Kind;
        var comparer = Comparer<object?>.Create((left, right) => Compare(left!, right!, kind));
        // Keep missing values last in either direction.
        var withMissing = selected.OrderBy(row => value(row, key) is null ? 1 : 0);
        return (Descending ? withMissing.ThenByDescending(row => value(row, key), comparer)
            : withMissing.ThenBy(row => value(row, key), comparer)).ToArray();
    }

    private bool Matches(object? value, FinanceColumnFilter filter)
    {
        if (value is null) return filter.Operator == "≠" || filter.Operator == "bevat niet";
        if (filter.Operator is "bevat" or "bevat niet")
        {
            var contains = value.ToString()!.Contains((string)filter.Value, StringComparison.OrdinalIgnoreCase);
            return filter.Operator == "bevat" ? contains : !contains;
        }
        var kind = Columns.Single(column => column.Key == filter.ColumnKey).Kind;
        var compare = Compare(value, filter.Value, kind);
        return filter.Operator switch { "=" => compare == 0, "≠" => compare != 0, ">" => compare > 0,
            "<" => compare < 0, "≥" => compare >= 0, "≤" => compare <= 0, _ => false };
    }

    private static int Compare(object? left, object? right, FinanceColumnKind kind)
    {
        if (left is null || right is null) return left is null ? right is null ? 0 : 1 : -1;
        return kind switch
        {
            FinanceColumnKind.Number => ((decimal)left).CompareTo((decimal)right),
            FinanceColumnKind.Date => ((DateOnly)left).CompareTo((DateOnly)right),
            _ => StringComparer.Create(CultureInfo.GetCultureInfo("nl-NL"), true).Compare(left.ToString(), right.ToString())
        };
    }
}
