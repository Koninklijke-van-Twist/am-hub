using AMHub.Configuration;
using AMHub.Services.ServiceCoordination;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

internal static class CoordinatorSettingsFixture
{
    public static IOptions<FinanceOptions> MimirOptions => Options.Create(new FinanceOptions { BaseUrl = "https://mimir.test/api/", ApiKey = "test", Company = "Test" });
    public static CoordinatorSettingsStore Create(bool seed = true)
    {
        var store = new CoordinatorSettingsStore(new TestEnvironment(), Options.Create(new BusinessCentralOptions
            { BaseUrl = "https://bc.test/ODataV4/", Company = "Test" }), TimeProvider.System);
        if (seed)
            foreach (var code in new[] { "MDM", "RK", "SH", "VBR" }) store.SetAsync(code, true, "test").GetAwaiter().GetResult();
        return store;
    }
    internal sealed class TestEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "checks";
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = Path.Combine(Path.GetTempPath(), "coordinator-settings-" + Guid.NewGuid().ToString("N"));
        public string WebRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
