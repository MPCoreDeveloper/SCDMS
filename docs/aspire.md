# .NET Aspire integration (issue #10)

> **Status: geïmplementeerd (2026-09-05).** Fase 4 van de container/gRPC-roadmap is afgerond:
> beide SharpCoreDB-prerequisites (server-image + `SharpCoreDB.Aspire.Hosting`) zijn gepubliceerd,
> en dit repo levert nu het `SCDMS.Aspire.Hosting`-pakket, een voorbeeld-AppHost, een
> NuGet-publish-workflow en documentatie.

## Goal

Draai SharpCoreDB server + SCDMS als één Aspire-app, zoals pgweb/pgAdmin naast PostgreSQL:

```csharp
var builder = DistributedApplication.CreateBuilder(args);

var sharpCoreDb = builder.AddSharpCoreDB("db")
                         .WithServerContainer();      // SharpCoreDB server container

// SCDMS web studio, gekoppeld aan de server over gRPC. AddSCDMS registreert meteen het
// HTTP-endpoint (containerpoort 8080) en de SCDMS__* container-voorwaarden.
var scdms = builder.AddSCDMS("admin", sharpCoreDb);

builder.Build().Run();
```

Al het SCDMS ⇄ SharpCoreDB-dataverkeer loopt over **gRPC**. Browser-URL in de AppHost:
`scdms.GetEndpoint("http")`.

## Prerequisites (SharpCoreDB-repo) — klaar

1. ✅ **Server-image gepubliceerd** → `ghcr.io/mpcoredeveloper/sharpcoredb-server`
   (`linux/amd64` + `linux/arm64`, getagd op elke `v*`-tag én via `workflow_dispatch` met een
   `version`-input). Sinds 2026-12-05 staan `2.3.6` en `latest` in het register (2.3.7 sinds 2026-12-09,
   2.3.9 en 2.3.10 sinds 2026-12-10, 2.3.11 sinds 2026-12-11, 2.3.12–2.3.14 sinds 2026-12-17/18,
   2.3.15 sinds 2026-12-18, 2.3.16 sinds 2026-12-22, **2.3.17** sinds 2026-12-24 en **2.3.18** t/m **2.3.20** sinds 2026-12-25, **2.3.21** sinds 2026-12-26 en **2.3.22** sinds 2026-12-29); vóór 2026-12-04 was
   `latest` nog `2.1.4`, omdat geen enkele release sinds 2.1.4 een `v*`-tag had gemaakt en de
   Docker-workflow dus nooit draaide.
2. ✅ **`SharpCoreDB.Aspire.Hosting`-pakket gepubliceerd** → versie `2.3.22`
   (dependency: `Aspire.Hosting` 17.0.0+, net11.0; SCDMS pint 17.0.2).

> **Versies:** de lokale embedded engine, de ADO.NET-provider én de netwerkclient gebruiken SharpCoreDB
> **2.3.22**. Het schema- en metadatacontract kwam in 2.3.17 (issue #874): schema-gekwalificeerde namen
> (`TableInfo.Schema`/`LocalName`, `GetSchemas()`), sequences via `IMetadataProvider.GetSequences`,
> `information_schema.sequences` en gRPC `include_sequences`, computed- en identitykolommen
> (`IsGenerated`/`GenerationExpression`/`GeneratedStorage`, `IsIdentity`/`IdentityGeneration`/
> `IdentityStart`/`IdentityIncrement`), gedeclareerde constraintnamen en `ALTER TABLE … ADD/DROP
> CONSTRAINT` voor UNIQUE/PRIMARY KEY/FOREIGN KEY; de round-trip `CREATE TABLE`-script behoudt de
> computed- en identityclausules, single-file opslag kreeg duurzaamheidsfixes (#899, #903–#906) en de
> embedded WebAdmin-portal is uit `SharpCoreDB.Server` verwijderd (SCDMS is de studio). 2.3.18 voegt de opt-in multi-writer engine (ConcurrencyMode.MultiWriter, MVCC store, requirement R-CW / issue #917) en de PostgreSQL-wire feature pass (advisory locks, LISTEN/NOTIFY, row-level security policies, SKIP LOCKED in CTEs) toe; 2.3.19 draagt ConcurrencyMode door de ADO.NET-provider (pool keys op de modus, een single-file pad geweigerd), legt de multi-writer layout vast (mvcc.layout; een single-writer open van een multi-writer directory wordt geweigerd) en fixt de single-file flush-race (#921); 2.3.20 laat transacties op de MVCC store lopen voor elk embedded entry point (ADO.NET BeginTransaction, SQL BEGIN, engine-API, EF Core; #927, #929), weigert een single-writer directory als MultiWriter en voegt DatabaseFactory.ConvertToMultiWriter toe (#926) en maakt niet-gecommitte transacties crash-atomic (#928); 2.3.21 maakt transactieherstel crash-atomic op beide layouts (#930), voegt covering-index-INCLUDE-DDL toe (#931) en laat gegroepeerde ORDER BY NULLS FIRST|LAST en COLLATE lezen; 2.3.22 normaliseert SQL-comments en trailing puntkomma's, laat DDL in transacties meelopen, verenigt unique-key/WHERE/SELECT-paden over beide layouts (#1092–#1105), voegt SQL/JSON en EF Core 11-pariteit toe en dicht de PostgreSQL-wire-veiligheidsbevindingen (TLS/wachtwoord, SCRAM-SHA-256, RBAC/RLS: GHSA-7fhm-ff59-2gx2, GHSA-xxm7-gph5-rvqp, GHSA-fp84-x53p-3jgg); het contract hierboven blijft ongewijzigd. 2.3.17 bouwt op 2.3.11 voort: 2.3.12 maakt `IDatabase.DisposeAsync` van een
> directory-database echt schoon (#663) en hardt de datapad-resolutie; 2.3.13 is de tool- en
> securityrelease (GHSA-86xv en GHSA-64x6 gedicht, één proces per database op beide opslaglayouts
> (#675), read-only open zonder schrijfactie, `DatabaseProbe.Identify`, `GetSchema("Indexes"/
> "DataTypes")`, parameters niet langer door SQL-tekst (#674), SQLite-parserpariteit en
> `docs/TOOL_AUTHORS.md`); 2.3.14 en 2.3.15 zijn de performancevervolgstappen (PK point-lookup,
> tombstone-commit, append-only record read cache); 2.3.16 leest identifiers in DDL en DML als één
> token uit de statementtekst (#778: `DROP TABLE`/`IF EXISTS`, `DROP INDEX`, `CREATE INDEX`-catalogus
> met kale namen en kolommen, `ALTER TABLE`), brengt SQLite-pariteit (o.a. `ON CONFLICT … RETURNING`
> na een sleutelverhuizing, `UPDATE … FROM`, `LIMIT`/`OFFSET`-expressies, generated columns) en
> PostgreSQL-wire-catalogqueries (#868). 2.3.11 bundelt alles sinds 2.3.3: de serverfixes uit #550/2.3.3 (echte transacties,
> `sqlite_master`-projectie, `rowsAffected`, getypeerde/lege resultaatmetadata, client-`GetSchema` en
> monitoring), de #563-fix uit 2.3.5 (een sessie geeft haar opslagtransactie vrij op elk verwijderpad en de
> 30-minuten-expiry draait echt), de #566-fix uit 2.3.6 (de client beëindigt haar sessie bij
> `CloseAsync`/`DisposeAsync`), de studio-parity uit 2.3.7 (views in de metadata-route (#570),
> FK/CHECK-constraints en een round-trip `CREATE TABLE` (#574)) en de catalogus-persistentie uit 2.3.9:
> beide opslaglayouts bewaren de volledige constraintset plus de catalogus, views en procedures reizen mee
> en worden lui herladen, gedeclareerde indexen overleven een heropen, en single-file mode dwingt CHECK voor
> het eerst af — precies wat de metadata-route nodig heeft, die per call een verse handle opent.
> **2.3.11** sluit daarbovenop de drie gaten waarop SCDMS wachtte: procedures in metadata (#658),
> een getypeerde backup-wrapper in `SharpCoreDB.Client` (#659) en een publieke embedded backup-API (#660),
> plus de per-sessie transactiecoördinator uit #564. Engine, provider, client, `Aspire.Hosting` én de
> serverimage zijn nu alle op 2.3.22 gepubliceerd, dus de hele trein staat op 2.3.22; 2.3.9 blijft de
> release die de catalogus persisteert en 2.3.10 de log-hygiënepatch daarbovenop. Ook de
> **`SharpCoreDB.Aspire.Hosting`-integratie staat op
> 2.3.22**: sinds 2.2.0 hangt dat pakket aan `Aspire.Hosting` 17.0.0 (nuspec), dus SCDMS en de AppHost
> zijn van 13.6.5 naar **17.0.2** gegaan. De AppHost gebruikt daarbij de nieuwe SDK-vorm
> (`Microsoft.NET.Sdk` + expliciete `Aspire.Hosting.AppHost`/`Aspire.Hosting.Dotnet`-referenties), omdat
> `Aspire.AppHost.Sdk` in Aspire 17 obsolete is (ASPIRE012). De **serverimage is 2.3.22** en wordt
> expliciet gepind; de image-tag is geen pakketafhankelijkheid.
>
> **Servermode is compleet:** `Connect` levert een JWT dat de client als `Bearer` meestuurt; queries,
> parameters, resultaatmetadata (ook kolomnamen/types bij een lege resultset), `GetSchema`-metadata en
> **echte transacties** (commit/rollback) lopen over gRPC. Server-side staged editing werkt daardoor ook.
> Een client die verdwijnt zonder `Disconnect` kan de gedeelde opslagtransactie niet meer permanent
> blokkeren: SharpCoreDB 2.3.5 rolt haar terug op elk sessie-verwijderpad (Disconnect, expiry, quota,
> REST), dus uiterlijk wanneer de sessie na 30 minuten verloopt
> ([#563](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/563) is opgelost), en sinds 2.3.6
> beëindigt een netjes gesloten client haar sessie meteen
> ([#566](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/566) is opgelost). Sinds 2.3.11 kan elke serversessie haar eigen logische transactie vasthouden met geserialiseerde commits ([#564](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/564) is opgelost).

Publieke API die dit repo gebruikt:

| Lid | Betekenis |
|---|---|
| `AddSharpCoreDB(name, imageTag = null, grpcPort = null, httpsApiPort = null)` | Registreert de servercontainer |
| `.WithServerContainer()` | Documentatie-alias voor container-hosting |
| `.WithImageTag(...)` | Image-tag pinnen |
| `.WithJwtSecret(secret)` | Zet `Server__Security__JwtSecretKey` (min. 32 tekens) |
| `SharpCoreDbServerResource.GrpcEndpointName` (= `"grpc"`) | HTTPS-gRPC-endpoint, containerpoort 5001 |
| `SharpCoreDbServerResource.HttpsApiEndpointName` (= `"https"`) | HTTPS REST API, containerpoort 8443 |

Referentie (SharpCoreDB-kant): [`docs/server/ASPIRE_INTEGRATION.md`](https://github.com/MPCoreDeveloper/SharpCoreDB/blob/master/docs/server/ASPIRE_INTEGRATION.md)

## Implementatie in dit repo (SCDMS)

### `src/SCDMS.Aspire.Hosting` → NuGet: `SCDMS.Aspire.Hosting`

- **`ScdmsResource`** (`SCDMSResource.cs`) — `ContainerResource` + `IResourceWithConnectionString`
  (web-URL als connection string). Endpoint-naam `http`, containerpoort 8080.
- **`ScdmsAspireExtensions`** (`ScdmsAspireExtensions.cs`):
  - `AddSCDMS(builder, name, sharpCoreDb = null, imageTag = null, port = null)` — registreert de
    SCDMS-container op `ghcr.io/mpcoredeveloper/scdms` met de container-voorwaarden
    (`SCDMS__EnableHttps=false`, `SCDMS__BindAddress=0.0.0.0`, `SCDMS__DataDirectory=/app/data`,
    update-check uit). Wordt `sharpCoreDb` meegegeven, dan volgt automatisch `WithGrpcReference`.
  - `WithGrpcReference(scdms, sharpCoreDb)` — koppelt het `grpc`-endpoint van de server via
    `SCDMS__DefaultServerHost` / `SCDMS__DefaultServerPort`, zet `SCDMS__DefaultServerUseSsl=true`
    en `SCDMS__DefaultServerAutoConnect=true`.

### Voorbeeld-AppHost: `examples/Aspire/SCDMS.AppHost`

Volledig draaibaar voorbeeld. Starten:

```bash
dotnet run --project examples/Aspire/SCDMS.AppHost/SCDMS.AppHost.csproj
```

Lees `examples/Aspire/SCDMS.AppHost/README.md` voor de lokale-dev-/TLS-opmerkingen.

### CI/CD

- `ci.yml` bouwt de volledige oplossing (`SCDMS.slnx`, inclusief de nieuwe projecten) op
  ubuntu/windows/macos.
- `publish-nuget.yml` packt `SCDMS.Aspire.Hosting` en publiceert naar NuGet.org bij elke `v*`-tag via
  **trusted publishing** (GitHub OIDC → tijdelijke API-key, geen `NUGET_API_KEY`-secret meer; zie
  [nuget-publishing.md](nuget-publishing.md)).
- De SCDMS-image (`ghcr.io/mpcoredeveloper/scdms`) wordt gepubliceerd door `docker-publish.yml`
  bij een `v*`-tag (deel 1 van het issue).

## Opmerkingen

- De SharpCoreDB-servercontainer spreekt **uitsluitend TLS** en heeft een certificaat nodig
  (`Server__Security__TlsCertificatePath`); SCDMS valideert het certificaat van het gRPC-endpoint.
- **Productie:** beëindig TLS op een publiek vertrouwde reverse proxy (patroon in
  `samples/docker/`), precies zoals de compose-sample.
- **Lokale dev:** de servercontainer heeft nog steeds een (dev-)certificaat nodig; lees de
  server-side certificaatopties in de SharpCoreDB `ASPIRE_INTEGRATION.md`. Voor een volledig
  vertrouwde lokale run zonder extra CA-mounts blijft de proxy-topologie van `samples/docker/`
  de aanbevolen route.
