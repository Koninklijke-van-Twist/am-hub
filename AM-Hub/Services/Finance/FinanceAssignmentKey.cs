using System.Text.Json;

namespace AMHub.Services.Finance;

public static class FinanceAssignmentKey
{
    public static string Contract(string number) => JsonSerializer.Serialize(new[] { "contract", number });
    public static string Project(string number) => JsonSerializer.Serialize(new[] { "project", number });
    public static string? Installment(InstallmentLine line) =>
        string.IsNullOrWhiteSpace(line.ContractType) || string.IsNullOrWhiteSpace(line.ContractNumber)
        || line.ContractLineNumber is null || line.LineNumber is null ? null :
        JsonSerializer.Serialize(new object[] { "installment", line.ContractType, line.ContractNumber,
            line.ContractLineNumber.Value, line.LineNumber.Value });
}

public sealed class FinanceRowSelection
{
    private readonly HashSet<string> keys = new(StringComparer.Ordinal);
    public IReadOnlyCollection<string> Keys => keys;
    public int Count => keys.Count;
    public bool Contains(string? key) => key is not null && keys.Contains(key);
    public void Set(string key, bool selected) { if (selected) keys.Add(key); else keys.Remove(key); }
    public void SelectAll(IEnumerable<string> visibleKeys, bool selected)
    {
        if (selected) keys.UnionWith(visibleKeys); else keys.ExceptWith(visibleKeys);
    }
    public void RestrictTo(IEnumerable<string> visibleKeys) => keys.IntersectWith(visibleKeys);
    public void Clear() => keys.Clear();
}
