using AM_Hub.Components;
using AMHub.Services.HubManagement;
using AMHub.Configuration;
using AMHub.Services.BusinessCentral;
using AMHub.Services.ConfigurationRules;
using AMHub.Services.Customers;
using AMHub.Services.Documents;
using AMHub.Services.Pdf;
using AMHub.Services.SalesPersons;
using AMHub.Services.SalesQuotes;
using AMHub.Services.ServiceCoordination;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<CoordinatorSettingsStore>();
builder.Services.AddScoped<CoordinatorSettingsService>();
builder.Services.AddSingleton<CoordinatorReportOverview>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<CoordinatorReportOverview>());

builder.Configuration.AddJsonFile(
    "appsettings.Local.json",
    optional: true,
    reloadOnChange: true);

builder.Services.Configure<BusinessCentralOptions>(
    builder.Configuration.GetSection(
        BusinessCentralOptions.SectionName));

builder.Services.AddHttpClient<IBusinessCentralClient, BusinessCentralClient>(
    (serviceProvider, client) =>
    {
        var options = serviceProvider
            .GetRequiredService<IOptions<BusinessCentralOptions>>()
            .Value;

        client.BaseAddress = new Uri(options.BaseUrl);
        client.Timeout = TimeSpan.FromSeconds(60);
    });

var identity = builder.Services
    .AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
    .AddMicrosoftIdentityWebApp(
        builder.Configuration.GetSection("AzureAd"));

// Keep the existing sign-in usable while the SharePoint client credential is being configured.
if (SharePointReportOptions.HasClientCredential(builder.Configuration))
{
    identity.EnableTokenAcquisitionToCallDownstreamApi().AddInMemoryTokenCaches();
}
builder.Services.Configure<SharePointReportOptions>(builder.Configuration.GetSection("SharePointReports"));
builder.Services.AddScoped<IReportAccessToken, ReportAccessToken>();
builder.Services.AddHttpClient<SharePointReportPdf>(client => client.Timeout = TimeSpan.FromSeconds(60))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(BbAccessService.Policy, policy => policy.RequireAuthenticatedUser().AddRequirements(new BbAccessRequirement()));
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpClient<AMHub.Services.ServiceCoordination.CoordinatorReportService>(client => client.Timeout = TimeSpan.FromSeconds(270))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<FinanceOptions>(builder.Configuration.GetSection("Mimir"));
builder.Services.AddHttpClient<AMHub.Services.Finance.InvoiceableContractService>(client => client.Timeout = TimeSpan.FromSeconds(270))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
builder.Services.AddScoped<AMHub.Services.WorkOrders.WorkOrderDataCache>();
builder.Services.AddSingleton<AMHub.Services.Finance.FinanceContractOverview>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<AMHub.Services.Finance.FinanceContractOverview>());
builder.Services.AddHttpClient<AMHub.Services.Finance.TrialWorkOrderService>(client => client.Timeout = TimeSpan.FromSeconds(270))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
builder.Services.AddSingleton<AMHub.Services.Finance.TrialWorkOrderOverview>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<AMHub.Services.Finance.TrialWorkOrderOverview>());
builder.Services.AddHttpClient<AMHub.Services.Finance.CorrectiveWorkOrderService>(client => client.Timeout = TimeSpan.FromSeconds(270))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
builder.Services.AddSingleton<AMHub.Services.Finance.CorrectiveWorkOrderOverview>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<AMHub.Services.Finance.CorrectiveWorkOrderOverview>());
builder.Services.AddHttpClient<AMHub.Services.Finance.InstallmentService>(client => client.Timeout = TimeSpan.FromSeconds(270))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
builder.Services.AddSingleton<AMHub.Services.Finance.InstallmentOverview>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<AMHub.Services.Finance.InstallmentOverview>());
builder.Services.AddHttpClient("FinanceStaff", client => client.Timeout = TimeSpan.FromSeconds(270))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddSingleton<AMHub.Services.Finance.FinanceStaffDirectory>();
builder.Services.AddSingleton<AMHub.Services.Finance.FinanceStaffSettingsStore>();
builder.Services.AddScoped<AMHub.Services.Finance.FinanceStaffSettingsService>();
builder.Services.AddScoped<AMHub.Services.Finance.FinanceCurrentAssignee>();
builder.Services.AddSingleton<AMHub.Services.HubManagement.HubSwitcherSettingsStore>();
builder.Services.AddScoped<AMHub.Services.HubManagement.HubSwitcherSettingsService>();
builder.Services.AddSingleton<BbAccessSettingsStore>();
builder.Services.AddScoped<BbAccessService>();
builder.Services.AddScoped<IAuthorizationHandler, BbAccessHandler>();
builder.Services.AddSingleton<AMHub.Services.Finance.FinanceBillingCatalogStore>();
builder.Services.AddSingleton<AMHub.Services.Finance.FinanceAssignmentStore>();
builder.Services.AddScoped<AMHub.Services.Finance.FinanceAssignmentService>();
builder.Services.AddHttpClient("FinanceBilling", client => client.Timeout = TimeSpan.FromSeconds(270))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddSingleton<AMHub.Services.Finance.FinanceBillingData>();
builder.Services.AddScoped<AMHub.Services.Finance.FinanceBillingNotesService>();
builder.Services.AddSingleton<AMHub.Services.WorkOrders.CustomerAssignmentCache>();
builder.Services.Configure<AMHub.Services.WorkOrders.WorkOrderOptions>(builder.Configuration.GetSection("WorkOrderCalendar"));
builder.Services.AddHttpClient<AMHub.Services.WorkOrders.WorkOrderCalendar>(client => client.Timeout = TimeSpan.FromSeconds(60))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddScoped<ISalesQuoteService, SalesQuoteService>();
builder.Services.AddScoped<IConfigurationRuleService, ConfigurationRuleService>();
builder.Services.AddScoped<IOfferteDocumentService, OfferteDocumentService>();
builder.Services.AddScoped<IOfferteHtmlRenderer, OfferteHtmlRenderer>();
builder.Services.AddScoped<IOffertePdfService, OffertePdfService>();
builder.Services.AddSingleton<PdfBrowser>();
builder.Services.AddSingleton<PdfAssetCache>();
builder.Services.AddSingleton<PdfRenderCache>();
builder.Services.AddHostedService<PdfBrowserWarmup>();
builder.Services.AddScoped< IAppCustomerService,AppCustomerService>();
builder.Services.AddScoped<ISalesPersonService, SalesPersonService>();



var app = builder.Build();

// Only accept forwarded headers from the default trusted loopback proxies.
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
});

var pathBase = builder.Configuration["ASPNETCORE_PATHBASE"];

if (!string.IsNullOrWhiteSpace(pathBase))
{
    var applicationPathBase = new PathString(pathBase.TrimEnd('/'));
    app.UsePathBase(applicationPathBase);
    // Apache may already have removed the application prefix from the path.
    app.Use((context, next) =>
    {
        if (!context.Request.PathBase.HasValue)
        {
            context.Request.PathBase = applicationPathBase;
        }

        return next(context);
    });
}

app.UseRouting();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

app.UseAntiforgery();

// Styles, scripts and images must load independently of the sign-in flow.
app.MapStaticAssets().AllowAnonymous();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapCoordinatorReportEndpoints();

app.MapGet(
    "/api/offertes/{offerteNummer}/pdf",
    async (
        string offerteNummer,
        bool? download,
        IOffertePdfService pdfService,
        CancellationToken cancellationToken) =>
    {
        var pdf = await pdfService.GenerateAsync(
            offerteNummer,
            cancellationToken);

        if (download == true)
        {
            return Results.File(
                pdf,
                "application/pdf",
                $"Offerte-{offerteNummer}.pdf");
        }

        return Results.File(
            pdf,
            "application/pdf",
            enableRangeProcessing: true);
    })
    .RequireAuthorization();

app.Run();
