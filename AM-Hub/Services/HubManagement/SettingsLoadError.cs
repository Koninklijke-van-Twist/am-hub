using System.Net;
using System.Text.Json;

namespace AMHub.Services.HubManagement;

public static class SettingsLoadError
{
    public static string Describe(Exception error, bool loadingDirectory) => error switch
    {
        UnauthorizedAccessException when error.Message == "Je hebt geen toegang tot de BB-hub." => error.Message,
        UnauthorizedAccessException when !loadingDirectory => "De app heeft geen toegang tot App_Data. Controleer de lees- en schrijfrechten van de appgebruiker op de server.",
        InvalidDataException when !loadingDirectory => "De opgeslagen instellingen zijn ongeldig voor deze omgeving. Controleer het instellingenbestand in App_Data.",
        IOException when !loadingDirectory => "De instellingenopslag in App_Data is niet bereikbaar of vergrendeld. Controleer de map en schrijfrechten op de server.",
        JsonException when !loadingDirectory => "Een instellingenbestand in App_Data is ongeldig. Controleer het bestand op de server; het wordt niet automatisch overschreven.",
        InvalidOperationException when loadingDirectory && error.Message.Contains("API-sleutel ontbreekt", StringComparison.Ordinal) =>
            "Mimir:ApiKey ontbreekt op de liveomgeving. Configureer deze op de server in appsettings.Local.json of als omgevingsvariabele.",
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } when loadingDirectory =>
            "Mímir weigert toegang tot de medewerkerslijst. Controleer Mimir:ApiKey en de rechten op AppSalesPerson op de server.",
        HttpRequestException when loadingDirectory => "De medewerkerslijst kon niet via Mímir worden geladen. Controleer de bereikbaarheid en Mimir:BaseUrl op de server.",
        OperationCanceledException when loadingDirectory => "Het ophalen van de medewerkerslijst via Mímir duurde te lang. Probeer het opnieuw.",
        _ => loadingDirectory ? "De medewerkerslijst uit Mímir kon niet worden verwerkt. Controleer het serverlog voor de oorzaak."
            : "De opgeslagen instellingen konden niet worden geladen. Controleer het serverlog voor de oorzaak."
    };
}
