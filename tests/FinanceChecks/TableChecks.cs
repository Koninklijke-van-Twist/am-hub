using AMHub.Services.Finance;
using AM_Hub.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class TableChecks
{
    record Row(string Name, decimal? Amount, DateOnly? Date);
    static readonly FinanceTableColumn[] Columns = [new("name", "Omschrijving"),
        new("amount", "Bedrag", FinanceColumnKind.Number), new("date", "Datum", FinanceColumnKind.Date)];
    static object? Value(Row row, string key) => key switch { "name" => row.Name, "amount" => row.Amount, "date" => row.Date, _ => null };
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    static bool Add(FinanceTableState state, string column, string op, string value)
    { state.OpenFilter(column); state.DraftOperator = op; state.DraftValue = value; return state.AddFilter(); }

    public static async Task RunAsync()
    {
        Row[] rows = [new("alpha", 100m, new(2026, 12, 1)), new("Beta", 9m, new(2026, 11, 30)),
            new("gamma", 1234.56m, new(2027, 1, 1)), new("missing", null, null)];
        var state = new FinanceTableState(Columns);
        state.Sort("amount");
        Check(state.Apply(rows, Value).Select(row => row.Name).SequenceEqual(new[] { "Beta", "alpha", "gamma", "missing" }), "Sort original numeric amounts, missing last");
        state.Sort("amount");
        Check(state.Apply(rows, Value).Select(row => row.Name).SequenceEqual(new[] { "gamma", "alpha", "Beta", "missing" }), "Toggle descending, keep missing last");
        state.Sort("date");
        Check(!state.Descending && state.Apply(rows, Value)[0].Name == "Beta", "New column ascends, dates sorted chronologically");
        foreach (var (op, expected) in new[] { ("=", 1), ("≠", 3), (">", 1), ("<", 1), ("≥", 2), ("≤", 2) })
        {
            var numeric = new FinanceTableState(Columns);
            Check(Add(numeric, "amount", op, "100"), "Add numeric comparison " + op);
            Check(numeric.Apply(rows, Value).Length == expected, "Numeric comparison " + op);
        }
        Check(Add(state, "amount", "≥", "100") && Add(state, "date", "<", "2027-01-01"), "Stack typed filters");
        Check(state.Apply(rows, Value).Single().Name == "alpha", "All filters must match (AND)");
        state.RemoveFilter(state.Filters[1].Id);
        Check(state.Apply(rows, Value).Length == 2, "Remove one filter");
        Check(Add(state, "amount", "=", "1.234,56"), "Dutch decimal input");
        Check(state.Apply(rows, Value).Single().Name == "gamma", "Multiple filters on same column");
        var otherTab = new FinanceTableState(Columns);
        Check(otherTab.Filters.Count == 0 && otherTab.SortKey is null, "No filters leak to another tab");
        Check(Add(otherTab, "name", "bevat", "ALP") && otherTab.Apply(rows, Value).Single().Name == "alpha", "Case-insensitive text contains");
        var equal = new FinanceTableState(Columns);
        Check(Add(equal, "name", "=", "BETA") && equal.Apply(rows, Value).Single().Name == "Beta", "Case-insensitive text equality");
        Check(!Add(equal, "date", "=", "31-02-2026") && equal.Error is not null, "Reject invalid dates");
        Check(!Add(equal, "amount", ">", "abc"), "Reject invalid amounts");
        Check(!Add(equal, "amount", "bevat", "1"), "Numeric fields cannot use text operators");
        Check(!Add(equal, "name", "=", "   "), "Reject empty values");
        var date = new FinanceTableState(Columns);
        Check(Add(date, "date", "=", "30-11-2026") && date.Apply(rows, Value).Single().Name == "Beta", "Accept Dutch dates");
        Check(date.Apply(Array.Empty<Row>(), Value).Length == 0, "Empty datasets");
        foreach (var query in new[] { "GAMMA", "01-01-2027", "2027-01-01", "1.234,56", "1234,56", "1234.56", "€ 1.234,56", "€1.234,56" })
            Check(FinanceTableSearch.Matches(rows[2], Columns, Value, query), "Search every column and visible/invariant date/amount format: " + query);
        Check(FinanceTableSearch.Matches(rows[0], Columns, Value, "   ")
            && !FinanceTableSearch.Matches(rows[0], Columns, Value, "not present"), "Blank queries and unmatched values");
        FinanceTableColumn[] assignedColumns = [new("assignee", "Toegewezen aan"), new("type", "Type werkorder")];
        object? OtherValues(Row row, string key) => key == "assignee" ? "Alice" : "Correctief, Storing";
        Check(FinanceTableSearch.Matches(rows[0], assignedColumns, OtherValues, "alice")
            && FinanceTableSearch.Matches(rows[0], assignedColumns, OtherValues, "storing"), "Include assignment and workorder type columns");
        Check(FinanceTableSearch.Matches(rows[0], assignedColumns, OtherValues, "  STORING   alice  "), "Every search term can match a different column, regardless of order or repeated spaces");
        Check(!FinanceTableSearch.Matches(rows[0], assignedColumns, OtherValues, "alice onderhoud"), "All terms must match, not just one");
        FinanceTableColumn[] locationColumns = [new("location", "Klant")];
        object? LocationValue(Row row, string key) => "Liquin Botlek Rotterdam VTB";
        Check(FinanceTableSearch.Matches(rows[0], locationColumns, LocationValue, "Liquin Rotterdam")
            && FinanceTableSearch.Matches(rows[0], locationColumns, LocationValue, "rotterdam\tLIQUIN"), "Non-adjacent words in the same column match, including tabs and case differences");
        Check(!FinanceTableSearch.Matches(rows[0], locationColumns, LocationValue, "Liquin Amsterdam"), "Missing term must exclude row");

        var totals = new FinanceTableState(Columns);
        decimal? Sum(IEnumerable<Row> visible) => FinanceTableTotal.Calculate(visible.Select(row => row.Amount), true);
        var priced = rows.Where(row => row.Amount is not null).ToArray();
        Check(Sum(totals.Apply(priced, Value)) == 1343.56m, "Unfiltered tab total uses all displayed amounts");
        Add(totals, "amount", "≥", "100");
        Add(totals, "date", "<", "2027-01-01");
        Check(Sum(totals.Apply(priced, Value)) == 100m, "Total must follow all active column filters");
        totals.RemoveFilter(totals.Filters[1].Id);
        Check(Sum(totals.Apply(priced, Value)) == 1334.56m, "Removing a filter updates total");
        totals.Sort("amount");
        totals.Sort("amount");
        Check(Sum(totals.Apply(priced, Value)) == 1334.56m, "Sorting must not change total");
        Check(Sum(priced.Where(row => row.Name.Contains("beta", StringComparison.OrdinalIgnoreCase))) == 9m, "Search results determine total too");
        Check(FinanceTableTotal.Calculate([], true) == 0m, "No matching rows means zero total");
        Check(FinanceTableTotal.Calculate([10m, -2.50m, 0m], true) == 7.50m, "Include credit amounts without rounding each row");
        Check(FinanceTableTotal.Calculate([10m], false) is null && FinanceTableTotal.Calculate([10m, null], true) is null,
            "Missing snapshots/prices must not appear as a complete total");

        // Inspect the actual shared Razor controls and safely encoded filter badges.
        var services = new ServiceCollection();
        services.AddLogging();
        using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        state.OpenFilter("name");
        state.DraftValue = "<script>";
        state.AddFilter();
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<FinanceTableHeader>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["State"] = state }))).ToHtmlString());
        Check(html.Contains("aria-sort=\"ascending\"") && html.Contains("Filter toevoegen voor Bedrag")
            && html.Contains("column-filter") && html.Contains("&lt;script&gt;") && !html.Contains("<script>"), "Header buttons, active sort, badges and escaping");
        var mineHeader = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<FinanceTableHeader>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["State"] = new FinanceTableState(assignedColumns),
                ["AdditionalFilters"] = new[] { new FinanceTableDisplayFilter("mine", "assignee", "= Aan mij toegewezen") }
            }))).ToHtmlString());
        Check(mineHeader.Contains("column-filter") && mineHeader.Contains("= Aan mij toegewezen")
            && mineHeader.Contains("Filter Toegewezen aan = Aan mij toegewezen verwijderen"),
            "The current-user filter must use the standard removable badge in the assignment column");
        state.OpenFilter("date");
        var form = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<FinanceTableFilterForm>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["State"] = state }))).ToHtmlString());
        Check(form.Contains("type=\"date\"") && form.Contains("Filter toevoegen") && !form.Contains("value=\"bevat\""), "Date form and type-appropriate comparisons");
        Console.WriteLine("Table checks passed: typed sorting/filtering, AND filters, removal, per-tab state, validation and Razor controls.");
    }
}
