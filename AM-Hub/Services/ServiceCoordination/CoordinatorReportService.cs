using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using AMHub.Configuration;
using AMHub.Models.BusinessCentral;
using AMHub.Services.Finance;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Options;

namespace AMHub.Services.ServiceCoordination;

public sealed class CoordinatorLookupException(string message) : Exception(message);

public sealed class CoordinatorReportService(HttpClient http, AuthenticationStateProvider authentication,
    IOptions<BusinessCentralOptions> configuration, CoordinatorSettingsStore coordinatorSettings, IOptions<FinanceOptions> mimirConfiguration)
{
    public async Task<string[]> GetSelectableCoordinatorsAsync(CancellationToken token = default) =>
        (await coordinatorSettings.ReadAsync(token)).Codes;

    private sealed class Page<T>
    {
        [JsonPropertyName("value")] public List<T> Value { get; set; } = [];
        [JsonPropertyName("@odata.nextLink")] public string? Next { get; set; }
    }

    public async Task<List<ReportWorkOrder>> GetAsync(CancellationToken token, string? selectedCoordinator = null)
    {
        var code = await ResolveCoordinatorAsync(token, selectedCoordinator);
        return await FetchForCoordinatorAsync(code, token);
    }

    public async Task<string> ResolveCoordinatorAsync(CancellationToken token, string? selectedCoordinator = null)
    {
        token.ThrowIfCancellationRequested();
        var selection = selectedCoordinator?.Trim().ToUpperInvariant();
        if (selection is not null && !(await GetSelectableCoordinatorsAsync(token)).Contains(selection, StringComparer.OrdinalIgnoreCase))
            throw new CoordinatorLookupException("Deze servicecoördinatorcode kan niet worden gekozen.");
        var user = (await authentication.GetAuthenticationStateAsync()).User;
        var ownCode = await GetOwnCodeAsync(user, token);
        return selection ?? ownCode;
    }

    internal async Task<List<ReportWorkOrder>> FetchForCoordinatorAsync(string code, CancellationToken token)
    {
        var orders = await ReadSourceAsync<ReportWorkOrder>("LVS_MainWorkOrderCard", ReportFields,
            $"Status eq 'Uitgevoerd' and KVT_Service_Coordinator eq '{Escape(code)}'", token);
        var selected = orders.Where(order => order.Status == "Completed"
                && string.Equals(order.Coordinator?.Trim(), code, StringComparison.OrdinalIgnoreCase))
            .Where(order => !string.IsNullOrWhiteSpace(order.Number))
            .DistinctBy(order => order.Number).ToDictionary(order => order.Number, StringComparer.Ordinal);
        if (selected.Count == 0) return [];

        var family = new Dictionary<string, ReportWorkOrder>(selected, StringComparer.Ordinal);
        var parentNumbers = selected.Values.Where(order => !string.IsNullOrWhiteSpace(order.ParentNumber))
            .Select(order => order.ParentNumber).ToHashSet(StringComparer.Ordinal);
        foreach (var parent in await ReadRelatedAsync("No", parentNumbers.Where(number => !family.ContainsKey(number)), token))
            family[parent.Number] = parent;
        foreach (var number in parentNumbers)
        {
            if (!family.TryGetValue(number, out var parent))
                throw new CoordinatorLookupException($"De bovenliggende werkorder {number} kon niet worden gevonden. Controleer de koppeling in BC.");
            if (!string.IsNullOrWhiteSpace(parent.ParentNumber))
                throw new CoordinatorLookupException($"Werkorder {number} heeft zelf een bovenliggende werkorder. Dit overzicht ondersteunt één parent met directe children.");
        }
        var roots = family.Values.Where(order => string.IsNullOrWhiteSpace(order.ParentNumber))
            .Select(order => order.Number).ToHashSet(StringComparer.Ordinal);
        foreach (var child in await ReadRelatedAsync("Parent_Work_Order_No", roots, token))
            family[child.Number] = child;
        return family.Values.OrderByDescending(order => order.Date).ThenBy(order => order.Number).ToList();
    }

    private const string ReportFields = "No,Parent_Work_Order_No,Task_Code,Task_Description,Main_Entity_Description,Resource_Name,Start_Date,Status,KVT_Report_Status,KVT_Status_Purchase_Order,KVT_Service_Coordinator,KVT_URL_Workorder_Report_PDF,KVT_URL_Workorder_Report_Excel";

    private async Task<List<ReportWorkOrder>> ReadRelatedAsync(string field, IEnumerable<string> numbers, CancellationToken token)
    {
        var results = new List<ReportWorkOrder>();
        // Bounded same-field OR queries avoid one HTTP request per workorder and long OData URLs.
        foreach (var chunk in numbers.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Chunk(30))
        {
            var wanted = chunk.ToHashSet(StringComparer.Ordinal);
            var filter = string.Join(" or ", chunk.Select(number => $"{field} eq '{Escape(number)}'"));
            var rows = await ReadSourceAsync<ReportWorkOrder>("LVS_MainWorkOrderCard", ReportFields, filter, token);
            results.AddRange(rows.Where(order => !string.IsNullOrWhiteSpace(order.Number)
                && wanted.Contains(field == "No" ? order.Number : order.ParentNumber)));
        }
        return results;
    }

    public async Task<ReportWorkOrder?> GetDetailAsync(string number, ClaimsPrincipal user, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var ownCode = await GetOwnCodeAsync(user, token);
        if (string.IsNullOrWhiteSpace(number) || number.Length > 100) return null;
        var selectableCoordinators = await GetSelectableCoordinatorsAsync(token);
        var order = (await ReadRelatedAsync("No", [number], token)).FirstOrDefault();
        if (order is null) return null;
        bool IsEntry(ReportWorkOrder item) => item.Status == "Completed"
            && (string.Equals(item.Coordinator?.Trim(), ownCode, StringComparison.OrdinalIgnoreCase)
                || selectableCoordinators.Contains(item.Coordinator?.Trim(), StringComparer.OrdinalIgnoreCase));
        if (IsEntry(order)) return order;
        var parent = order;
        if (!string.IsNullOrWhiteSpace(order.ParentNumber))
        {
            parent = (await ReadRelatedAsync("No", [order.ParentNumber], token)).FirstOrDefault();
            if (parent is null || !string.IsNullOrWhiteSpace(parent.ParentNumber)) return null;
            if (IsEntry(parent)) return order;
        }
        var codes = selectableCoordinators.Append(ownCode).Distinct(StringComparer.OrdinalIgnoreCase);
        var filter = $"Parent_Work_Order_No eq '{Escape(parent.Number)}' and Status eq 'Uitgevoerd' and ("
            + string.Join(" or ", codes.Select(code => $"KVT_Service_Coordinator eq '{Escape(code)}'")) + ")";
        var children = await ReadSourceAsync<ReportWorkOrder>("LVS_MainWorkOrderCard", ReportFields, filter, token);
        return children.Any(child => child.ParentNumber == parent.Number && IsEntry(child)) ? order : null;
    }

    public Task MarkCheckedAsync(string number, ClaimsPrincipal user, CancellationToken token) =>
        ChangeStatusAsync(number, "Checked", user, token);

    private sealed class ApiWorkOrder
    {
        [JsonPropertyName("id")] public Guid Id { get; set; }
        [JsonPropertyName("no")] public string Number { get; set; } = "";
        [JsonPropertyName("status")] public string Status { get; set; } = "";
        [JsonPropertyName("@odata.etag")] public string? ETag { get; set; }
    }

    public async Task ChangeStatusAsync(string number, string status, ClaimsPrincipal user, CancellationToken token)
    {
        if (status is not ("Checked" or "Signed"))
            throw new CoordinatorLookupException("Deze doelstatus wordt niet ondersteund.");
        var order = await GetDetailAsync(number, user, token)
            ?? throw new CoordinatorLookupException("Deze werkorder is niet beschikbaar in jouw werkvoorraad.");
        if (order.Status == status) return;
        if (order.Status != "Completed")
            throw new CoordinatorLookupException($"Alleen een werkorder met status Uitgevoerd kan naar {ReportWorkOrderStatus.Display(status)} worden gewijzigd.");
        var options = configuration.Value;
        var odataRoot = new Uri(options.BaseUrl.TrimEnd('/') + "/");
        if (!odataRoot.AbsolutePath.EndsWith("/ODataV4/", StringComparison.OrdinalIgnoreCase))
            throw new CoordinatorLookupException("De BC BaseUrl moet eindigen op /ODataV4/ om de werkorder-API te bepalen.");
        var apiRoot = new Uri(odataRoot, "../api/logicVision/serviceApp/v2.0/");
        var company = Uri.EscapeDataString(options.Company);
        var lookup = new Uri(apiRoot, $"maintenanceworkorders?company={company}&$select=id,no,status&$top=2&$filter={Uri.EscapeDataString($"no eq '{Escape(order.Number)}'")}");
        var matches = await ReadAsync<ApiWorkOrder>(lookup, token);
        if (matches.Count != 1 || matches[0].Number != order.Number || matches[0].Id == Guid.Empty)
            throw new CoordinatorLookupException("De werkorder kon niet uniek worden gevonden in de LogicVision-API. De status is niet gewijzigd.");
        var apiOrder = matches[0];
        if (apiOrder.Status == status) return;
        if (apiOrder.Status != "Completed")
            throw new CoordinatorLookupException($"De huidige status is {ReportWorkOrderStatus.Display(apiOrder.Status)}. Vernieuw de pagina; de status is niet gewijzigd.");
        if (string.IsNullOrWhiteSpace(apiOrder.ETag))
            throw new CoordinatorLookupException("De werkorder-API heeft geen versiekenmerk teruggegeven. De status is niet gewijzigd.");
        var uri = new Uri(apiRoot, $"maintenanceworkorders({apiOrder.Id:D})?company={company}");
        using var request = new HttpRequestMessage(HttpMethod.Patch, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.ASCII.GetBytes($"{options.Username}:{options.Password}")));
        request.Headers.TryAddWithoutValidation("If-Match", apiOrder.ETag);
        request.Content = JsonContent.Create(new Dictionary<string, string> { ["status"] = status });
        using var response = await http.SendAsync(request, token);
        await BusinessCentralRequestException.EnsureSuccessAsync(response, token);
    }

    private async Task<string> GetOwnCodeAsync(ClaimsPrincipal user, CancellationToken token)
    {
        var email = new[] { ClaimTypes.Email, "email", "preferred_username", ClaimTypes.Upn, "upn" }
            .Select(user.FindFirstValue).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
        if (user.Identity?.IsAuthenticated != true || string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
            throw new CoordinatorLookupException("Je aanmelding bevat geen bruikbaar e-mailadres. Neem contact op met de beheerder.");
        var people = await ReadSourceAsync<SalesPersonCard>("SalesPersonCard", "Code,E_Mail,Blocked,Privacy_Blocked",
            $"E_Mail eq '{Escape(email)}'", token);
        var matches = people.Where(person => string.Equals(person.Email?.Trim(), email, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count != 1)
            throw new CoordinatorLookupException(matches.Count == 0
                ? "Er is geen medewerkerscode gevonden bij jouw e-mailadres. Laat E_Mail op de verkoperskaart in BC controleren."
                : "Er zijn meerdere medewerkers met jouw e-mailadres. Laat dit in BC corrigeren.");
        var person = matches[0];
        if (person.Blocked || person.PrivacyBlocked || string.IsNullOrWhiteSpace(person.Code))
            throw new CoordinatorLookupException("Je medewerkerskaart is geblokkeerd of heeft geen code. Neem contact op met de beheerder.");
        return person.Code.Trim();
    }

    private static string Escape(string value) => value.Replace("'", "''");

    private async Task<List<T>> ReadSourceAsync<T>(string table, string fields, string filter, CancellationToken token)
    {
        var configured = mimirConfiguration.Value;
        if (string.IsNullOrWhiteSpace(configured.ApiKey)) throw new CoordinatorLookupException("De Mímir-API-sleutel ontbreekt.");
        var options = new FinanceOptions { BaseUrl = configured.BaseUrl, Company = configured.Company,
            ApiKey = configured.ApiKey, MaxAgeSeconds = 0 };
        var rows = await new MimirQueryClient(http).ReadAsync<T>(options, table, fields.Split(','), filter, null, token);
        foreach (var order in rows.OfType<ReportWorkOrder>()) order.Status = ReportWorkOrderStatus.Normalize(order.Status);
        return rows;
    }

    private async Task<List<T>> ReadAsync<T>(Uri first, CancellationToken token)
    {
        var options = configuration.Value;
        var result = new List<T>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        Uri? next = first;
        while (next is not null)
        {
            token.ThrowIfCancellationRequested();
            if (next.GetLeftPart(UriPartial.Path) != first.GetLeftPart(UriPartial.Path)
                || next.UserInfo.Length != 0 || !visited.Add(next.AbsoluteUri) || visited.Count > 10000)
                throw new InvalidOperationException("Ongeldige OData-vervolgpagina.");
            using var request = new HttpRequestMessage(HttpMethod.Get, next);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.ASCII.GetBytes($"{options.Username}:{options.Password}")));
            using var response = await http.SendAsync(request, token);
            await BusinessCentralRequestException.EnsureSuccessAsync(response, token);
            var page = await response.Content.ReadFromJsonAsync<Page<T>>(cancellationToken: token)
                ?? throw new InvalidOperationException("Lege OData-response.");
            result.AddRange(page.Value);
            next = string.IsNullOrWhiteSpace(page.Next) ? null : new Uri(next, page.Next);
        }
        return result;
    }
}
