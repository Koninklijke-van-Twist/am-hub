namespace AMHub.Services.ServiceCoordination;

public static class ReportWorkOrderStatus
{
    public static string Display(string status) => Normalize(status) switch
    {
        "Completed" => "Uitgevoerd",
        "Checked" => "Gecontroleerd",
        "Signed" => "Ondertekend",
        "Canceled" or "Cancelled" => "Geannuleerd",
        "Released" => "Vrijgegeven",
        _ => status
    };
    public static string TranslateMessage(string message) => System.Text.RegularExpressions.Regex.Replace(message,
        @"\b(Completed|Checked|Signed|Canceled|Cancelled|Released)\b", match => Display(match.Value));

    // Keep source translations at the boundary; API writes retain their English enum values.
    public static string Normalize(string status) => status.Trim() switch
    {
        "Uitgevoerd" => "Completed",
        "Gecontroleerd" => "Checked",
        "Ondertekend" => "Signed",
        "Geannuleerd" => "Canceled",
        "Vrijgegeven" => "Released",
        "Open" => "Open",
        _ => status
    };
}
