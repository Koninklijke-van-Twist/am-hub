# F-hub: contractoverzicht via Mímir

De pagina `/f/te-factureren-werk` leest een gedeeld overzicht. Een achtergrondtaak
haalt bij het starten en vervolgens 300 seconden na elke afgeronde verversing
nieuwe gegevens op. De knop Verversen vraagt dezelfde taak om een nieuwe ronde;
bezoeken aan de pagina starten geen extra Mímir-aanvragen.

## Configuratie

Vul in het bestaande, niet ingecheckte `AM-Hub/appsettings.Local.json` de sleutel
in bij `Mimir.ApiKey`. Er is daarvoor een leeg veld toegevoegd. Op de server kan
de sleutel via de omgevingsvariabele `Mimir__ApiKey` worden ingesteld. Een sleutel
met alleen leesrechten volstaat. De browser ontvangt de sleutel niet.

De overige instellingen staan onder `Mimir` in `appsettings.json`:

- `BaseUrl`: `https://sleutels.kvt.nl/mimir/api/`
- `Company`: `Koninklijke van Twist`
- `MaxAgeSeconds`: 300 (toegestane ouderdom van de Mímir-cache)
- `RefreshIntervalSeconds`: 300 (wachttijd tussen volledige verversingen)

Na het invullen van de sleutel kun je de app herstarten of Verversen gebruiken.
De eerste ronde kan nog enkele minuten duren. De laatst opgehaalde tijd is de
afronding van de ronde, niet het wijzigingstijdstip in BC. Door de Mímir-cache,
looptijd en verversinterval kunnen statussen ouder zijn dan vijf minuten.

## Ophaalstrategie

1. POST naar `query.php`, tabel `Onderhoudscontract`, met `Contract_No` en `Description`.
   De kolom Omschrijving toont `Description` van het contract met hetzelfde
   `Contract_No`. Deze omschrijvingen staan in `Descriptions` in de snapshot;
   bij een lege omschrijving of een oudere snapshot verschijnt een streepje.
2. Per groep van maximaal 40 unieke contractnummers een POST voor `AppWerkorders`,
   met `No`, `Contract_No`, `Status`, `Task_Code`, `End_Date` en `Contract_No eq '...' or ...` als filter.
   Werkorders met `Task_Code` gelijk aan `PD` zijn volledig uitgesloten van de
   contractbeoordeling, onderhoudsdatum en prijsberekening. Hun prijsregels worden
   niet opgevraagd. Een contract met uitsluitend PD-werkorders verschijnt niet.
3. Alle aanvragen gebruiken `top: 0`, `max_age: 300` en expliciet `route: odata`.
   Er wordt niet vooraf gefilterd op status of datum.
4. Per contract moeten alle opgehaalde werkorders exact de status `Gecontroleerd` of
   `Geannuleerd` hebben, met minstens één werkorder op `Gecontroleerd`.
   Contracten zonder werkorders of met uitsluitend geannuleerde werkorders verschijnen niet.
5. Datum laatste onderhoud is de hoogste `End_Date` van niet-geannuleerde werkorders
   binnen dat contract. Ontbrekende datums en de BC-nuldatum tellen niet mee; zonder
   geldige datum verschijnt een streepje. De datum wordt naast het contractnummer
   opgeslagen in `LastMaintenanceDates`; bestaande snapshots zonder die datums
   blijven leesbaar en worden bij de volgende succesvolle verversing aangevuld.
6. Alleen voor de niet-geannuleerde werkorders van factureerbare contracten worden
   prijsregels uit `LVS_JobPlanningLinesSub` opgehaald. Dat gebeurt in groepen van
   maximaal 40 werkordernummers, met `top: 0`, en het filter op `Line_Type`:
   `Budget en factureerbaar` of `factureerbaar`. De velden zijn `LVS_Work_Order_No`,
   `Line_Type` en `Unit_Price`. Iedere regel telt één keer mee, ook als verschillende
   regels dezelfde prijs hebben. Aantallen worden niet met de prijs vermenigvuldigd.
   De decimale som per contract staat in `Amounts` in de snapshot en verschijnt
   als Nederlands eurobedrag. Geen regels betekent € 0,00; oude snapshots zonder
   bedrag tonen een streepje totdat een nieuwe ronde slaagt. Bij ontbrekende of
   onverwachte prijsgegevens wordt de hele ronde afgewezen en blijft de vorige
   snapshot behouden.

Dit volgt de contractgerichte strategie uit Lachesis. Voorwaarde is dat alle
contractnummers die relevant zijn ook in `Onderhoudscontract` voorkomen.
Werkorders met een verweesd contractnummer worden via deze strategie niet ontdekt.
De live dekking en de exacte statuswaarden moeten met BC/Mímir worden bevestigd.

Expliciete vervolgpagina's (`@odata.nextLink` of `meta.next`) worden gevolgd binnen
hetzelfde HTTPS-query-endpoint. Een HTTP-fout, ongeldig antwoord, overlappende
pagina of precies 2000 rijen zonder vervolgpagina breekt de ronde af. Er wordt
dan geen gedeeltelijk overzicht gepubliceerd. In tegenstelling tot Lachesis
gebruikt deze implementatie geen maximumsleutel als cursor zonder gegarandeerde
sortering: daarmee zouden ongeziene werkorders kunnen worden overgeslagen.

## Opslag en gebruik

Een geslaagde ronde vervangt atomair het JSON-overzicht onder `App_Data` in de
contentroot. Het bestand is gescheiden per Mímir-URL en bedrijf, wordt niet
ingecheckt of meegepubliceerd, en bevat geen API-sleutel. De server moet schrijfrecht
op die map hebben. Bewaar die map bij deployments als je de snapshot wilt behouden.
Er is één worker per app-instantie; bij meerdere replicas draait elke replica een
eigen worker. De huidige opzet is voor één app-instantie.

Bij een fout blijft het vorige overzicht staan met een waarschuwing. De pagina is
een overzicht en voert geen facturatie uit; controleer actuele BC-statussen vóór
daadwerkelijke facturatie. De gedeelde BC-linkknop vóór het contractnummer opent
pagina 11333015 met filter op `Contract No.`. De losse Link-kolom is verwijderd.
De andere drie tabs en de overige PLACEHOLDER-kolommen blijven zoals eerder afgesproken.

## Proefdraaien en Correctief/Storing

Beide tabbladen tonen één regel per `Job_No`. De eerste aanvraag naar
`LVS_MainWorkOrderCard` selecteert projecten via werkorders met:

- Proefdraaien: `Task_Code eq 'PD' and Status eq 'Gecontroleerd'`.
- Correctief/Storing: `(Task_Code eq 'CO' or Task_Code eq 'ST') and Status eq 'Gecontroleerd'`.

De selectie leest `No`, `Job_No`, `Task_Code`, `Status`. Werkorders zonder ingevuld
`Job_No` selecteren geen project. Meerdere selecterende werkorders op hetzelfde
project leveren één regel op.

Vervolgens worden alle werkorders op die projecten opgehaald, in groepen van
maximaal 40 projectnummers met `Job_No eq '...' or ...`, zonder status- of
 taakcodefilter. Die aanvragen lezen ook `End_Date` en `Bill_to_Customer_No`.
Een ontbrekende selecterende werkorder in het vervolgantwoord breekt de ronde af;
we publiceren dan geen mogelijk onvolledig projecttotaal.

De tabel toont:

- `Job_No` met de BC-knop naar pagina 88, filter `No.` gelijk aan het projectnummer.
- Type werkorder: unieke taakcodes van alle bijbehorende werkorders, gescheiden
  door komma's. CO wordt Correctief, ST Storing, PD Proefdraaien. Overige codes
  blijven als code zichtbaar.
- Datum laatste onderhoud: de hoogste geldige `End_Date` van niet-geannuleerde
  werkorders. Ook andere statussen, zoals Open, tellen mee. Lege en BC-nuldatums
  tellen niet mee; zonder datum verschijnt een streepje.
- Factuurklantnummer: unieke niet-lege nummers van de niet-geannuleerde werkorders,
  gescheiden door komma's als die afwijken.
- Bedrag: som van `Unit_Price` van alle niet-geannuleerde werkorders in het project,
  uitsluitend voor `Budget en factureerbaar` en `factureerbaar`, zonder
  vermenigvuldiging met aantallen. De gedeelde prijslezer leest maximaal 40
  werkordernummers per aanvraag en gebruikt `top: 0`. Geen prijsregels geeft € 0,00.

Een project kan op beide tabbladen verschijnen als het aan beide selecties voldoet.
Eén passende gecontroleerde werkorder volstaat; de overige werkorders hoeven niet
allemaal gecontroleerd te zijn. De gezamenlijke projectgegevens bepalen datum en bedrag.
Zoeken werkt op alle zichtbare kolomwaarden, inclusief typen, datums, bedragen en toegewezen personen.

Elk tabblad heeft een eigen worker, verversknop en snapshot:

- `App_Data/finance-trial-projects-<scope-hash>.json`.
- `App_Data/finance-corrective-projects-<scope-hash>.json`.

De snapshot bevat `Projects` met datum, typen, klantnummers en totaalbedrag. De oude
`finance-*-workorders-*.json` bestanden worden bewaard maar niet als projectoverzicht
geladen. Na de omschakeling is eerst een volledige verversing nodig. Alleen een
volledig geslaagde ronde inclusief projectwerkorders en prijsregels vervangt de
snapshot. Bij een fout blijft de vorige projectversie zichtbaar met een waarschuwing.
Beide workers gebruiken dezelfde Mímir-instellingen en delen de BC-capaciteit.

## Termijnen

Termijnen leest `ContractPlanningsregels` met `Posted_Invoice_No eq ''` via Mímir.
De velden zijn `Description`, `Bill_to_Customer_No`, `Bill_to_Name`,
`Planned_Invoice_Date`, `Invoice_Amount` en `Posted_Invoice_No` (voor de aanvullende controle).
Er geldt geen contract-, taakcode- of datumfilter en `top: 0` vraagt alle regels op.
Iedere regel blijft apart staan, ook als de zichtbare waarden identiek zijn.
Een regel met gevuld factuurnummer wordt niet getoond; ontbreekt dat veld volledig
in het antwoord, dan mislukt de verversing zodat geen onbetrouwbare lijst verschijnt.

De kolommen zijn Beschrijving, Klantnummer, Klant, Geplande Factuurdatum en
Invoice_Amount. Het bedrag wordt als Nederlands eurobedrag weergegeven en numeriek
gesorteerd en gefilterd. Oude snapshots zonder bedrag tonen een streepje tot de
volgende volledige verversing.
Lege waarden en BC-nuldatums verschijnen als een streepje. Alle kolommen hebben
dezelfde sortering en filters; de geplande factuurdatum wordt als datum vergeleken.
Het zoekveld zoekt in alle zichtbare kolomwaarden, inclusief Toegewezen aan.

Een eigen worker bewaart de volledige lijst onder
`App_Data/finance-installments-<scope-hash>.json` met `Lines` in de snapshot. Het
tabblad heeft eigen zoek-, filter- en verversinstellingen. Bij een fout blijft de
vorige lijst staan met een waarschuwing. Deze worker deelt de Mímir-configuratie
en BC-capaciteit met de andere tabbladen.

## Sorteren en kolomfilters

De zoekbalk staat links boven de tabel en doorzoekt alle kolommen. Zoeken is
hoofdletterongevoelig. Bij meerdere woorden moet elk woord ergens in dezelfde rij
voorkomen, eventueel in verschillende kolommen en ongeacht de volgorde. Meerdere
spaties of andere witruimte worden genegeerd. Datums zijn te vinden als `dd-MM-yyyy` en `yyyy-MM-dd`;
bedragen als Nederlandse eurobedragen, met of zonder duizendtallen, of met een
decimale punt. Zoekopdrachten blijven gecombineerd met de kolomfilters en werken
door in het zichtbare totaal en de checkboxselectie.

Elke kolom van de vier F-hub-tabellen heeft een sorteerknop en een plusknop.
Sorteren start oplopend en wisselt daarna tussen oplopend en aflopend. Lege waarden
blijven onderaan. Datums en bedragen gebruiken de oorspronkelijke waarden, niet
de geformatteerde tekst. Andere kolommen worden als tekst vergeleken zonder
onderscheid in hoofdletters. De kolom Factureerbare planningsregels gebruikt het
contractnummer als waarde.

De plusknop opent boven de tabel een formulier met kolom, vergelijking en waarde.
Beschikbaar zijn `=`, `≠`, `>`, `<`, `≥`, `≤`; tekstvelden hebben ook bevat en bevat
niet. Datumvelden gebruiken een datumkiezer. Bedragen kunnen als `1234,56` of
`1234.56` worden ingevuld; Nederlandse bedragen met duizendtallen zijn ook mogelijk
als `1.234,56`. Ongeldige of lege invoer wordt afgewezen.

Toegevoegde filters staan lichtblauw onder de kolomnaam en zijn afzonderlijk te
verwijderen. Alle filters en het bestaande zoekveld moeten tegelijk matchen.
Meerdere filters op dezelfde kolom zijn mogelijk, bijvoorbeeld een datumbereik.
Sortering, filters en open formulieren zijn per tabblad gescheiden en blijven bij
verversen en wisselen tussen tabbladen behouden zolang de pagina open blijft.
Deze functies gebruiken de opgeslagen gegevens en starten geen Mímir-aanvragen.

## Totaalbedrag en plaatsing

Rechtsboven naast de hoofdtitel staat het totaal van de bedragen op het actieve
tabblad. Het gebruikt exact dezelfde gefilterde rijen als de tabel: contractbedragen,
projectbedragen of `Invoice_Amount` bij Termijnen. Zowel zoekopdrachten als
kolomfilters werken door in het totaal. Bij een actieve zoekopdracht of filter
staat er in lichtgrijs `(Gefilterde weergave)` onder. Sorteren wijzigt de som niet.
Geen zichtbare rijen geeft € 0,00. Zonder snapshot of bij ontbrekende prijzen
verschijnt een streepje, zodat geen onvolledig totaal als volledig wordt getoond.

De extra titel en beschrijving boven elke tabel zijn verwijderd. Zoekvelden en
kolomfilterformulieren blijven boven de tabel. De ophaaltijd en de verversknop
staan onderaan, na de tabel en het resultaataantal, en werken op het actieve tabblad.

## Toewijzen aan medewerkers

De kolom Toegewezen aan toont alleen de naam of Niet toegewezen en bevat geen
keuzelijst. Toewijzen, wijzigen en verwijderen werkt uitsluitend via checkboxes
en de actiebalk; voor één regel vink je alleen die regel aan. De medewerkerlijst
komt via Mímir uit `AppSalesPerson` (`Code`, `Name`, `Privacy_Blocked`); `Code` is de
opgeslagen identiteit. Privacy-geblokkeerde medewerkers zijn niet kiesbaar.
Gelijke namen blijven in de actiebalk te onderscheiden door de code naast de naam.
De alleen-lezen naamkolom blijft sortering en filters ondersteunen. De volledige
medewerkerlijst wordt uitsluitend opgebouwd wanneer de actiebalk zichtbaar is.

Checkboxes selecteren regels. De bovenste checkbox selecteert alle rijen die aan
de huidige zoekopdracht en filters voldoen. Alleen bij een selectie verschijnt
een balk met het aantal, een medewerkerkeuze en Toewijzen. Toewijzing verwijderen
is ook beschikbaar voor een selectie. Verborgen regels worden automatisch uit de
selectie verwijderd zodra filters wijzigen. Toewijzen start geen BC-schrijfactie.

Toewijzingen zijn gedeelde, duurzame appgegevens in
`App_Data/finance-assignments-<scope-hash>.json`, gescheiden van alle snapshots.
De server moet op deze map kunnen schrijven. **Behoud en back-up deze bestanden
bij deployments**; ze zijn geen wegwerp-cache. Dit is centrale opslag op de appserver.
Bij meerdere servers moeten zij dezelfde persistente directory delen, of moet
de opslag naar een gedeelde database worden overgezet.

De regelsleutels zijn het contractnummer, het projectnummer, of de echte samengestelde
sleutel van `ContractPlanningsregels`: `Contract_Type`, `Contract_No`,
`Contract_Line_No`, `Line_No`. Die vier velden worden aanvullend opgehaald.
Zo blijven identiek ogende termijnregels afzonderlijk toewijsbaar. Oude snapshots
zonder sleutelvelden blijven zichtbaar; ververs Termijnen om ze toewijsbaar te maken.
Hetzelfde project in Proefdraaien en Correctief/Storing heeft dezelfde toewijzing.

Iedere wijziging bevat de gebruikersidentiteit van de ingelogde wijzigende gebruiker,
het tijdstip, een revisienummer en een auditregel; bulkacties delen een batch-ID.
De server controleert of de geselecteerde regels in de huidige gepubliceerde
overzichten bestaan en of een medewerker nog kiesbaar is. Bulkacties zijn atomair:
als een regel ondertussen door een andere gebruiker gewijzigd is, wordt de hele
actie geweigerd en worden actuele toewijzingen geladen. Verwijderen behoudt een
revisie om overschrijven met verouderde gegevens te voorkomen. Een file-lock en
atomair vervangen voorkomen verloren updates tussen processen op dezelfde opslag.
Een onleesbaar opslagbestand wordt niet als een lege database overschreven.

Open pagina's controleren toewijzingen tijdens de bestaande periodieke verversing,
zodat wijzigingen van collega's zichtbaar worden zonder de Mímir-data opnieuw op
te halen. De medewerkerlijst wordt op de server vijf minuten gedeeld gecachet.

## Facturatieafspraken per servicelocatie

De F-hub-pagina `/f/facturatieafspraken` is bereikbaar via het menu en de startpagina.
Zoeken gebruikt `LVS_MainEntityCard` met `No`, `Description`, `KVT_Address`,
`KVT_City`, `KVT_Post_Code`. Een zoekopdracht heeft minimaal twee tekens; de eerste
50 resultaten worden getoond. Een volledig numeriek locatienummer wordt eerst met
`No eq '...'` opgezocht. Voor tekst worden velden afzonderlijk met `contains`
doorzocht: BC weigert een OR over verschillende velden. Resultaten worden per
locatienummer samengevoegd en alle zoekwoorden moeten lokaal in de rij voorkomen.
Er lopen maximaal twee veldzoekopdrachten tegelijk. Elke veldquery is begrensd op
200 kandidaten; bij afkapping probeert de zoekfunctie een ander zoekwoord of vraagt
om verfijning, in plaats van ten onrechte een lege of volledige lijst te melden.
Dit voorkomt dat de beheerpagina eerst alle servicelocaties moet laden.
Een directe link met `?locatie=<nummer>` opent de locatie.

Naast het zoekveld staan Servicelocatie toevoegen en, alleen voor bevoegde
gebruikers, Afspraaktype toevoegen. De bijbehorende formulieren zijn standaard
verborgen en worden om de beurt getoond: openen van het ene verbergt het andere.
In het locatieformulier worden een servicelocatienummer en afspraaktypen gekozen
en met Servicelocatie opslaan opgeslagen. Bij een bestaande locatie worden de gekozen
typen toegevoegd aan de bestaande afspraken. Zoektekst en handmatige filters
blijven behouden; er wordt na toevoegen geen automatisch filter ingesteld.
Daaronder staat een tabel
met servicelocatienummer, omschrijving en facturatieafspraken met komma's.
Deze gebruikt dezelfde sorteerpijlen, kolomfilters en zoekfunctie als de overige
F-hub-tabellen. Elke afspraak heeft een kruisje om deze direct te verwijderen.
Het plusje aan het einde van de cel opent een dropdown met nog niet gekoppelde
typen; aanklikken slaat meteen op. Er is geen apart bewerkvenster meer.
Alle servicelocaties met gekoppelde afspraaktypen staan hierin.
Nieuwe afspraken bestaan uit één of meer gekozen centrale typen,
zoals Coupa; vrije tekst invoeren is vervallen. Alle aangemelde gebruikers mogen
bestaande typen koppelen en verwijderen. Revisiecontrole voorkomt overschrijven
van gelijktijdige wijzigingen; de selectie blijft behouden bij een conflict.

BB-hub → F-hub → Facturatieafspraken beheert welke BC-medewerkers nieuwe typen
mogen aanmaken. De koppeling naar de ingelogde gebruiker gebruikt dezelfde
SalesPersonCard.E_Mail-controle als Aan mij toegewezen. Bij aanmaken controleert
de server deze rechten opnieuw, onder dezelfde bestandslock als de catalogus.
Zonder geselecteerde beheerders kan niemand nieuwe typen toevoegen.
Bevoegde medewerkers zien op Facturatieafspraken het formulier Nieuw afspraaktype.
Namen zijn maximaal 120 tekens en hoofdletterongevoelig uniek. Na herladen zijn
nieuwe typen voor alle gebruikers beschikbaar.

De nieuwe duurzame opslag is `App_Data/finance-billing-catalog-<scope-hash>.json`.
Hierin staan typen met vaste ID's, beheerderscodes, keuzes per locatie, revisies en
wijzigingshistorie. De oude vrije-tekstafspraken en de opslag daarvan zijn verwijderd.
Eventuele oude `finance-billing-notes-<scope-hash>.json`-bestanden worden niet meer
gelezen. Alleen het catalogusbestand moet bij deployments behouden en geback-upt worden. Schrijfrecht
op App_Data is vereist. File-locks en atomair vervangen voorkomen gedeeltelijke
updates; onleesbare bestanden worden niet leeg overschreven. Er wordt niets naar
BC-memovelden geschreven. Locatiekeuzes bewaren naam en nummer voor de lijst.

In Contract, Proefdraaien en Correctief/Storing komen de facturatieafspraken van
servicelocaties uit de werkorders: `Main_Entity` verwijst naar
`LVS_MainEntityCard.No`; `Main_Entity_Description` is de locatienaam.
Bij contracten tellen PD-werkorders en geannuleerde werkorders niet mee voor deze
koppeling. Bij projecten tellen alle niet-geannuleerde werkorders met hetzelfde
`Job_No` mee. Dubbele locaties binnen een regel worden één keer getoond.

De locaties worden tegelijk met de werkorders opgehaald en in dezelfde snapshots
bewaard. Er zijn geen aanvullende aanvragen naar contractregels nodig.
Oude snapshots zonder locatiegegevens vragen om het overzicht te verversen.
De afspraken zelf worden tijdens de bestaande periodieke controle uit lokale
opslag gelezen: een tekstwijziging behoeft geen volledige BC-verversing.
Bij meerdere locaties worden alle unieke afspraaknamen samengevoegd met komma's,
zonder locatienamen, nummer of uitklapveld. Dubbele afspraken verschijnen eenmaal.
Dezelfde tekst wordt gebruikt voor zoeken en filteren. Ontbrekende afspraken tonen
Geen bijzonderheden vastgelegd; een ontbrekende of mislukte gegevenskoppeling
wordt apart als laden/onbeschikbaar gemeld, niet als een zekere afwezigheid van afspraken.

## Medewerkers beheren via BB-hub

Op `/bb` staan AM-hub, F-hub en SC-hub in het zijmenu. Per hub staan de
beheerpagina's onder elkaar. `/bb/f/te-factureren-werk` bevat
instellingen: een lijst geselecteerde medewerkers, een dropdown met overige
beschikbare `AppSalesPerson`-verkopers en Toevoegen/Verwijderen.
Wijzigingen worden direct centraal opgeslagen op basis van `Code`.

`App_Data/finance-staff-settings-<scope-hash>.json` bevat deze selectie, gescheiden
per Mímir-server en bedrijf. Bewaar dit bestand bij deployments. Een ontbrekend
bestand betekent een lege selectie; onleesbare instellingen blokkeren toewijzen.
De F-hub toont uitsluitend geselecteerde, niet privacy-geblokkeerde verkopers.
Elke toewijzing controleert dit opnieuw op de server. Bestaande toewijzingen
blijven behouden na verwijderen; toewijzingen wissen blijft mogelijk.
De bestaande periodieke controle werkt de keuzelijst bij zonder tabwissels te
blokkeren. BC-verkopers blijven vijf minuten gecachet, de BB-selectie niet.
Onder Facturatieafspraken worden daarnaast de beheerders van afspraaktypen gekozen.
BB-beheer vereist naast aanmelding het recht Toegang tot BB-hub uit Algemene instellingen.

## Controles uitvoeren

`dotnet run --project tests/FinanceChecks -c Release --no-restore`

`dotnet run --project tests/FinanceUiChecks -c Release`

De UI-checks starten een geïsoleerde lokale testpagina en headless Chromium met
uitsluitend synthetische medewerkers en projecten. Ze controleren individuele
toewijzing, gefilterde bulkselectie, ongewijzigde verborgen rijen, gedeelde
projecttoewijzing en bewaren na herladen. Ze benaderen geen live Mímir of BC.

Deze checks gebruiken synthetische HTTP-antwoorden en controleren de contractgroepen,
statusregels, vervolgpagina's, afgekapt resultaat, gedeelde verversing,
foutafhandeling en herstel na een herstart. Ze benaderen geen live BC of Mímir.

## Aan mij toegewezen

De schakelknop naast het zoekveld geldt voor alle vier de tabbladen en combineert
met zoeken en kolomfilters. Het totaal en de bulkselectie volgen de zichtbare rijen.
De ingelogde e-mailclaims worden via Mímir gekoppeld aan SalesPersonCard.E_Mail;
daarna wordt op de bijbehorende Code gefilterd. Er wordt niet op naam gematcht.
Zonder e-mailkoppeling geeft het actieve filter geen rijen en verschijnt een melding.
Nogmaals klikken schakelt het filter uit. De koppeling wordt pas bij inschakelen
opgehaald, zodat pagina openen en tabwissels geen extra BC-aanvraag vereisen.

Aan mij toegewezen wordt in alle tabbladen als standaard lichtblauw filterlabel
onder Toegewezen aan getoond. Het kruisje verwijdert het eigen-toewijzingenfilter
en schakelt de knop uit; handmatige kolomfilters blijven behouden.
