using System.Net.Http.Headers;
using System.Text.Json;
using AMHub.Configuration;

namespace AMHub.Services.Finance;

public sealed class MimirQueryClient(HttpClient http)
{
    public async Task<List<T>> ReadAsync<T>(FinanceOptions options, string table, string[] select,
        string? filter, Func<T, string?>? keySelector, CancellationToken token, int? top = null)
    {
        if (top is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(top));
        var endpoint = new Uri(new Uri(options.BaseUrl.TrimEnd('/') + "/"), "query.php");
        if (endpoint.Scheme != Uri.UriSchemeHttps || endpoint.UserInfo.Length != 0)
            throw new InvalidOperationException("Mímir vereist een HTTPS-adres.");
        var result = new List<T>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Uri? next = null;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var pageNumber = 0; pageNumber < 1000; pageNumber++)
        {
            using var request = new HttpRequestMessage(next is null ? HttpMethod.Post : HttpMethod.Get, next ?? endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
            if (next is null)
            {
                request.Content = JsonContent.Create(new { company = options.Company, table, select,
                    filter, top = top ?? 0, max_age = options.MaxAgeSeconds, route = "odata" });
            }
            using var response = await http.SendAsync(request, token);
            response.EnsureSuccessStatusCode();
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
            var root = json.RootElement;
            if (root.TryGetProperty("error", out _) || !root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Onvolledig Mímir-antwoord.");
            var rows = value.Deserialize<List<T>>()!;
            if (keySelector is not null)
            {
                foreach (var row in rows)
                {
                    var key = keySelector(row);
                    if (string.IsNullOrWhiteSpace(key) || !seen.Add(key))
                        throw new InvalidOperationException("Ongeldige of overlappende Mímir-pagina.");
                }
            }
            result.AddRange(rows);
            string? nextLink = root.TryGetProperty("@odata.nextLink", out var link) ? link.GetString() : null;
            if (string.IsNullOrWhiteSpace(nextLink) && root.TryGetProperty("meta", out var meta)
                && meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("next", out var metaNext))
                nextLink = metaNext.ValueKind == JsonValueKind.String ? metaNext.GetString() : null;
            if (!string.IsNullOrWhiteSpace(nextLink))
            {
                var target = new Uri(request.RequestUri!, nextLink);
                if (target.GetLeftPart(UriPartial.Path) != endpoint.GetLeftPart(UriPartial.Path)
                    || target.UserInfo.Length != 0 || !visited.Add(target.AbsoluteUri))
                    throw new InvalidOperationException("Ongeldige Mímir-vervolgpagina.");
                next = target;
                continue;
            }
            next = null;
            // Without an explicit continuation or guaranteed ordering a cursor based on
            // the maximum key could skip unseen records. Never publish that partial set.
            if (rows.Count == 2000)
            {
                throw new InvalidOperationException("Mímir gaf precies 2000 rijen zonder vervolgpagina; volledigheid kan niet worden vastgesteld.");
            }
            return result;
        }
        throw new InvalidOperationException("Te veel Mímir-vervolgpagina's.");
    }

}
