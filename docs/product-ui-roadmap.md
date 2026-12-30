# SCDMS — product-, UX- en techniekroadmap

> Status: voorgesteld plan op basis van repository- en documentatieonderzoek  
> Datum: 3 december 2026  
> Scope: **.NET 11 / C# 15 en SharpCoreDB 2.3.22 voor de lokale engine/provider en netwerkclient**; de Aspire-hostintegratie staat op 2.3.22 met `Aspire.Hosting` 17.0.2. De serverimage is 2.3.22; de gRPC-metadata is tegen de 2.3.17-image geverifieerd (ServerProbe: 22 checks groen) en ongewijzigd in 2.3.18–2.3.22; de 2.3.12–2.3.17-pakketten zijn drop-in (2.3.12 ruimt `DisposeAsync` van directory-databases op, #663; 2.3.13 dicht GHSA-86xv/GHSA-64x6, vergrendelt één proces per database op beide opslaglayouts (#675), voegt read-only open, `DatabaseProbe.Identify` en schema-collecties toe; 2.3.14/2.3.15 zijn performance-follow-ups, waaronder de append-only record read cache; 2.3.16 lost quoted identifiers in DDL/DML op (#778) en brengt SQLite-pariteit plus PostgreSQL-wire-catalogqueries (#868); 2.3.17 rondt het schema- en metadatacontract af (#874: schema-gekwalificeerde namen, sequences, computed- en identitykolommen, gedeclareerde constraintnamen, ALTER TABLE ADD/DROP CONSTRAINT) en verwijdert de embedded WebAdmin-portal uit de server; 2.3.18 voegt de opt-in multi-writer engine (ConcurrencyMode.MultiWriter, MVCC store, requirement R-CW / issue #917) en de PostgreSQL-wire feature pass (advisory locks, LISTEN/NOTIFY, row-level security policies, SKIP LOCKED in CTEs) toe; 2.3.19 draagt ConcurrencyMode door de ADO.NET-provider, legt de multi-writer layout vast (mvcc.layout) en fixt de single-file flush-race (#921); 2.3.20 laat transacties op de MVCC store lopen voor elk embedded entry point, weigert een single-writer directory als MultiWriter (met `DatabaseFactory.ConvertToMultiWriter`) en maakt transacties crash-atomic (#926–#929); 2.3.21 maakt transactieherstel crash-atomic op beide layouts (#930) en voegt covering-index-INCLUDE-DDL toe (#931); 2.3.22 normaliseert SQL-comments en trailing puntkomma's, laat DDL in transacties meelopen, verenigt unique-key/WHERE/SELECT-paden (#1092–#1105), voegt SQL/JSON en EF Core 11-pariteit toe en dicht de PostgreSQL-wire-veiligheidsbevindingen (GHSA-7fhm-ff59-2gx2, GHSA-xxm7-gph5-rvqp, GHSA-fp84-x53p-3jgg)). Servertransacties en server-editing werken (SharpCoreDB 2.3.3), een verdwenen client geeft zijn opslagtransactie vrij (2.3.5, #563), een netjes gesloten client beëindigt haar sessie direct (2.3.6, #566) en 2.3.7 levert views plus FK/CHECK-metadata en round-trip-DDL (#570, #574); 2.3.9 persisteert die catalogus, zodat CHECK-constraints, views, procedures en gedeclareerde indexen een heropen overleven. Runtimefuncties via expliciete capability detection.
> Uitvoering: .NET 11 / SharpCoreDB 2.3.22 (lokaal, client en serverimage; Aspire-hostintegratie 2.3.22; schema- en metadatacontract sinds 2.3.17) / Aspire 17.0.2; xUnit-v3, Stryker (85,82%, break 85%), Chromium/Firefox/WebKit-E2E, capabilitycontract, performancebaseline, de async Studio-shell (`/studio`), parity voor querytabs/saved queries/history/virtualized grid, multi-connection registry, volledige gespoolde CSV/JSON-exports, Safe Mode, keyboard-first command palette, een live Object Explorer/Open Anything (tabellen, views én procedures), een Data-activiteit met staged cel-/rijbewerking, typed filters, offset-paging en insert-rijen, een table designer voor nieuwe tabellen met live DDL-preview, SQL-dialectprofielen (Native/SQLite/PostgreSQL/T-SQL) en SQLite-rowidmodus per lokale connectie, generated columns en identitykolommen (metadata, table designer, read-only grid en SQL-export), sequences (metadata, MCP en SQL-export), en backup/restore (lokaal via `DatabaseFactory.CreateBackup`, server via de getypeerde client) zijn groen. De lokale providertransactiecanary draait weer; servertransacties en server-editing werken (SharpCoreDB 2.3.3) en de 2.3.11-server geeft de transactie van een verdwenen of netjes gesloten sessie vrij (#563, #566). De schema/DDL-werkstroom leunt nu op echte FK/CHECK-metadata en de round-trip-DDL (#570, #574); de enginepersistentie van CHECK-expressies, views, procedures en gedeclareerde indexen is sinds 2.3.9 geregeld, dus een heropen kost geen metadata meer.

## 1. Besluit in één alinea

Maak van SCDMS **de snelle, veilige en visueel rustige SharpCoreDB-werkplek voor .NET-ontwikkelaars en databasebeheerders**: de objectverkenner en script-first kracht van SSMS, de editor- en navigatiekwaliteit van DataGrip, de eenvoud en veiligheid van TablePlus, en eigen studios voor analytics, vector search, graph/GraphRAG en time-series. Bouw geen losse desktop- of SPA-herschrijving, maar evolveer de bestaande Razor Pages-applicatie naar een modulaire shell met TypeScript-werkplekken, API-services en een gedeelde local/gRPC-capabilitylaag.

## 2. North Star en afbakening

**North Star:** van verbinding tot betrouwbaar antwoord of beheeractie met zo min mogelijk contextwissels, volledige toetsenbordbediening en zonder verrassende schrijfacties.

### Primaire gebruikers

1. **.NET-ontwikkelaar:** database openen, schema begrijpen, query schrijven, gegevens controleren en SharpCoreDB-functies in code overnemen.
2. **Data-/AI-engineer:** aggregaties, embeddings, vectoren, grafen en hybride retrieval uitproberen zonder eerst alle API's uit het hoofd te kennen.
3. **Beheerder:** gezondheid, opslag, beveiliging, transacties, onderhoud en herstel beheren met duidelijke impact en auditinformatie.

### Belangrijkste taken

- Verbinden met een lokale directory/`.scdb` of een externe gRPC-server.
- Objecten vinden, bekijken, scripten en veilig wijzigen.
- SQL schrijven, selecties uitvoeren, annuleren, meerdere resultsets vergelijken en exporteren.
- Rijen filteren en bewerken via een controleerbare changeset.
- Een columnar analyse, vectorzoekactie of graph traversal samenstellen en de gegenereerde SQL/API-code inspecteren.
- Serverstatus, beveiliging en onderhoud begrijpen zonder losse runbooks te reconstrueren.

### Niet in de eerste releases

- Een universele client voor andere databaseproducten.
- Een volledig mobiele beheerervaring; mobiel is later hooguit read-only.
- Natural-language/AI-querygeneratie als kernfunctie. Eerst deterministische builders, uitleg en codepreview.
- Een UI voor elk optioneel SharpCoreDB-pakket. Event Sourcing, CQRS, Distributed en Sync volgen op gebruikersvraag.
- Een visuele schema-editor of ER-diagram voordat metadata en DDL betrouwbaar zijn.

## 3. Huidige basis en belemmeringen

### Verplichte platformbaseline

- Alle SCDMS-projecten — app, Aspire Hosting, AppHost, tools en nieuwe tests — targeten **`net11.0` met C# 15**.
- De lokale core/provider en netwerkclient gebruiken de **2.3.22-release**: de metadata-, transactie-, paging- en sortfixes uit issue #546, de serverfixes uit #550/2.3.3, de #563-sessiefix, de #566-sluitfix, de #570/#574-metadata-uitbreidingen (views, FK/CHECK, round-trip-DDL), de 2.3.9-cataloguspersistentie, de 2.3.12–2.3.16-fixes (schone `DisposeAsync` #663, GHSA-86xv/GHSA-64x6, één proces per database #675, `DatabaseProbe.Identify`, schema-collecties, parameter-evaluatie #674, de record read cache en quoted identifiers in DDL/DML #778 met SQLite-pariteit en PostgreSQL-wire-catalogqueries #868), 2.3.17's volledige metadatacontract (#874: schema-gekwalificeerde namen, sequences, computed- en identitykolommen, gedeclareerde constraintnamen, ALTER TABLE ADD/DROP CONSTRAINT) plus de single-file duurzaamheidsfixes (#899, #903–#906), 2.3.18's opt-in multi-writer engine (ConcurrencyMode.MultiWriter, MVCC store, requirement R-CW / #917) en PostgreSQL-wire feature pass, 2.3.19's provider-`ConcurrencyMode` (pool keys op de modus, single-file geweigerd), multi-writer layout-marker (`mvcc.layout`; een single-writer open van een multi-writer directory wordt geweigerd) en single-file flush-race-fix (#921), en 2.3.20's MVCC-transacties voor elk embedded entry point (ADO.NET `BeginTransaction`, SQL `BEGIN`, engine-API, EF Core; #927, #929), layout-guard tegen een single-writer directory als MultiWriter met `DatabaseFactory.ConvertToMultiWriter` (#926), crash-atomic transacties (#928) en de single-file flush-tail-fix. 2.3.21 maakt transactieherstel crash-atomic op beide layouts (#930), voegt covering-index-INCLUDE-DDL toe (#931) en laat gegroepeerde ORDER BY NULLS FIRST|LAST en COLLATE lezen; 2.3.22 normaliseert SQL-comments en trailing puntkomma's, laat DDL in transacties meelopen, verenigt unique-key/WHERE/SELECT-paden over beide layouts (#1092–#1105), voegt SQL/JSON en EF Core 11-pariteit toe en dicht de PostgreSQL-wire-veiligheidsbevindingen (TLS/wachtwoord, SCRAM-SHA-256, RBAC/RLS: GHSA-7fhm-ff59-2gx2, GHSA-xxm7-gph5-rvqp, GHSA-fp84-x53p-3jgg). De serverimage is eveneens 2.3.22. De Aspire-hostintegratie staat op **2.3.22** met `Aspire.Hosting` **17.0.2**. Servermode is tegen 2.3.17 geverifieerd (het metadata-contract is ongewijzigd in 2.3.18–2.3.22); servertransacties en server-editing werken, een verwijderde of gesloten sessie geeft haar opslagtransactie vrij en de capabilitycontracten documenteren de semantiek. Geen mixed .NET 10-/SharpCoreDB 2.0-configuraties.
- `global.json`, CI, Docker-images, installateurs, containers en release-artefacten gebruiken .NET 11. De migratie van de oude `net10.0`- en 2.0.0.3-pins is uitgevoerd.
- Runtimecapabilities blijven nodig voor local/server, storage mode, read-only en optionele extensies, ook als iedereen dezelfde platformversie gebruikt.

### Sterke uitgangspunten

- Local-first, cross-platform en eenvoudig te installeren; dezelfde applicatie ondersteunt Docker en Aspire.
- Lokale directory- en single-file databases plus externe gRPC-verbindingen.
- Bestaande SQL-tabs, parameterondersteuning, historie, snippets, command palette, transacties en exports.
- HTTPS, strikte CSP/SafeWebCore-headers en geen wachtwoordpersistentie in recente profielen.
- Een herkenbare SSMS-indeling met explorer, editor, resultaten en statusbalk.

### Knelpunten die eerst structureel moeten worden opgelost

- `Pages/Index.cshtml` en `Index.cshtml.cs` vormen samen een grote, sterk gekoppelde applicatie met veel volledige POST/render-cycli.
- De SQL-editor is een `textarea` met syntaxmirror, zonder schema-aware completion of betrouwbare diagnostics.
- Alleen het laatste resultaat van een batch blijft over; cellen worden naar strings omgezet en de HTML-tabel wordt volledig opnieuw gerenderd.
- Eén actieve verbinding per browsersessie belemmert vergelijken en werken over omgevingen heen.
- DDL is niet langer standaard “approximate”: sinds 2.3.7 levert de engine een round-trip `CREATE TABLE` plus FK/CHECK-metadata (#574), en sinds 2.3.9 worden CHECK-expressies, views, procedures en gedeclareerde indexen in de catalogus gepersisteerd, dus een heropen laat de metadata intact.
- CSV-import gebeurt via geplakte inhoud en gegenereerde inserts; dat schaalt niet naar echte importworkflows.
- De oplossing heeft unit-, integratie-, mutatie- en cross-browser E2E-tests, maar de browserdekking beperkt zich nog tot de kernflow.

## 4. Benchmark: overnemen, niet klonen

| Product | Wat SCDMS moet overnemen | Wat SCDMS moet vermijden |
|---|---|---|
| [SSMS](https://learn.microsoft.com/en-us/ssms/sql-server-management-studio-ssms) | Object Explorer, “Script as”-acties, designers naast SQL, administratie en execution plans | Zware dialogen voor kleine taken, diepe menu's en verouderde visuele dichtheid |
| [DataGrip](https://www.jetbrains.com/datagrip/features/) | Schema-aware editor, inspections, snelle navigatie, data-editor, Local History en resultsetvergelijking | Algemene IDE-complexiteit voor incidentele gebruikers |
| [TablePlus](https://tableplus.com/) | “Open anything”, inline editing met review, filters, streaming results, tabs en connection Safe Mode | Alle functies tegelijk en zonder hiërarchie tonen |
| [DBeaver](https://dbeaver.com/docs/dbeaver/) | Datatransport, schema compare, metadata, sessiebeheer en professionele exports | Een overvolle toolbar |
| [MongoDB Compass](https://www.mongodb.com/docs/compass/current/) | Visuele stage/pipeline-builder, schema-analyse en geleidelijke overgang van visueel naar code | Niet-relationele concepten letterlijk op SQL modelleren |
| [Neo4j Bloom](https://neo4j.com/docs/bloom-user-guide/current/) | Perspectieven, zoekgestuurde graph exploration, node/edge-styling en scène-interacties | Een grafiekcanvas zonder duidelijke query- en datacontext |

Azure Data Studio is op 28 februari 2026 beëindigd en is geen strategisch voorbeeldplatform meer. VS Code met MSSQL-extensie bevestigt wel de waarde van IntelliSense, Schema Compare/Designer, notebooks en source control ([Microsoft](https://learn.microsoft.com/en-us/azure-data-studio/whats-happening-azure-data-studio)).

## 5. UX- en visuele richting

### Ontwerpprincipes

1. **Taak voor functie:** organiseer rond Explore, Query, Data, Analyze, Search, Graph en Operate; niet rond NuGet-pakketnamen.
2. **Progressive disclosure:** standaard alleen hoofdacties; geavanceerde opties verschijnen in context en blijven via “Advanced” bereikbaar.
3. **Visueel én code:** elke builder toont live de gegenereerde SQL of C#/API-aanroep, met “Open in Query” en “Copy code”.
4. **Snelheid is een feature:** geen volledige paginaverversing bij query's, tabwissels, metadata of resultfilters.
5. **Veilig standaard:** omgeving, schrijfrechten, transactiestatus en pending changes zijn altijd zichtbaar.
6. **Toetsenbord eerst:** `Ctrl/Cmd+K` voor alles openen, `Ctrl/Cmd+Shift+P` voor commando's, `F5`/`Ctrl+Enter` voor uitvoeren en een configureerbare shortcutlijst.
7. **Geen vermomde beperkingen:** niet-ondersteunde acties zijn zichtbaar maar uitgeschakeld, met reden en relevante documentatie.

### Visuele stijl: “precision instrument”

- Rustige graphite/ink-panelen, één teal/cyan-accent en spaarzame semantische kleuren; geen gradients, emoji-knoppen of marketingcards.
- Compacte 4/8px-spacing, duidelijke 1px-scheidingen en een echte compact/comfortable-densitykeuze.
- Zelf gehoste **IBM Plex Sans** voor UI en **IBM Plex Mono** voor SQL/data; licht, donker en hoog contrast.
- Herkenbare SVG-objecticonen en consistente 16px-rastericonen.
- Animatie maximaal 100–150 ms voor feedback, nooit voor werkblokkering; respecteer reduced motion.
- Minimaal WCAG 2.2 AA: contrast, focus, schermlezerlabels, toetsenbord en bruikbaarheid bij 200% zoom.

## 6. Doelindeling van de werkplek

```text
┌ Merk │ Connectie/omgeving ▾ │ Open anything… │ Taken │ Instellingen ┐
├ Activity ─┬ Explorer / Saved / History ─┬ Documenttabs ───────────────┤
│ Objects   │ filter + lazy object tree   │ Query / Table / Studio      │
│ Query     │                             │ contextuele toolbar         │
│ Data      │ database                    │                             │
│ Analyze   │  ├ tables / views           │ editor, grid, diagram       │
│ Search    │  ├ indexes / triggers       │                             │
│ Graph     │  ├ vector indexes           │ optionele Inspector rechts  │
│ Operate   │  └ time-series / security   │                             │
├───────────┴─────────────────────────────┴ Results │ Messages │ Plan ────┤
│ verbinding │ database │ READ-ONLY/TXN │ rijen │ duur │ taakstatus       │
└─────────────────────────────────────────────────────────────────────────┘
```

### Kerncomponenten

- **Start/Home:** recente verbindingen, New Query, Open Database, samples en één korte rondleiding; geen permanent statistiekdashboard.
- **Multi-connection explorer:** meerdere roots, lazy loading, filter, favorieten en contextacties. Elke querytab is expliciet aan een verbinding en database gekoppeld.
- **Documenttabs:** query, tabeldata, schema, plan en studios delen hetzelfde tabmodel; ongeslagen werk wordt automatisch bewaard zonder credentials op te slaan.
- **Inspector:** eigenschappen en metadata van de selectie, in plaats van een klein DDL-blok onderaan de explorer.
- **Resultaatpaneel:** meerdere resultsets, Messages, Plan en History; panelen zijn te verbergen, vergroten en herstellen.
- **Command palette/Open Anything:** commando's, tabellen, views, indexen, opgeslagen query's en recente documenten in één ranking.
- **Takenlijst:** lopende query's, imports, exports, vacuum en backup met voortgang, annuleren waar mogelijk en foutdetails.

### Vier essentiële workflows

1. **Verkennen:** kies recente verbinding → filter objecten → dubbelklik tabel → eerste 100 rijen en schema verschijnen zonder page reload.
2. **Queryen:** selectie uitvoeren → parameters invullen via een typed panel → per statement resultaten ontvangen → annuleren/exporteren → plan openen.
3. **Wijzigen:** cellen bewerken → pending changes reviewen → SQL en affected rows controleren → transactioneel toepassen of alles terugdraaien.
4. **Ontdekken:** kies Vector Search → index/dimensies/metriek/topK → testquery → scores en brongegevens → gegenereerde code kopiëren.

## 7. SharpCoreDB eenvoudig en eerlijk ontsluiten

De UI mag nooit doen alsof elke verbinding alles ondersteunt. De doelarchitectuur gebruikt **SharpCoreDB 2.3.22 op .NET 11** voor de lokale engine/provider, netwerkclient en serverimage; de Aspire-hostintegratie staat op 2.3.22 met `Aspire.Hosting` 17.0.2. Servermode is geverifieerd, inclusief servertransacties, server-editing en het vrijgeven van een sessietransactie. Studio-adapters voegen daar de 2.x-pakketten voor Analytics, VectorSearch, Graph, Search en HybridSearch aan toe. Single-file SQL kent beperkingen voor onder meer joins, aggregaties en subqueries. Introduceer daarom per verbinding een **Capability Contract** met engineversie, local/server, storage mode, read-only, extensies en ondersteunde SQL/API-functies. Detectie gaat op echte contracts/capabilities, niet alleen op een versienummer.

| Werkplek | Gebruikerservaring | Benodigd werk en harde voorwaarde |
|---|---|---|
| **Analytics Studio** | Kolommen kiezen, group-by, aggregates en window stages stapelen; live SQL, tabel en grafiek | Grotendeels SCDMS-werk. Toon alleen ondersteunde dialectfuncties; blokkeer ongeldige single-file workflows met uitleg. |
| **Time-series Studio** | Tijdsbereik, bucket width, downsampling, retention en hot/cold-status; grafiek plus code | Engine heeft time-series APIs. Eerst metadata-/managementcontract voor buckets en retention; geen knop zonder veilige engine-API. |
| **Vector Search Studio** | Indexwizard (dimensies, metriek, HNSW-parameters), vectorimport en topK-zoeken met scores | Lokale adapter op `SharpCoreDB.VectorSearch`; onderzoek remote parity. Geen impliciete AI-service: accepteer eerst vectoren/JSON en bestaande vectorvelden. |
| **Graph Studio** | Node/edge-mapping, BFS/DFS/A*, interactief pad en tabel; later communities/centraliteit | Adapters voor `Graph` en `Graph.Advanced`, lazy loading en duidelijke schema's. Remote pas na ondersteund clientcontract. |
| **GraphRAG/Hybrid Search** | Keyword/vector/graph-bronnen combineren, gewichten/topK en ranking/bronnen inspecteren | Bouw na Vector en Graph. Toon reproduceerbare query/config en retrievaltrace; geen zwarte doos. |
| **FTS/BM25/Hybrid Search** | Full-text en BM25-indexen, rank fusion, gewichten en zoekresultaten met score-uitleg in één Search-werkplek | Gebruik kern-FTS plus 2.1-pakketten `SharpCoreDB.Search` en `SharpCoreDB.HybridSearch`; bouw adapters en bevestig metadata en remote uitvoering. |
| **Query Plan** | Operatorboom/grafiek, index, kosten, estimated/actual rows, bottlenecks en planvergelijking | Interne plannen bestaan, maar SCDMS heeft een stabiel serialiseerbaar local+gRPC-contract nodig. Runtimeprofilering vereist latere instrumentatie. |
| **Schema/ER** | Typed table designer, PK/FK/UNIQUE/DEFAULT, indexen, columnar-keuze en SQL-preview | Sinds 2.3.7 levert de metadata-route PK/UNIQUE/DEFAULT, FK- en CHECK-constraints, views en een round-trip-DDL (#570, #574); sinds 2.3.9 persisteert de engine die catalogus (CHECK, views, procedures en gedeclareerde indexen overleven een heropen). De table designer/ER/schema-compare zijn daarmee ontgrendeld. |
| **Operate** | Health, latency, opslag, querycache, vacuum/flush, encryptie en backup/restore | Health/Prometheus en lifecycle APIs bestaan deels; de engine heeft sinds 2.3.7 backup/restore (ook over gRPC), sinds 2.3.9 een logische conversie tussen de opslaglayouts en sinds 2.3.11 een publieke embedded backup-API (#660) plus een getypeerde client-wrapper (#659). SCDMS ontsluit dat als `POST /api/database/convert` (`admin.convert-storage`) en `GET/POST /api/database/backups` plus `/restore` (`admin.backup`); active queries, lock waits en security-audit vereisen nog endpoints in SCDMS. |
| **Security** | RBAC/RLS, TLS, password/key rotation en rechten | Gebruik ondersteunde management-API's. Sinds 2.3.9 zijn databasegebruikers en de masterpassword lokaal beheerbaar (`GET/DELETE /api/database/users*`, `POST /api/database/password`, MCP `list_database_users`); een geslaagde rotatie beëindigt de sessie, want SCDMS bewaart het oude wachtwoord. RBAC/RLS en remote beheer vereisen nog engine-/serverwerk. |

**Differentiatie:** de studios zijn geen afzonderlijke demo's. Ze delen verbinding, parameters, historie, resultgrid, exports, veiligheidsregels en codepreview met de SQL-workbench.

## 8. Voorgestelde technische architectuur

### Behoud en verbeter incrementeel

- Standaardiseer eerst de volledige oplossing op **.NET 11 (`net11.0`), C# 15 en SharpCoreDB 2.3.22 lokaal/client/serverimage (Aspire-host 2.3.22)**, inclusief `global.json`, CI, Docker en Aspire.
- Behoud **ASP.NET Core/Razor Pages als host**, bestaande installatie, SafeWebCore, Docker en Aspire.
- Voeg een kleine **TypeScript-build en componenten-eilanden** toe voor explorer, editor, grid en studios. Geen big-bang SPA en geen verplichte React/Blazor-migratie.
- Kies via een ADR/spike tussen **CodeMirror 6** (voorkeur: licht en uitbreidbaar) en Monaco (zwaarder, VS Code-achtig), inclusief CSP/workers, bundlegrootte en SharpCoreDB-completion.
- Selecteer een bewezen virtualiserend datagrid en graph/chart-library pas na een proof-of-concept met echte datasets en toetsenbordtests. Leg licentie, bundle- en onderhoudscriteria vast.
- Splits de grote page handler in applicatieservices en versioned JSON-endpoints; Razor blijft verantwoordelijk voor shell en eerste render.

### Gedeelde servicelaag

```text
Razor shell / TypeScript workspaces
              │ versioned HTTP API + SSE/fetch streaming
      SCDMS application services
  Connection │ Workspace │ Query │ Metadata │ Admin │ Studios
              │ capability-gated adapter contracts
       ┌───────┴────────┐
 Local SharpCoreDB    SharpCoreDB.Client / gRPC
```

- `ConnectionRegistry`: meerdere verbindingen, per-document binding, levensduur en credential broker.
- `CapabilityService`: één bron voor feature flags en gebruiksvriendelijke redenen waarom iets niet beschikbaar is.
- `MetadataService`: lazy catalogus, exacte constraints/indexen/DDL, caching en invalidatie na schema changes.
- `QueryExecutionService`: execution ID, statementselectie, typed resultsets, paging, annulering, timeout, progress en history.
- `WorkspaceStore`: tabs, query's, builders, resultmetadata en voorkeuren zonder wachtwoorden.
- `AdminService` en aparte studio-adapters: geen directe enginecalls vanuit Razor of JavaScript.

### Query- en resultaatmodel

- `POST /api/executions` start werk; een stream levert statement-, progress-, resultset- en error-events. `DELETE` annuleert best-effort; de UI claimt pas annulering na serverbevestiging.
- Bewaar per statement columns met echte types, affected rows, duration, warnings en truncation. Grote resultaten worden gepagineerd en desgewenst server-side gespoold met harde limieten.
- Gebruik geen eigen regex als waarheidsbron voor statementveiligheid. Gebruik een engine/parsercontract; behoud regex hooguit als extra UX-waarschuwing.
- Serialiseer parallelle query's niet wereldwijd. Serialiseer alleen waar één transactionele connectie dat vereist.
- Exporteer de volledige expliciet gekozen resultset, niet alleen zichtbare DOM-rijen. JSON bevat kolomnamen en types; CSV krijgt veilige escaping.
- Data-editing maakt een changeset met originele sleutels/waarden, SQL-preview en transactionele apply. NULL, lege string, BLOB en vector krijgen eigen editors.

### Veiligheid en betrouwbaarheid

- Behoud no-password-persistence. Wachtwoorden nooit in localStorage, URL's, queryhistory, telemetry of logs; optionele OS-keychainopslag is een aparte, expliciete feature.
- Read-only en RBAC moeten door engine/server worden afgedwongen. UI-safe-mode is een extra beschermlaag, nooit de enige.
- Per verbinding: Development/Test/Production-label, zichtbare omgevingsbadge en Safe Mode (`allow reads`, `confirm writes`, `read-only`). Gebruik naast kleur altijd tekst/icoon.
- Bevestig gevaarlijke acties met exacte scope en gevolgen; DROP, restore, key rotation en writes zonder WHERE krijgen sterkere bevestiging dan een generieke popup.
- Beperk lokale padtoegang bij netwerk-/containerhosting expliciet. Een browserclient mag geen willekeurige serverbestanden kunnen openen.
- Behandel CSP A+, antiforgery, authenticatie voor niet-localhostbinding en geheimloze diagnostiek als releasegates.

## 9. Gefaseerde roadmap

De doorlooptijden zijn indicatief voor twee ervaren ontwikkelaars met deelijds UX/QA en **exclusief** grotere engine-/serverwijzigingen. Lever na elke fase een bruikbare verticale snit op; bouw niet maandenlang alleen een nieuwe shell.

### Fase 0 — Fundament en validatie (1–2 weken, P0)

- **(Afgerond)** Migreer alle projecten en releasekanalen naar **.NET 11 / C# 15 en SharpCoreDB 2.3.11 lokaal/client/serverimage (Aspire-host 2.3.11)** en verwijder mixed .NET 10-/2.0-afhankelijkheden.
- **(Afgerond)** Werk `global.json`, `TargetFramework`, `LangVersion`, centrale pakketversies, CI, Dockerfiles, Aspire en installatie-/releaseflows in dezelfde wijziging bij.
- **(Deels afgerond)** Voeg unit-, integratie- en browsertests toe en maak die verplicht in CI. xUnit v3, Stryker en de kernflow in Chromium/Firefox/WebKit bestaan; bredere flowdekking resteert.
- **(Deels afgerond)** Meet huidige starttijd, paginagewicht, queryoverhead, metadata en geheugen als baseline. Gemeten: cold start 1.719,0 ms (1,1–1,7 s run-to-run), klassieke homepage p50/p95 498,8/592,0 ms (45.401 bytes), Studio p50/p95 240,1/255,3 ms (13.595 bytes), capabilities 15,1 ms en 110,1 MB working set. Directe query- en metadata-overhead volgen bij de volgende execution-uitbreiding.
- Maak klikbare wireframes van Home, Query, Table, Vector Search en Operate; test de vijf kerntaken met 3–5 doelgebruikers.
- **(Deels afgerond)** Schrijf ADR's voor frontend-aanpak, editor/grid, execution streaming en capabilitycontract. ADR 0001, 0003, 0004 en 0005 zijn accepted; de editor/grid-spike in ADR 0002 resteert.
- **(Afgerond)** Verifieer **SharpCoreDB 2.3.11 local en 2.3.11 gRPC**: exacte metadata, cancellation, typed readers, planexport, analytics, BM25/hybrid search, vector/graph-aanroepen en servermanagement. Servermode is tegen de 2.3.11-image geverifieerd (`Connect`, queries, parameters, metadata, transacties, de vrijgave van een gesloten én een achtergelaten sessietransactie, procedures via `GetSchema`/`information_schema.routines` en de volledige backupsurface via `tools/ServerProbe`: 21 checks groen, plus dezelfde route via SCDMS' eigen endpoints); analytics en servermanagement blijven open.

**Klaar als:** alle builds en containers uitsluitend .NET 11 gebruiken, de lokale engine op 2.3.11 en de netwerkclient/container op een expliciet gedocumenteerde versie staan, CI groen is op Windows/Linux/macOS, kritieke flows automatisch te testen zijn, architectuurkeuzes vastliggen en geen onbekende P0-engineaannames meer bestaan.

### Fase 1 — Nieuwe shell en dagelijkse navigatie (2–3 weken, P0)

- **(Deels afgerond)** Design tokens, Activity Rail, documenttabs en een eerste responsieve Studio-shell bestaan op `/studio` en zijn de standaard-UI op `/` (de klassieke pagina staat op `/classic`); multi-connection en de volledige componentbibliotheek resteren.
- Multi-connection registry, Start/Home, omgevingslabels en Safe Mode.
- Lazy Object Explorer met filter, Inspector en contextacties; querytabs krijgen een zichtbaar target.
- Open Anything en command palette combineren objecten, documenten en acties.

**Klaar als:** een gebruiker twee verbindingen kan openen, objecten kan vinden en zonder page reload een query op het juiste target kan starten; alle acties werken met toetsenbord.

### Fase 2 — Query en Data als “daily driver” (3–5 weken, P0)

- De eerste Studio-shell en asynchrone execution-API zijn beschikbaar; de onderstaande bullets worden nu incrementeel op de nieuwe shell afgerond.
- **(Afgerond)** Data-activiteit met begrensde tabelpreview, sortering, rijlimiet, row identity, typed filters, offset-paging en insert-rijen naast staged cel-/rijbewerking; zie [data-preview.md](data-preview.md).
- Nieuwe editor met SharpCoreDB-highlighting, schema-aware completion, parameterdetectie, selectie-executie en lokale documenthistory.
- **(Afgerond)** Asynchrone executions, meerdere typed resultsets, SSE-progress, polling fallback, cancel-API, duidelijke statementfouten en lokale transacties bestaan. Selectie-executie en fijnmazigere transactionele UI resteren.
- Virtualized grid met paging, filters, kolombeheer, typed viewers, kopieeracties en volledige CSV/JSON-export.
- Queryhistorie met volledige SQL op aanvraag, duration, target, status en opnieuw openen; gevoelige parameterwaarden standaard uitsluiten.
- **(Deels afgerond)** Transactions hebben één duidelijke status en gedrag per verbinding; lokale commit/rollback is weer beschikbaar. Servertransacties werken sinds 2.3.3, sinds 2.3.5 geeft een verdwenen sessie haar opslagtransactie vrij en sinds 2.3.6 doet een netjes gesloten client dat direct; écht gelijktijdige transacties per sessie vergen nog een engine-ontwerp (SharpCoreDB #564).

**Klaar als:** een batch van tien statements alle resultaten toont, 100.000 rijen vlot gevirtualiseerd worden, export niet afhangt van het DOM en langdurige query's veilig te annuleren zijn voor zover de engine dat ondersteunt.

### Fase 3 — Veilige data- en schema-workflows (3–5 weken, P0/P1)

- **(Afgerond)** Staged cel-/rijbewerking met review, optimistic concurrency en transactionele apply op basis van PK/`_rowid`, plus typed filters, offset-paging en insert-rijen in de Data-activiteit; zie [data-preview.md](data-preview.md). De file-based import volgt.
- Echte file-based CSV/JSON-import: mapping, typepreview, foutenrapport, batching, voortgang en herstelbare exports.
- **(Eerste slice afgerond)** Table designer voor nieuwe tabellen met typed kolommen, PK (ook samengesteld), UNIQUE, DEFAULT, CHECK, foreign keys en indexen, live SQL-preview en validatie tegen live metadata; het gegenereerde script volgt de round-trip-DDL-vorm van de engine (#570, #574) en is met een engine-probe tegen de 2.3.17-release geverifieerd. Zie [table-designer.md](table-designer.md). Het bewerken van bestaande tabellen (ALTER) en benoemde constraints volgen.
- **(Tweede slice afgerond)** SQL-bestand export/import: de SQL File-dialoog exporteert de actieve database als één `.sql`-script in ANSI-, T-SQL-, PostgreSQL- of MySQL-dialect (schema in FK-volgorde met indexen, views en procedures en/of data als één INSERT per rij, gespoeld en gelimiteerd als de CSV/JSON-exports) en importeert een `.sql`-script statement voor statement op één dedicated verbinding met Safe Mode-bevestiging, limieten en een foutenrapport (statementnummer, preview, engine-foutmelding). Zie [sql-export-import.md](sql-export-import.md). File-based CSV/JSON-import blijft op de planning staan.
- **(Derde slice afgerond)** SharpCoreDB 2.3.17 schema- en metadatacontract (issue #874): generated columns (metadata, table designer, export, read-only grid), identity columns (metadata, data editing, table designer met ALWAYS/BY DEFAULT plus START WITH/INCREMENT BY, export per dialect), sequences (metadata, object explorer met sequence-inspector, MCP list_sequences, CREATE SEQUENCE in de export), schemas (GetSchemas, schema-regel in de inspector, CREATE SCHEMA en deel-voor-deel gequote namen in de export), gedeclareerde constraint-namen (metadata plus CONSTRAINT name in de export) en de nieuwe schema.schemas-capability. Zie [table-designer.md](table-designer.md), [sql-export-import.md](sql-export-import.md) en [object-explorer.md](object-explorer.md).
- **(Vierde slice afgerond)** Writer-concurrency als connectie-optie (SharpCoreDB 2.3.18–2.3.20, requirement R-CW): `LocalConcurrencyMode` (SingleWriter/MultiWriter) in de New Connection-form, profielen, descriptoren, Studio-tooltip, Active Session en capability `sql.multi-writer`; de engine krijgt `DatabaseConfig.ConcurrencyMode` mee en de provider-connectionstring de getypeerde `ConcurrencyMode`-optie (2.3.19). MultiWriter werkt alleen in het directory-layout: een `.scdb`-pad weigert de modus, 2.3.19 legt `mvcc.layout` vast zodat een single-writer open van een multi-writer directory wordt geweigerd, en 2.3.20 weigert een bestaande single-writer directory als MultiWriter (data blijft intact; `DatabaseFactory.ConvertToMultiWriter` converteert, nog niet in de studio ingebouwd) en laat transacties op de MVCC store lopen. Serververbindingen kiezen de modus in `ServerConfiguration.ConcurrencyMode`. Zie [usage.md](usage.md).
- Backup vóór risicovolle onderhouds-/migratieacties waar een betrouwbare API bestaat; daarna vacuum/flush en encryptiebeheer.
- ER-diagram en schema compare pas na betrouwbare PK/FK/DDL-round-trips.

**Klaar als:** elke wijziging vooraf te inspecteren en achteraf te verifiëren is, geen enkel gegenereerd DDL-script constraints stilletjes verliest en importfouten per rij verklaarbaar zijn.

### Fase 4 — SharpCoreDB Signature Studios (2–4 weken per verticale snit, P1)

1. **Analytics eerst:** aggregation/window-builder, SQL-preview, grafiek en columnar-advies zonder ongefundeerde performanceclaims.
2. **Vector daarna:** indexbeheer, import, topK-zoeken, score/grid en codepreview; voeg een kleine reproduceerbare demo-dataset toe.
3. **Graph daarna:** mapping, traversal, graph/grid en pathdetails; daarna centrality/community-resultaten.
4. **Time-series en GraphRAG:** alleen nadat metadata en de eerdere studios stabiel zijn.

**Klaar als:** een nieuwe gebruiker elke ondersteunde workflow zonder handleiding kan configureren, uitvoeren en als werkende SQL/C# kan overnemen; remote en single-file krijgen correcte capabilitymeldingen.

### Fase 5 — Operate en performance (3–5 weken, P1/P2)

- Read-only health/performance-overzicht uit bestaande health/Prometheus-contracten; geen nep-active-querydata.
- Query Plan Explorer zodra local en gRPC dezelfde plandata leveren; daarna planvergelijking en historische regressies.
- **(Afgerond voor backup/restore)** Beveiligde RBAC/RLS-weergave, backup/restore en onderhoud met audittrail en bevestigde taakstatus. Backup/restore is er: lokaal via `DatabaseFactory.CreateBackup` (#660) en op de server via de getypeerde client (#659), met de destructieve restore achter een expliciete bevestiging. RBAC/RLS-weergave en een audittrail van onderhoudsacties resteren.
- Active sessions, blocked queries, lock waits en security-audit pas wanneer de server die gebeurtenissen werkelijk exposeert.

### Doorlopend — hardening en adoptie

- Elke pull request bevat relevante tests; elke release bevat accessibility-, security- en performancechecks.
- Publiceer korte interactieve gidsen en samples binnen de UI, gebaseerd op echte capabilitydetectie.
- Verzamel privacyvriendelijke, opt-in productmetingen; lokaal blijft standaard zonder telemetrie werken.

## 10. Meetbare kwaliteitsdoelen

Definieer één referentieworkstation en meet cold/warm; databaseduur en UI-overhead worden apart gerapporteerd.

| Gebied | Releasebudget |
|---|---|
| Opstarten | Warme lokale shell bruikbaar binnen 1,5 s; geen verplichte netwerkcall voor de basis-UI |
| Interactie | p95 UI-respons onder 100 ms voor tabs, filters en panelen, exclusief database-/netwerkuitvoering |
| Editor | Geen main-threadtaak boven 50 ms bij typen in een SQL-bestand van 100 KB |
| Metadata | Lazy children laden; geen volledige catalogusrender bij duizenden objecten |
| Resultaten | Eerste pagina zodra data beschikbaar is; paging en virtualisatie met begrensd geheugen, getest tot 100.000 rijen |
| Annuleren | Knopfeedback binnen 100 ms en serverstatus binnen 250 ms zichtbaar; engineannulering eerlijk melden |
| Gebruik | 90% van testgebruikers voltooit verkennen/queryen/vectorzoeken zonder hulp; eerste query binnen 60 s |
| Toegankelijkheid | WCAG 2.2 AA, kerntaken met toetsenbord en geen kritieke axe-findings |
| Betrouwbaarheid | Geen dataverlies bij UI-refresh/crash; pending changes en transacties zijn expliciet |
| Veiligheid | Geen credentials in persistentie/logs; geen verzwakking van bestaande securityheaders |

## 11. Test- en releaseplan

- **Unit:** statement-/parameterlogica, typed serialisatie, capabilityregels, identifierquoting, builders, exports en changesets.
- **Mutatie:** Stryker.NET op de xUnit-v3-suite; de break-threshold is 85%, met 85,82% als actuele baseline over de uitgebreide parser-/contractscope. Breid de mutate-scope per fase uit.
- **Contract:** local (2.3.22) en gRPC (2.3.22-serverimage) op .NET 11 leveren dezelfde execution-, error- en capabilitysemantiek voor zover de actieve versie die ondersteunt; het capabilitycontract documenteert het verschil. Servermode is geverifieerd; servertransacties en server-editing werken (SharpCoreDB 2.3.3), een verwijderde sessie geeft haar opslagtransactie vrij (2.3.5) en een gesloten client beëindigt haar sessie direct (2.3.6); een .NET 10-/2.0-compatibiliteitsmatrix is expliciet uitgesloten.
- **Integratie:** directory, single-file en gRPC; read-only, transacties, timeouts, cancellation, meerdere verbindingen en schema-invalidatie.
- **Browser/E2E:** Playwright op Chromium, Firefox en WebKit voor connect → query → results → export, editing, imports en elke studio.
- **Performance:** grote catalogus, 100 KB SQL, brede tabellen, lange resultaten, trage gRPC, grote import en langdurige query. Publiceer voor/na-cijfers.
- **Accessibility:** axe-checks plus handmatige toetsenbord-, focus-, contrast-, zoom- en schermlezertests.
- **Security:** antiforgery/CSP, netwerkbinding, padrechten, RBAC, logredactie, SQL/CSV-injectie en geheimloze exports/history.
- **Usability:** herhaal taaktesten per grote release; registreer taaktijd, fouten, hulpvragen en SUS-score; streef SUS > 80.

CI mag niet langer alleen “homepage bevat SCDMS” bewijzen. Build, unit/contract/integratie, E2E-smoke, package-audit en performance-budgetrapporten horen bij de pipeline.

## 12. MVP en eerste releases

### Release A — Daily Driver (fases 0–2)

De kleinste versie die duidelijk beter is dan de huidige viewer: snelle shell, meerdere verbindingen, uitstekende editor, alle resultsets, typed/virtualized grid, annuleren, betrouwbare exports, Safe Mode en echte testdekking. Verhuis bestaande historie/snippets/transacties mee; verwijder oude UI pas na featurepariteit.

### Release B — Data & Schema (fase 3)

Staged editing, echte importwizard, betrouwbaar schema/DDL en veilige lifecycleacties. ER/compare zijn conditioneel en mogen niet vertragen op ontbrekende enginemetadata.

### Release C — SharpCoreDB Signature (fase 4)

Analytics en Vector Search vormen de eerste publieke differentiator; Graph volgt als afzonderlijke verticale release. Time-series en GraphRAG komen na bewezen workflows.

### Eerste twaalf uitvoerbare issues

1. **(Platformmigratie afgerond)** Solution-wide migratie naar .NET 11 / C# 15 en SharpCoreDB 2.3.11 lokaal/client/serverimage (Aspire-host 2.3.11), met xUnit-v3-tests, Stryker.NET (85,82%, break 85%) en Chromium/Firefox/WebKit-E2E in CI; bredere flowdekking resteert.
2. Baseline performance- en UX-meting met referentiedatasets.
3. **(Afgerond)** ADR frontend/editor/grid/streaming en keyboard-first Studio-prototype; ADR-0002 kiest voor Release A bewust de CSP-veilige eigen editor/grid en documenteert de dependency-triggers.
4. Capabilitycontract met local/gRPC-spikes en bewijs van beperkingen.
5. **(Afgerond)** Applicatieservices en versioned API uit de Razor-page handler extraheren; connectiebootstrap loopt via registry/services.
6. **(Afgerond)** Multi-connection registry met credential- en targetisolatie, stabiele ids, per-connection capabilities en veilige switch/remove-API.
7. Design system en nieuwe shell achter een feature flag.
8. **(Afgerond)** Lazy Object Explorer met live tree-refresh voor tabellen én views, Inspector met kolommen/constraints/indexes/triggers/view-definitie/DDL-acties en Open Anything voor objecten, saved queries, history en commands.
9. **(Deels afgerond)** Editor met persistente querytabs, saved queries en history werkt in `/studio` (de standaard-UI op `/`, met de klassieke pagina op `/classic`); snippetmigratie en volledige editorpariteit volgen.
10. **(Afgerond)** Streaming execution, SSE/polling-fallback en typed multi-resultsetmodel.
11. **(Afgerond)** Virtualized resultgrid, volledige gespoolde CSV/JSON-exports en per-connection Safe Mode met expliciete bevestiging.
12. Twee afzonderlijke proof-of-concepts: Analytics-builder en Vector Search vertical slice.

## 13. Expliciete afhankelijkheden en risico's

- **Release-train alignment:** de lokale engine/provider, netwerkclient, serverimage én de Aspire-hostintegratie staan op 2.3.22 (Aspire.Hosting 17.0.2). Servermode is tegen de 2.3.17-image geverifieerd (2.3.18–2.3.22 houden het contract); servertransacties en server-editing werken en een gesloten of verdwenen sessie laat geen open transactie achter (#563, #566). Bump geen enkel onderdeel zonder contract-, container- en publicatietests en zonder de capabilityredenen bij te werken; alle vier de pakketten en de image publiceren inmiddels dezelfde versie, dus houd die trein bij elkaar.
- **Engine parity:** een lokale API is niet automatisch via gRPC beschikbaar. Los dit in client/servercontracts op, niet met een lokale omweg in productie.
- **Metadata:** PK/UNIQUE/DEFAULT, row identity, FK- en CHECK-constraints, views en de round-trip-DDL zijn beschikbaar sinds 2.3.7 (#570, #574) en worden sinds 2.3.9 in de catalogus gepersisteerd, dus na een heropen houdt een lokaal object zijn metadata; alleen een engine ouder dan 2.3.9 laat de table designer en schema compare nog een beperking tonen. Generated en identitykolommen worden sinds 2.3.16 door de engine berekend en sinds 2.3.17 ook via metadata gerapporteerd (`ColumnInfo`, `information_schema.columns`, gRPC `GetSchema`, plus de round-trip `CREATE TABLE`-script); `sqlite_master.sql` is alleen nog de terugval voor een oudere engine. Sequences en schemas hebben sinds 2.3.17 hun eigen metadatakanaal (`GetSequences`, `information_schema.sequences`, `include_sequences`, `GetSchemas`) en gedeclareerde constraintnamen reizen mee in `ConstraintDescriptor.Name`.
- **Opgelost in SharpCoreDB 2.3.11 (was geparkeerd op upstream):** serverbackups (#659 getypeerde client-wrapper, #660 publieke embedded backup-API) en procedures in metadata (#658) zijn geleverd. SCDMS ontsluit ze als `admin.backup` (lokaal én server, zie [backups.md](backups.md)), een procedure-inspector met parameters en `CREATE PROCEDURE`-script, `GET /api/catalog/procedure`, de MCP-tools `list_procedures`/`list_backups`/`create_backup`/`restore_backup` en de resource `scdms://database/backups`. Ook #564 is gesloten: sinds 2.3.11 houdt elke serversessie een eigen logische transactie met geserialiseerde commit (SCDMS blijft bewust bij één transactie per verbinding, omdat een document aan één verbinding hangt). De batch-splitter respecteert `BEGIN … END` in een procedure, zodat een body met eigen puntkomma's als één statement wordt uitgevoerd.
- **Scope:** alle optionele pakketten tegelijk maken de UI onoverzichtelijk en de roadmap onuitvoerbaar. Studios gaan één voor één naar productie.
- **Frameworkkeuze:** te veel nieuwe dependencies kunnen CSP/offline/bundlebudgetten breken. Elke keuze krijgt een meetbare spike.
- **Grote resultaten:** zonder paging/spooling verplaatst een snelle grid alleen het geheugenprobleem. Resource-eigenaarschap en opruimen horen in de execution API.
- **Serverbeheer:** metrics betekenen niet automatisch active-query- of lockinformatie. Toon alleen feitelijk beschikbare telemetrie.
- **Migratie:** behoud bestaande workspaces via feature flag, importtests en een expliciete deprecatieperiode.

## 14. Onderzochte SharpCoreDB-bronnen

- [SCDMS README](../README.md), [gebruik/configuratie](usage.md) en de actuele Razor-, service- en JavaScript-code in deze repository.
- [SharpCoreDB 2.1 feature matrix](https://github.com/MPCoreDeveloper/SharpCoreDB/blob/master/docs/FEATURE_MATRIX.md): .NET 11-baseline, core, server, Search/HybridSearch, optionele pakketten en single-filebeperking.
- [2.1 Database Core](https://github.com/MPCoreDeveloper/SharpCoreDB/blob/master/docs/manual/database.md): storage, ACID/WAL, encryptie, metadata en lifecycle.
- [2.1 Querying](https://github.com/MPCoreDeveloper/SharpCoreDB/blob/master/docs/manual/query.md): SQL, aggregates/windows, joins, CTE's en queryplan cache.
- [2.1 SIMD/Analytics/Vector/GraphRAG/Time-series](https://github.com/MPCoreDeveloper/SharpCoreDB/blob/master/docs/manual/simd-vector.md): concrete APIs en voorbeelden.
- [SharpCoreDB Server 2.1](https://github.com/MPCoreDeveloper/SharpCoreDB/blob/master/docs/server/README.md): .NET 11, gRPC/REST/WebSocket, JWT/RBAC/mTLS, health en metrics.
- [SharpCoreDB Roadmap](https://github.com/MPCoreDeveloper/SharpCoreDB/blob/master/ROADMAP.md): plan explorer en managementuitbreidingen staan als toekomstig werk genoteerd.

---

**Aanbevolen onmiddellijke vervolgstap:** voer uitsluitend fase 0 uit en maak daarna de eerste Daily Driver-vertical-slice: één bestaande lokale/gRPC-verbinding in de nieuwe shell, één query met twee resultsets, typed grid, cancel en volledige export. Dat bewijst architectuur en UX voordat de rest wordt gemigreerd.
