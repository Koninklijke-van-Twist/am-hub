namespace AMHub.Configuration;

public sealed class FinanceOptions
{
    public string BaseUrl { get; set; } = "https://sleutels.kvt.nl/mimir/api/";
    public string ApiKey { get; set; } = "";
    public string Company { get; set; } = "Koninklijke van Twist";
    public int MaxAgeSeconds { get; set; } = 300;
    public int RefreshIntervalSeconds { get; set; } = 300;
}
