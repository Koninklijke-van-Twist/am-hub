# Hubs en SC-rapporten

Applicatieroutes: `/am/`, `/sc/` en `/f/`. De F-Hub bevat voorlopig alleen de gezamenlijke layout met eigen naam en geen functies. Er is geen hubwisselaar. Bestaande AM-routes blijven als alias werken; de navigatie gebruikt voortaan `/am/...`.

Deze routes zijn relatief aan de ingestelde `ASPNETCORE_PATHBASE`. Met de bestaande productieprefix `/dotnet/am-hub` is de SC-Hub dus `/dotnet/am-hub/sc/`. Publicatie direct op `/sc/`, `/am/` en `/f/` vereist een overeenkomstige reverse-proxy- en aanmeldconfiguratie; die wordt niet door deze codewijziging aangepast.

## Gegevens

De SC-Hub koppelt het e-mailadres uit dezelfde Entra-claims als de AM-kalender aan `SalesPersonCard.E_Mail`. Precies één niet-geblokkeerde kaart met een code is vereist, ook bij het bekijken van een andere coördinator. Het filter staat standaard op Mijn rapporten (de eigen code). Daarnaast kunnen uitsluitend de codes gekozen worden die in BB-hub → SC-hub → Rapporten zijn toegevoegd. Zonder ingestelde codes blijft alleen Mijn rapporten beschikbaar. De server valideert deze keuzelijst en filtert de Mímir-aanvraag en de ontvangen resultaten op de gekozen code. Wisselen van coördinator laadt opnieuw.

De SC-hub leest werkorders en medewerkers via Mímir (`Mimir:BaseUrl`, `ApiKey` en
`Company`, dezelfde configuratie als de F-hub). Kleine live leescontroles bevestigen
dat `LVS_MainWorkOrderCard` alle gebruikte velden bevat en `SalesPersonCard` de
velden `Code`, `E_Mail`, `Blocked` en `Privacy_Blocked` aanbiedt.
De startquery naar `query.php` gebruikt `route: odata`, `top: 0` en `max_age: 0`:

```text
$filter=Status eq 'Uitgevoerd' and KVT_Service_Coordinator eq '<gekozen of eigen code>'
$select=No,Parent_Work_Order_No,Task_Code,Task_Description,Resource_Name,Start_Date,Status,KVT_Service_Coordinator,KVT_URL_Workorder_Report_PDF
```

Alle vervolgpagina's worden gevolgd, uitsluitend op hetzelfde endpoint en zonder redirects. De resultaten worden aanvullend gecontroleerd op status en coördinator, en ontdubbeld op werkordernummer. Er is geen datumfilter: ook oude uitgevoerde werkorders blijven zichtbaar.

De Nederlandse Mímir-status wordt bij het lezen intern vertaald: Uitgevoerd naar
Completed, Gecontroleerd naar Checked, Ondertekend naar Signed, Vrijgegeven naar
Released en Geannuleerd naar Canceled. De interne statusacties blijven Engelse API-waarden gebruiken; de interface,
zoekfunctie, sortering, knoppen en meldingen tonen Nederlandse statussen. Onbekende statussen worden behouden
en geven geen Completed-rechten. `max_age: 0` geldt ook voor identiteit, familie
en detailcontrole: een statuswijziging blijft zo niet achter in de Mímir-cache.
Dit kiest actuele gegevens boven hergebruik van de vijfminutencache van de F-hub.
API-lookup, versiecontrole en PATCH voor Checked/Signed blijven rechtstreeks via
de LogicVision-API in BC lopen; er worden geen live statuswijzigingen getest.

De bovenstaande query vormt de startselectie. Van geselecteerde children worden de directe parents opgehaald op `No`; van alle zo gevonden parents en geselecteerde parents worden alle directe children opgehaald op `Parent_Work_Order_No`. Deze aanvullende queries hebben geen status- of coördinatorfilter. De service gebruikt groepen van maximaal 30 nummers per aanvraag en volgt de vervolgpagina's. Kleinkinderen worden niet opgehaald. Ontbrekende parents of een parent die zelf een parent heeft geven een melding, zodat geselecteerde children niet stilzwijgend verdwijnen.

De lijst toont standaard uitsluitend regels met een leeg `Parent_Work_Order_No`. Klikken op een parentregel of de uitklapknop toont diens directe children, ingesprongen onder de parent. Het werkordernummer blijft een afzonderlijke link naar de rapportdetails. De statuskolom toont de BC-status van elke regel en kan gesorteerd en doorzocht worden. Zoeken op een child houdt de parent zichtbaar en klapt de familie open. Sorteren behoudt de parent-childgroepering; er is geen paginalimiet.

Datum toont voorlopig `Start_Date`, standaard aflopend gesorteerd. Alle werkorders die aan de filters voldoen worden op één pagina getoond, zonder paginalimiet. Zoeken en sorteren gebruiken de geladen gegevens en doen geen nieuwe BC-aanvragen. Openen en Vernieuwen laden actuele BC-gegevens. Prerendering is voor het overzicht uitgeschakeld om dubbele aanvragen te voorkomen.

Het werkordernummer opent de detailpagina `/sc/werkorders/{nummer}`. Links staan taak, omschrijving, monteur, startdatum en coördinator; rechts staat de PDF-viewer. De desktopindeling gebruikt de resterende schermhoogte. Op mobiele schermen worden de gegevens boven het rapport geplaatst. De knop Open in SharePoint gebruikt de gevalideerde BC-link. Ontbrekende rapporten blijven zichtbaar met een melding. Deze versie wijzigt geen BC-statussen.

## PDF-weergave

De rapportpagina's worden met lokaal gehoste Mozilla PDF.js 6.5.438 gerenderd, zonder iframe of browserwerkbalk. De eigen bediening biedt Vorige/Volgende, paginabereik, zoomen en Hele pagina. Standaard passen de volledige pagina's binnen de beschikbare breedte én hoogte, zonder intern scrollen. Twee pagina's worden alleen getoond als beide op de beschikbare hoogte naast elkaar passen en er minimaal 920 pixels netto paginaruimte is. Daarbij worden de daadwerkelijke paginaverhoudingen meegenomen. De viewer meet zijn eigen ruimte, zodat het hubmenu, de werkordergegevens en de werkbalk worden meegerekend. Zowel breedte- als hoogtewijzigingen herschalen het rapport. Bij handmatig inzoomen kan scrollen nodig zijn; Hele pagina herstelt de passende weergave. Bij de laatste oneven pagina wordt geen lege tweede pagina toegevoegd. Bij omschakelen naar twee pagina's blijft de huidige pagina onderdeel van het getoonde paar.

Alleen de zichtbare één of twee pagina's worden gerenderd, met een begrensde canvasresolutie en een tekstlaag voor tekstselectie. De PDF wordt eenmaal per bezoek opgehaald bij het bestaande beveiligde endpoint; bladeren, zoomen en resizen blijven lokaal. De library en worker staan onder `wwwroot/lib/pdfjs`, inclusief licentie, lettertypen en aanvullende renderbestanden. Er is geen externe CDN of nieuwe SharePoint-toestemming nodig.

## SharePoint REST en aanmelden

De server haalt de PDF op via `GetFileByServerRelativePath(decodedUrl=@path)/$value`, met het pad uit `KVT_URL_Workorder_Report_PDF`. De URL moet HTTPS gebruiken en binnen de ingestelde site vallen; alleen PDF-paden worden geaccepteerd. OData-parameters worden gequote en geëncodeerd, ook bij spaties, apostroffen, procenttekens en hekjes in bestandsnamen. Redirects worden niet gevolgd. Het toegangstoken verlaat de server niet.

De Entra-appregistratie moet SharePoint **delegated** `AllSites.Read` hebben, inclusief de benodigde toestemming. De ingelogde gebruiker moet zelf leesrechten op het bestand hebben. De server vraagt de scope `https://kvtnl.sharepoint.com/AllSites.Read` aan. Graph-rechten vervangen deze SharePoint-rechten niet.

Voor tokenverwerving is een geldig client secret of certificaat nodig voor dezelfde appregistratie. Stel dit veilig in als `AzureAd:ClientSecret`, bijvoorbeeld via omgevingsvariabele `AzureAd__ClientSecret`, of gebruik de door Microsoft.Identity.Web ondersteunde `AzureAd:ClientCredentials`-certificaatconfiguratie. Geen geheime waarden in de repository opslaan. **Herstart de applicatie na het configureren van de credential.** Tokenverwerving wordt alleen bij de start ingeschakeld wanneer een credential aanwezig is; de bestaande aanmelding blijft zonder credential beschikbaar.

Bij ontbrekende credentials toont de detailpagina een configuratiemelding met Open in SharePoint als alternatief. Als toestemming, heraanmelding of een nieuwe tokensessie nodig is, verschijnt Aanmelden voor SharePoint. Deze start de OIDC-aanmelding en keert terug naar dezelfde detailpagina. Tokens worden server-side in het geheugen bewaard; na een herstart kan heraanmelden nodig zijn. Bij meerdere applicatie-instanties is een gedeelde token-cache nodig.

Optionele niet-geheime instellingen:

```json
"SharePointReports": {
  "SiteUrl": "https://kvtnl.sharepoint.com/sites/BCDocumentRepository",
  "MaxPdfMegabytes": 40
}
```

De PDF wordt pas opgehaald wanneer de detailpagina de viewer laadt. Het beveiligde endpoint `/sc/werkorders/{nummer}/rapport.pdf` bepaalt de werkorder en bestandslink opnieuw via Mímir. Het controleert de eigen medewerkerskaart en of de werkorder zelf Completed is voor de eigen code of een in de BB-hub ingestelde coördinatorcode, of tot een directe parent-childfamilie met zo'n Completed-werkorder behoort. Daardoor zijn ook de zichtbare familieleden met andere statussen te openen. Niet-gerelateerde werkorders blijven uitgesloten; de relatie wordt bij elke aanvraag opnieuw gecontroleerd. Een willekeurige URL kan niet worden meegegeven. Het bestand wordt met een groottebegrenzing in het geheugen gelezen, op een PDF-header gecontroleerd en als `application/pdf` inline aangeboden met ondersteuning voor range requests. Geen permanente kopieën of gedeelde PDF-cache; responses bevatten `private, no-store`.

## Controle

```text
dotnet run --project tests/CoordinatorChecks -c Release -p:NuGetAudit=false
dotnet run --project tests/SharePointChecks -c Release -p:NuGetAudit=false
dotnet run --project tests/SharePointChecks -c Release --no-build -- --http
dotnet run --project tests/SharePointChecks -c Release --no-build -- --viewer
```

De controles gebruiken gesimuleerde Mímir-, BC-API- en SharePoint-responses en controleren identiteit, OData-filters, vervolgpagina's, oude achterstand, gebruikersscheiding, detailtoegang, REST-paden, PDF-inhoud, foutafhandeling, groottebegrenzing en ontbrekende credentials. De HTTP-controle start tijdelijk een lokale testserver en controleert aanmeldplicht, de PDF-response, range requests, foutstatussen en de URL-prefix. De viewercontrole gebruikt een synthetische PDF en Chromium via de bestaande Playwright-installatie, test één/twee pagina's, bladeren, een oneven laatste pagina, tekstlaag, resizen, zoomen, één PDF-aanvraag en foutmeldingen. Screenshots staan in `.artifacts/viewer`. Voor een volledige acceptatiecontrole blijven een echte Entra-aanmelding, BC-gegevens en SharePoint-toegang nodig.

## Servicecoördinatoren beheren

Op `/bb/sc/rapporten` staan geselecteerde medewerkers met Verwijderen en een
dropdown met beschikbare BC-verkopers (AppSalesPerson via Mímir) met Toevoegen.
De unieke sleutel is Code. De keuze wordt centraal bewaard in
`App_Data/sc-coordinator-settings-<scope-hash>.json`, apart van F-hub-instellingen
en per BC-server/bedrijf. Bewaar dit bestand bij deployments. Zonder bestand is
de extra keuzelijst leeg; onleesbare instellingen worden niet stilzwijgend gereset.

Rapporten leest de instelling bij laden, wisselen en Vernieuwen. Een verdwenen
selectie valt terug op Mijn rapporten. De server controleert de actuele selectie
opnieuw voor de werkvoorraad, detailpagina, PDF en statuswijzigingen. De bestaande
controle op een unieke, niet-geblokkeerde eigen BC-medewerkerskaart blijft gelden.

## Kolomfilters en zoeken

Rapporten gebruikt dezelfde FinanceTableHeader, FinanceTableFilterForm en
FinanceTableState als de F-hub: sorteerpijlen, plusjes per kolom, vergelijkingen
en verwijderbare lichtblauwe filterlabels. Datums worden als datum vergeleken;
statusfilters en sortering gebruiken de Nederlandse statusnamen. De BC-linkkolom
blijft een aparte actie zonder filter. Losse zoekwoorden moeten allemaal voorkomen.

Alle filters en de zoektekst gelden tegelijk per werkorder. Een parent blijft
zichtbaar wanneer deze zelf of een directe child overeenkomt. Tijdens filteren
klapt de familie automatisch open en worden uitsluitend overeenkomende children
getoond; de parent kan als context zichtbaar blijven zonder zelf te voldoen.
Sorteren behoudt de familie-indeling. Zonder filters werkt handmatig uitklappen.
Bij openen wordt geen automatisch datumfilter toegevoegd. Datumfilters kunnen handmatig worden ingesteld en verwijderd.

## Achtergrondopslag van de rapportentabel

De lijst wordt per geautoriseerde serviceco�rdinator bewaard in
`App_Data/sc-reports-<scope-hash>.json`, gescheiden per M�mir-server, bedrijf en
co�rdinatorcode. Deze bestanden vallen onder de bestaande App_Data-uitsluitingen
in Git en de deploymentpipeline. Ze bevatten alleen volledig opgehaalde families.
Een verse opgeslagen lijst wordt direct getoond; de eerste opbouw gebeurt op de
achtergrond. Meerdere bezoekers delen ��n verversing. Er lopen maximaal twee
co�rdinatorverversingen tegelijk. Het interval gebruikt Mimir:RefreshIntervalSeconds
(standaard 300 seconden, minimum 60). Vernieuwen start een gedeelde achtergrondronde
zonder de bestaande tabel te vervangen door een laadscherm voor alle werkorders.

De tabel toont het laatste volledige ophaalmoment in Nederlandse tijd en geeft
achtergrondverversing of mislukte verversing aan. Bij fouten blijft de vorige
volledige lijst beschikbaar. Filteren, zoeken, sorteren en familie-uitklappen
gebeuren lokaal. Verkopernamen laden apart en blokkeren de tabel niet.

Voor het tonen van een lijst wordt de eigen medewerkerskaart nog steeds actueel
via M�mir gecontroleerd. De BB-selectie wordt opnieuw gelezen; het intrekken van
een geselecteerde co�rdinator wordt tijdens de bestaande pagina gevolgd en zet de
pagina terug naar Mijn rapporten. Detailpagina, PDF-toegang en status-API gebruiken
uitsluitend actuele controles en lezen nooit uit deze lijstcache.

De SC-werkorderaanvragen bevatten ook KVT_Report_Status en KVT_Status_Purchase_Order.
Deze tekstvelden worden als Rapport status en Inkooporder status getoond in de
tabel en de detailpagina. Tabelzoekfunctie, sorteren en kolomfilters nemen beide
velden mee. Lege waarden worden als een streepje getoond. De waarden blijven
losstaan van de gewone werkorderstatus. Snapshots bewaren beide velden; een oud
overzicht krijgt ze na de volgende volledige achtergrondverversing of Vernieuwen.
