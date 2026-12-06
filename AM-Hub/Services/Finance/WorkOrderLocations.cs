namespace AMHub.Services.Finance;

public sealed record ContractServiceLocation(string Number, string Name);

public static class WorkOrderLocations
{
    public static ContractServiceLocation[] From(IEnumerable<(string? Number, string? Name)> locations) => locations
        .Where(location => !string.IsNullOrWhiteSpace(location.Number))
        .GroupBy(location => location.Number!, StringComparer.Ordinal)
        .Select(group => new ContractServiceLocation(group.Key,
            group.Select(location => location.Name).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) ?? group.Key))
        .OrderBy(location => location.Number, StringComparer.Ordinal).ToArray();
}
