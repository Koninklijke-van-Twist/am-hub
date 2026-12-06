using AMHub.Configuration;
using Microsoft.Extensions.Options;

namespace AMHub.Services.Finance;

public sealed class CorrectiveWorkOrderService(HttpClient http, IOptionsMonitor<FinanceOptions> configuration)
{
    public Task<InvoiceableProject[]> GetAsync(CancellationToken token = default) =>
        new TrialWorkOrderService(http, configuration).GetForTaskCodesAsync(["CO", "ST"], token);
}
