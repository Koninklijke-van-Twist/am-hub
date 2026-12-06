namespace AMHub.Services.Finance;

public static class FinanceTableTotal
{
    public static decimal? Calculate(IEnumerable<decimal?> visibleAmounts, bool hasSnapshot)
    {
        if (!hasSnapshot) return null;
        decimal total = 0;
        foreach (var amount in visibleAmounts)
        {
            // An old snapshot may not contain prices yet; do not present a partial sum.
            if (amount is null) return null;
            total += amount.Value;
        }
        return total;
    }
}
