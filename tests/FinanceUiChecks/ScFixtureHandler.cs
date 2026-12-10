using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FinanceUiChecks;

internal sealed class ScFixtureHandler : HttpMessageHandler
{
    public static int Selections;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        object response;
        if (body.RootElement.GetProperty("table").GetString() == "SalesPersonCard")
            response = new { value = new[] { new { Code = "AL", E_Mail = "test@example.test" } } };
        else
        {
            var filter = body.RootElement.GetProperty("filter").GetString()!;
            if (filter.StartsWith("Status eq 'Uitgevoerd'")) Interlocked.Increment(ref Selections);
            HashSet<string> Values(string field) => Regex.Matches(filter, @"(?<![A-Za-z_])" + field + @" eq '([^']*)'")
                .Select(match => match.Groups[1].Value).ToHashSet();
            var numbers = Values("No"); var parents = Values("Parent_Work_Order_No"); var codes = Values("KVT_Service_Coordinator");
            var rows = new[] {
                new { No = "P1", Parent_Work_Order_No = "", Status = "Open", KVT_Service_Coordinator = "OTHER", KVT_Report_Status = "Ontbreekt", KVT_Status_Purchase_Order = "Niet besteld", Task_Code = "OH", Main_Entity_Description = "Schiphol", Start_Date = "2025-01-01" },
                new { No = "C1", Parent_Work_Order_No = "P1", Status = "Uitgevoerd", KVT_Service_Coordinator = "AL", KVT_Report_Status = "Goedgekeurd", KVT_Status_Purchase_Order = "Besteld", Task_Code = "CO", Main_Entity_Description = "Schiphol", Start_Date = "2026-06-01" },
                new { No = "C2", Parent_Work_Order_No = "P1", Status = "Gecontroleerd", KVT_Service_Coordinator = "OTHER", KVT_Report_Status = "Ontbreekt", KVT_Status_Purchase_Order = "Niet besteld", Task_Code = "ST", Main_Entity_Description = "Schiphol", Start_Date = "2024-01-01" },
                new { No = "P2", Parent_Work_Order_No = "", Status = "Uitgevoerd", KVT_Service_Coordinator = "AL", KVT_Report_Status = "Concept", KVT_Status_Purchase_Order = "Niet besteld", Task_Code = "PD", Main_Entity_Description = "Rotterdam", Start_Date = "2026-02-01" }
            };
            response = new { value = rows.Where(row => (numbers.Count == 0 || numbers.Contains(row.No))
                && (parents.Count == 0 || parents.Contains(row.Parent_Work_Order_No))
                && (codes.Count == 0 || codes.Contains(row.KVT_Service_Coordinator))
                && (!filter.Contains("Status eq 'Uitgevoerd'") || row.Status == "Uitgevoerd")) };
        }
        return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(response), Encoding.UTF8, "application/json") };
    }
}
