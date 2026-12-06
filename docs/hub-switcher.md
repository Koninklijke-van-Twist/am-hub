# Algemene BB-instellingen en hubwisselaar

Op `/bb/algemeen` staat Toegang tot hubwisselaar. Beheer werkt zoals bij de
andere BB-instellingen: geselecteerde medewerkers, een dropdown met overige
AppSalesPerson-verkopers via Mímir en Toevoegen/Verwijderen. Code is de sleutel.
De bestaande aanmeldplicht van de BB-hub blijft van toepassing.

De selectie staat duurzaam in `App_Data/hub-switcher-settings-<scope-hash>.json`,
gescheiden per Mímir-server en bedrijf. Bewaar dit bestand bij deployments.
Ontbrekende instellingen betekenen dat niemand de wisselknop krijgt. Onleesbare
instellingen of een mislukte identiteitskoppeling verbergen de knop.

MainLayout bevat een afzonderlijke interactieve HubSwitcher, zodat de controle
het renderen van de overige pagina niet ophoudt. De knop staat onderaan de
zijbalk en opent links naar AM-hub, F-hub, SC-hub en BB-hub. De ingelogde gebruiker
wordt via diens e-mailclaims gekoppeld aan SalesPersonCard.E_Mail en Code. De
selectie wordt opnieuw gecontroleerd bij openen van het menu. Een gewijzigde
selectie wordt bij de volgende paginalaad gebruikt. De links volgen de base-URL
van de applicatie en werken daardoor ook onder ASPNETCORE_PATHBASE.

Deze instelling bepaalt de zichtbaarheid van de navigatiefunctie. De bestaande
authenticatie en toegang tot de afzonderlijke hubs blijven gelden.

## Toegang tot BB-hub

Op Algemene instellingen staat een afzonderlijke selectie Toegang tot BB-hub.
Alleen geselecteerde medewerkers mogen `/bb` en de onderliggende routes bezoeken.
De policy BbHubAccess controleert dit server-side; de router gebruikt dezelfde
policy. Wijzigingen aan BB-instellingen controleren het recht opnieuw, zodat een
bestaande sessie na intrekken geen instellingen meer kan wijzigen. Gebruikers
kunnen zichzelf zonder bestaand BB-recht geen toegang geven. De hubwisselaar
biedt BB-hub alleen aan als de gebruiker ook BB-toegang heeft.

Lars Lissenberg, Code LL, e-mail llissenberg@kvt.nl is altijd opgenomen en niet
verwijderbaar. Zijn authentieke ingelogde e-mailadres geeft toegang zonder een
Mímir- of bestandslezing, ook als die diensten tijdelijk niet beschikbaar zijn.
Alle andere medewerkers worden via ingelogd e-mailadres en BC-code gekoppeld;
alleen de naam Lars Lissenberg of code LL is geen geldige inlogidentiteit.

De extra selectie staat in `App_Data/bb-access-settings-<scope-hash>.json` en moet
bij deployments behouden blijven. Zonder bestand heeft alleen Lars toegang.

## Snelheid van de hubwisselaar

FinanceCurrentAssignee onthoudt een geslaagde e-mail/BC-codekoppeling binnen de
huidige Blazor-circuitscope. Hubwissel- en BB-controles delen deze koppeling.
Gelijktijdige aanvragen worden samengevoegd. De sleutel omvat de vertrouwde
identiteitsclaims en Mímir-configuratie; een andere identiteit of configuratie
veroorzaakt een nieuwe lookup. Resultaten worden niet tussen gebruikerssessies
gedeeld, fouten worden niet gecachet. De klik op de hubwisselaar controleert de
actuele lokale rechten zonder opnieuw Mímir te benaderen. Een nieuwe volledige
paginalaad maakt een nieuwe scope en haalt de koppeling zo nodig opnieuw op.
