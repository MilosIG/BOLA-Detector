# BOLA Detector — SOLID i Clean Architecture

Modularni .NET 8 detektor za lokalni, kontrolisani REST API. Demo ne zahtijeva bazu, glavni Web API niti frontend. Odsustvo nalaza ne dokazuje sigurnost aplikacije.

## Pokretanje

Iz foldera `BolaDetector`:

```powershell
dotnet build BolaDetector.sln
dotnet test BolaDetector.sln
```

Prvi terminal — testni API:

```powershell
dotnet run --project targets/BolaTestApi --no-launch-profile --urls http://127.0.0.1:5081
```

Drugi terminal — detektor:

```powershell
$env:ALICE_TEST_USER = 'alice'
$env:BOB_TEST_USER = 'bob'
dotnet run --project src/BolaDetector.Demo -- configs/demo-detection.json reports/demo-report.json
```

Vrijednosti alice/bob su sintetički identiteti lokalnog API-ja. Kredencijali se razrješavaju iz `env:` reference tek pri zahtjevu i šalju u `X-Test-User`. Izvještaj ne čuva zaglavlja, kredencijale, sirovo tijelo odgovora niti izvorne poruke HTTP izuzetaka. Imena scenarija, korisnika, resursa i putanja u konfiguraciji moraju biti javni testni metapodaci bez tajni.

Svako izvršavanje validira privatnu kopiju ulazne konfiguracije. Generator,
izvršilac zahtjeva i verifikator koriste isti nepromjenljiv snimak sesije.
Neispravan ulaz daje izlazni kod `1` uz kod greške i putanju do polja.
[Pravila i kodovi validacije](docs/implementation-v3-configuration-validation.md).
[Tok snimka i promjene ugovora](docs/architecture-audit.md#nepromjenljiv-snimak-konfiguracije-po-sesiji).

Argumenti su opcioni: bez njih koriste se kopija konfiguracije uz program i `bola-report.json` u tekućem folderu. Izlazni folder se kreira automatski. Ctrl+C prekida rad. Izlazni kodovi: 0 završen verifikovan demo (može uključivati nalaze), 1 greška konfiguracije/izvještaja, 2 ograničena verifikacija ili HTTP greška, 130 otkazivanje.

## Lokalni CRUD dokumenata

Pokreni `BolaTestApi` direktno na `127.0.0.1:5081` prema komandi iznad. CRUD
rute prihvataju direktne loopback veze i jedno zaglavlje `X-Test-User` sa
vrijednošću `alice` ili `bob`. Docker bridge nije podržan za ove rute.

| Metoda i ruta | Zahtjev | Uspjeh |
| --- | --- | --- |
| `POST /documents` | JSON `{"title":"Novi dokument"}` | `201 Created`, dokument i `Location` |
| `GET /documents/{id}` | Identitet vlasnika | `200 OK` i dokument |
| `PUT /documents/{id}` | Identitet vlasnika i JSON `{"title":"Izmijenjen naslov"}` | `204 No Content` |
| `DELETE /documents/{id}` | Identitet vlasnika | `204 No Content` |

API generiše identifikator i dodjeljuje vlasnika iz zaglavlja. Naslov nakon
uklanjanja okolnih razmaka mora imati 1–200 znakova. Neispravan unos daje
`400`, nedostajući ili nepoznat identitet `401`, tuđi dokument ili nelokalna
veza `403`, a nepoznat identifikator `404`.

```powershell
$headers = @{ 'X-Test-User' = 'alice' }
$baseUri = 'http://127.0.0.1:5081'
$document = Invoke-RestMethod -Method Post -Uri "$baseUri/documents" -Headers $headers `
  -ContentType 'application/json' -Body (@{ title = 'Novi dokument' } | ConvertTo-Json)
$uri = "$baseUri/documents/$($document.id)"
Invoke-RestMethod -Method Get -Uri $uri -Headers $headers
Invoke-RestMethod -Method Put -Uri $uri -Headers $headers `
  -ContentType 'application/json' -Body (@{ title = 'Izmijenjen naslov' } | ConvertTo-Json)
Invoke-RestMethod -Method Delete -Uri $uri -Headers $headers
```

CRUD dokumenti postoje u memoriji do brisanja ili ponovnog pokretanja API-ja.
Rute Read demonstracije koriste zasebne početne dokumente `doc-1` i `doc-2`.

### Autorizovana sekvenca dokumenata

Uz pokrenut lokalni API i postavljen `ALICE_TEST_USER=alice`:

```powershell
dotnet run --project src/BolaDetector.Demo -- --document-sequence configs/demo-detection.json
```

Demo prikazuje JSON rezultate kreiranja, čitanja, provjere stanja, izmjene,
brisanja i potvrde odsustva privremenog dokumenta. Izlazni kodovi su `0` za
uspjeh, `1` za grešku i `130` za otkazivanje.
[Model, pravila izvršavanja i testovi](docs/implementation-v4-multi-step-sequences.md).

JSON sadrži i `Lifecycle` sa očekivanim i opaženim vlasništvom, istorijom
koraka, potvrdom brisanja i preostalim obavezama čišćenja.
[Model životnog ciklusa i ograničenja](docs/implementation-v5-1-resource-lifecycle-modeling.md).

Lokalni API podržava oporavak poslije izgubljenog Create odgovora putem
ključa ograničenog na vlasnika i namjeru kreiranja.
[Pouzdano kreiranje i čišćenje](docs/implementation-v5-2-reliable-creation-and-cleanup.md).

## Raspored projekta

```text
src/
  BolaDetector.Domain/
    Access/ Projects/ Resources/ Scenarios/ Findings/
  BolaDetector.Application/
    Abstractions/      # ugovori grupisani po ulozi
    Models/            # konfiguracija, izvršavanje, izvještaji
    UseCases/          # RunDetection
  BolaDetector.Engine/
    Authorization/ Scenarios/ Execution/
  BolaDetector.Infrastructure/
    Configuration/ DependencyInjection/ Http/ OpenApi/
    Persistence/ Reporting/ Security/ Serialization/ Verification/
  BolaDetector.Api/
    Endpoints/
  BolaDetector.Demo/
    Presentation/
  BolaDetector.Web/src/
    App.tsx main.tsx style.css
targets/BolaTestApi/
  Documents/ Endpoints/
tests/
  BolaDetector.UnitTests/
    Architecture/ Authorization/ Execution/ Findings/ Fixtures/ Http/ Scenarios/
  BolaDetector.IntegrationTests/
    Detection/ Reporting/
  BolaDetector.EndToEndTests/  # procesni NUnit testovi
configs/
reports/
docs/
```

Svaki javni produkcioni tip ima zaseban fajl. Domain nema projektnih zavisnosti. Application zavisi samo od Domain-a. Engine zavisi od Application/Domain i nema NuGet ni framework referenci. Infrastructure implementira portove, koristi Engine i sadrži HTTP, JSON, OpenAPI i EF detalje. Api i Demo biraju konkretne adaptere u composition root-u.

Namespace-i Domain/Application/Engine zadržani su gdje je moguće radi jednostavnije migracije; tehnički tipovi premješteni su u Infrastructure namespace. `TestExecution` i konfiguracioni/izvještajni DTO-i sada pripadaju Application-u. Promijenjen je konstruktor DetectionEngine-a; koristi DI ili njegove portove. `IDetectionEngine.ExecuteAsync`, JSON konfiguracija i format izvještaja ostali su sačuvani.

## Algoritam

1. `RunDetection` vodi kompletno izvršavanje preko `IScenarioGenerator` i `IDetectionEngine`.
2. `BolaScenarioGenerator` kombinuje operacije, kompatibilne resurse i sve identitete. Bira tačno jedno eksplicitno pravilo prema tipu resursa i akciji. Očekivanu dozvolu dobija od `IAuthorizationOracle`, koji delegira pravilu `AccessRule.Allows` u Domain-u: tip, vlasništvo i organizacija.
3. `DetectionEngine` orkestrira scenario preko `IScenarioRequestExecutor`: prvo zahtjev vlasnika za kontrolni odgovor, zatim zahtjev testiranog identiteta.
4. `HttpScenarioRequestExecutor` provjerava adresu, URL-kodira `{id}`, razrješava identitet i šalje zahtjev. Timeout, HTTP greške i preveliki odgovori imaju kontrolisane rezultate; otkazivanje pozivaoca se propagira.
5. `JsonReadEvidenceVerifier` provjerava uspješan kontrolni odgovor, JSON `id` i eksplicitna neprazna `protectedProperties`. Poredi ID i zaštićena polja; dokaz predstavlja njihov SHA-256 otisak bez sirovog sadržaja.
6. Domenski `FindingAnalyzer` klasifikuje nalaz. `JsonDetectionReportWriter` čuva javni rezultat, a `ConsoleReportPresenter` ga prikazuje.

Podržani su samo GET/read, jedan korak i jedan `{id}`. Dozvoljeno odredište je isključivo `http://127.0.0.1:5081`; produkciona DI registracija isključuje redirect, proxy i cookies. Timeout je 1–60 sekundi, a najveće tijelo odgovora 64 KiB. JSON vrijednosti se porede strukturno; odabrana zaštićena polja treba da budu stabilna tokom testa i da zaista sadrže zaštićene podatke.

## Klasifikacija i očekivani rezultat

| Kategorija | Značenje |
| --- | --- |
| ConfirmedViolation | Nedozvoljenom korisniku vraćeni su ID i zaštićena polja koja se podudaraju s provjerenim odgovorom vlasnika. |
| PotentialViolation | Uspješan status bez dovoljno dokaza o otkrivanju zaštićenih podataka. |
| LimitedVerification | Neuspjela kontrola, HTTP greška ili odgovor koji ne dozvoljava pouzdan zaključak. |
| NoViolationObserved | Dozvoljeno čitanje je provjereno ili je tuđi pristup odbijen bez dokazanog otkrivanja podataka. |

Status 200 sam nije dokaz. Ni status 403 ne isključuje nalaz ako tijelo sadrži dokazane zaštićene podatke. Sačuvan je analizator promjene stanja između dva čitljiva snimka istog resursa, ali HTTP izvršavanje izmjena još nije implementirano.

Demo generiše 2 operacije × 2 resursa × 2 identiteta = 8 scenarija: 4 pozitivna i 4 negativna. Sigurna ruta vlasnicima vraća 200, drugima 403. Ranjiva ruta vraća tuđe dokumente i daje dva ConfirmedViolation nalaza.

```text
bob    GET /secure/documents/doc-1      expected=False HTTP=403 NoViolationObserved
bob    GET /vulnerable/documents/doc-1  expected=False HTTP=200 ConfirmedViolation
alice  GET /vulnerable/documents/doc-2  expected=False HTTP=200 ConfirmedViolation
```

Stvarni izvještaj: [reports/demo-report.json](reports/demo-report.json).

## Provjere i ograničenja

JSON adapter priprema dokaze iz već prikupljenih snimaka, a domenski
analizator klasifikuje ishod. [Priprema dokaza i migracija ugovora](docs/architecture-audit.md#priprema-dokaza-i-domenska-klasifikacija).

.NET rješenje se kompajlira i prolazi **80 jediničnih i 24 integraciona
testova**. Integracioni testovi koriste stvarni ASP.NET pipeline preko
TestServer-a i pokrivaju CRUD, vlasništvo, validaciju, nelokalne veze i
postojeće ponašanje Read demonstracije.

Procesni E2E testovi pokrivaju autorizovani CRUD, autorizovani Read CLI i
CLI grešku konfiguracije. Za Read CLI test treba slobodan loopback port
`5081`. [Preduslovi, komande i čišćenje](tests/BolaDetector.EndToEndTests/README.md).

[Arhitektonska revizija i dokazna matrica](docs/architecture-audit.md)
navode granice validirane konfiguracije, preostala odstupanja i rezultate
završne provjere.

Detektor podržava čitanje u jednom koraku. CRUD operacije pripadaju lokalnom
testnom API-ju. OpenAPI importer je sačuvan, ali demo koristi eksplicitne
operacije iz JSON-a. YAML fajlovi su primjeri budućeg ugovora bez loadera.
Testni header predstavlja sintetički identitet lokalne aplikacije.

## Autorizovana sekvenca povezanih resursa

Iz direktorija rješenja pokreni `dotnet run --project src/BolaDetector.Demo -c Release -- --related-resource-sequence`.
Demonstracija u memoriji kreira dokument i prilog, zasebno provjerava vezu i izmjenu stanja,
zatim uklanja prilog prije dokumenta i potvrđuje odsustvo oba resursa.
[Model i provjera faze 5.3](docs/implementation-v5-3-resource-relationships-and-state-tracking.md).

Za HTTP varijantu prvo pokreni kontrolisani API u zasebnom terminalu.

```powershell
dotnet run --project targets/BolaTestApi -c Release --no-launch-profile -- --urls http://127.0.0.1:5081
dotnet run --project src/BolaDetector.Demo -c Release -- --related-resource-http-sequence
```

HTTP demonstracija koristi sintetički identitet Alice i isti redoslijed koraka kao memorijska demonstracija.
[HTTP ugovori i provjera faze 5.4](docs/implementation-v5-4-related-resource-http-integration.md).

## Analiza zabilježenih izmjena

Pokreni `dotnet run --project src/BolaDetector.Demo -c Release -- --recorded-write-analysis`
za sintetičke primjere. Dodaj `--authorized-lifecycle` za analizu opažanja iz autorizovane
memorijske sekvence. [Klasifikacija dokaza i provjera faze 6.1](docs/implementation-v6-1-write-evidence-analysis.md).

## Analiza zabilježenih brisanja

Pokreni `dotnet run --project src/BolaDetector.Demo -c Release -- --recorded-delete-analysis`
za sintetičke primjere. Opcija `--authorized-lifecycle` dodaje opažanja autorizovane
memorijske sekvence. [Klasifikacija i provjera faze 6.2](docs/implementation-v6-2-delete-evidence-analysis.md).

## Objedinjeni izvještaj o dokazima

Pokreni `dotnet run --project src/BolaDetector.Demo -c Release -- --unified-detection-analysis`
za zajednički izvještaj sa sintetičkim Read, Write i Delete dokazima.
Opcija `--authorized-lifecycle` dodaje opažanja iz autorizovane memorijske sekvence.
[Arhitektura i provjera faze 6.3](docs/implementation-v6-3-detection-engine-integration.md).

## Evaluacija dokaza

Pokreni `dotnet run --project src/BolaDetector.Demo -c Release -- --evaluate-detection`
za verzionirani skup sintetičkih i snimljenih primjera. Opcija `--authorized-lifecycle`
dodaje memorijska opažanja. Opcija `--authorized-http-lifecycle` dodaje i HTTP opažanja
i zahtijeva kontrolisani lokalni API na portu 5081.
[Metodologija i rezultati faze 6.4](docs/implementation-v6-4-validation-and-evaluation.md).

## Pregled OpenAPI specifikacije

```powershell
dotnet run --project src/BolaDetector.Demo -c Release -- --inspect-openapi configs/openapi-example.json
dotnet run --project src/BolaDetector.Demo -c Release -- --inspect-openapi configs/openapi-example.yaml
```

Pregled učitava lokalnu OpenAPI 3.0.x specifikaciju i prikazuje metapodatke i dijagnostiku.
[Ugovor pregleda i rezultati faze 7.1](docs/implementation-v7-1-openapi-specification-parsing.md).

Pokreni `dotnet run --project src/BolaDetector.Demo -c Release -- --discover-openapi configs/openapi-example.json`
za operacije i kandidate za resurse, identifikatore i veze. Komanda radi i sa YAML
specifikacijom. Kandidati zahtijevaju eksplicitno mapiranje prije upotrebe u scenariju.
[Pravila otkrivanja i provjera faze 7.2](docs/implementation-v7-2-operation-and-resource-discovery.md).

Pokreni `dotnet run --project src/BolaDetector.Demo -c Release -- --map-openapi configs/openapi-example.json configs/openapi-example-mapping.json`
za validaciju eksplicitnog mapiranja kandidata na postojeći model autorizacije.
[Format mapiranja i provjera faze 7.3](docs/implementation-v7-3-authorization-model-mapping.md).

### Pokrivenost autorizacione politike

Pokreni analizu iz direktorija rješenja.

```powershell
dotnet run --project src/BolaDetector.Demo -c Release -- --analyze-openapi-coverage configs/openapi-example.json configs/openapi-example-mapping.json
dotnet run --project src/BolaDetector.Demo -c Release -- --analyze-openapi-coverage configs/openapi-example.yaml configs/openapi-example-mapping.json
```

Komanda lokalno validira mapiranje i model te prikazuje očekivane odluke po operaciji i kategoriji pristupa. Oba primjera daju jedan očekivano dozvoljen i dva očekivano odbijena logička slučaja. Izlazni kod 0 označava uspješnu validaciju i analizu, uključujući mapiranje bez podobnih operacija. Kod 1 označava neispravan ili nepotpun ulaz, a 130 otkazivanje.

Analiza ne izvršava autorizacione testove i ne otkriva ranjivosti. [Izvještaj faze 7.4.1](docs/implementation-v7-4-1-authorization-policy-coverage.md)

### Logički plan provjere autorizacije

```powershell
dotnet run --project src/BolaDetector.Demo -c Release -- --plan-openapi-verification configs/openapi-example.json configs/openapi-example-mapping.json
dotnet run --project src/BolaDetector.Demo -c Release -- --plan-openapi-verification configs/openapi-example.yaml configs/openapi-example-mapping.json
```

Plan iz analize pokrivenosti preuzima očekivane odluke i opisuje cilj provjere i potrebne dokaze. Jedan zapis može predstavljati više logičkih slučajeva. Izlazni kod 0 označava uspješno planiranje, uključujući mapiranje bez podobnih operacija. Kod 1 označava neispravan ili nepotpun ulaz, a 130 otkazivanje. [Izvještaj faze 7.4.2](docs/implementation-v7-4-2-logical-verification-planning.md)

### Integrisana provjera OpenAPI toka

```powershell
dotnet run --project src/BolaDetector.Demo -c Release -- --validate-openapi-workflow configs/openapi-example.json configs/openapi-example-mapping.json
dotnet run --project src/BolaDetector.Demo -c Release -- --validate-openapi-workflow configs/openapi-example.yaml configs/openapi-example-mapping.json
```

Izvještaj povezuje otkrivene operacije, potvrđena mapiranja, opisne ugovore parametara, pokrivenost politike i logički plan. Kod 0 označava validan tok, uključujući ishod `Incomplete` za nedostajuće kontekste ili mapiranje bez podobnih operacija. Kod 1 označava grešku, a 130 otkazivanje. Komanda radi lokalno i ne izvršava autorizacione testove. [Izvještaj faze 7.5](docs/implementation-v7-5-openapi-integration-and-validation.md)

### Artefakt zabilježenih dokaza

```powershell
dotnet run --project src/BolaDetector.Demo -c Release -- --replay-artifact-demo
```

Demonstracija lokalno prikazuje verzionisane artefakte za Read, Write i Delete, uključujući nepotpun dokaz i odbijanje nepodržane verzije. Artefakt čuva zabilježenu klasifikaciju, porijeklo i tipizirane dokaze. Formiranje artefakta ne reprodukuje ranjivost niti šalje zahtjeve. [Izvještaj faze 8.1](docs/implementation-v8-1-replay-artifact-modeling.md)

### Lokalno spremanje artefakata dokaza

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-artifact-persistence-demo
```

Demonstracija sprema i ponovo učitava pripremljene artefakte u vlastitom privremenom direktoriju. Učitavanje provjerava verziju, strukturu i identitet zapisa, a spremanje čuva postojeće odredišne datoteke. [Izvještaj faze 8.2](docs/implementation-v8-2-replay-artifact-persistence.md)

### Ponovna analiza zabilježenih dokaza

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-engine-demo
```

Demonstracija ponovo klasifikuje pripremljene Read, Write i Delete dokaze iz validiranih artefakata. Izvještaj čuva izvornu odluku i prikazuje nezavisno izračunati ishod ili razlog zbog kojeg izračun nije dostupan. Analiza koristi zabilježene dokaze. Ne prikuplja nova opažanja i ne šalje zahtjeve API-ju. [Izvještaj faze 8.3](docs/implementation-v8-3-replay-engine.md)

### Poređenje presuda nakon ponovne analize

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-comparison-demo
```

Demonstracija poredi izvorne i izračunate presude na pripremljenim dokazima. Izvještaj sadrži stope slaganja, matricu prelaza i statistiku po operaciji i porijeklu dokaza. Slaganje opisuje dosljednost klasifikacije. [Izvještaj faze 8.4](docs/implementation-v8-4-replay-result-comparison.md)

### Integrisani offline replay tok

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-workflow-demo
```

Demonstracija prikazuje statuse faza, statistiku poređenja, očekivane greške i ekvivalentnost rezultata nakon učitavanja lokalnog artefakta verzije 1. Koristi pripremljene dokaze i ne prikuplja nova opažanja autorizacije. [Izvještaj faze 8.5](docs/implementation-v8-5-replay-integration-and-validation.md)

### OpenAPI integracija za autorizovano čitanje

Pokreni kontrolisani lokalni API na portu 5081 u prvom terminalu.

```powershell
dotnet run --project targets/BolaTestApi -c Release --no-build --no-launch-profile -- --urls http://127.0.0.1:5081
```

U drugom terminalu pokreni demonstraciju iz direktorija rješenja.

```powershell
$env:ALICE_TEST_USER = 'alice'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --openapi-read-integration-demo configs/openapi-owner-read.yaml configs/openapi-owner-read-mapping.json
```

Demonstracija povezuje eksplicitno mapirani OpenAPI 3.0.x GET za inicijalni dokument sa jednom autorizovanom opservacijom vlasnika. Izvještaj zadržava operaciju, pravilo i rezultat provjere identiteta resursa i zaštićenih podataka. Obuhvat je jedan lokalni slučaj vlasnika. [Izvještaj faze 8.6.1](docs/implementation-v8-6-1-openapi-to-read-integration.md)

### Poboljšana provjera Read dokaza

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --read-evidence-improvements-demo
```

Offline demonstracija koristi sintetički JSON i isti verifikator kao Read tok. Izvještaj prikazuje identitet resursa, dostupnost konfigurisanih polja i rezultate poređenja bez njihovih vrijednosti. [Izvještaj faze 8.6.2](docs/implementation-v8-6-2-read-evidence-improvements.md)

### OpenAPI Read nad resursom kreiranim tokom izvršavanja

Pokreni kontrolisani API na portu 5081 kao u prethodnom primjeru. U drugom terminalu, iz direktorija rješenja, pokreni:

```powershell
$env:ALICE_TEST_USER = 'alice'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --openapi-lifecycle-read-demo configs/openapi-lifecycle-read.yaml configs/openapi-lifecycle-read-mapping.json
```

Tok kreira dokument i prilog, veže OpenAPI slučaj za potvrđeni ID dokumenta, provjerava Read vlasnika i uklanja prilog prije dokumenta. Izvještaj sadrži porijeklo vezivanja, poređenje zaštićenog naslova i ishod čišćenja. Obuhvat je autorizovana osnovica vlasnika na lokalnom API-ju. [Izvještaj faze 8.6.3](docs/implementation-v8-6-3-lifecycle-and-detection-integration.md)

### OpenAPI Read sekvenca s više identiteta

Pokreni kontrolisani API na portu 5081 kao u prethodnom primjeru. Iz direktorija rješenja pokreni demonstraciju u drugom terminalu.

```powershell
$env:ALICE_TEST_USER = 'alice'
$env:BOB_TEST_USER = 'bob'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --multi-identity-sequence-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/multi-identity-read-sequence.json
```

Alice i Bob čitaju svoje dinamički kreirane dokumente u zajedničkom izvršavanju. Sekvenca bilježi i logičke odluke za Boba nad dokumentom Alice i za Carol iz druge organizacije. Logički koraci ne šalju HTTP zahtjeve i Carol ne traži kredencijal. [Izvještaj faze 8.6.4](docs/implementation-v8-6-4-multi-identity-sequence-integration.md)

### Integrisani Read, Write i Delete dokazi

Pokreni lokalni API na portu 5081 kao u prethodnom primjeru. Iz direktorija rješenja pokreni:

```powershell
$env:ALICE_TEST_USER = 'alice'
$env:BOB_TEST_USER = 'bob'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --runtime-evidence-integration-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/runtime-evidence-sequence.json
```

Tok provjerava dva autorizovana OpenAPI čitanja dokumenata te izmjenu i brisanje priloga vlasnika kroz kontrolisani lifecycle profil. Write i Delete dokazi potiču iz zasebnih opažanja prije i poslije operacije. Nevlasnički slučajevi ostaju logičke odluke bez HTTP zahtjeva. [Izvještaj faze 8.6.5](docs/implementation-v8-6-5-runtime-evidence-integration.md)

### Sljedivost nalaza i svježe izvršavanje autorizovane sekvence

Pokreni kontrolisani API na portu 5081. Iz direktorija rješenja pokreni:

```powershell
$env:ALICE_TEST_USER = 'alice'
$env:BOB_TEST_USER = 'bob'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --finding-reproduction-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/runtime-evidence-sequence.json
```

Demonstracija poredi Read, Write i Delete dokaze iz prvog izvršavanja i svježeg ponavljanja s novim resursima. Nevlasnički koraci ostaju logičke odluke, a pokušaj odabira takvog koraka za reprodukciju prijavljuje `Unsupported`. [Izvještaj faze 8.6.6](docs/implementation-v8-6-6-finding-traceability-and-reproduction.md)

### Validacija integrisanog jezgra

Ista komanda `--finding-reproduction-demo` prikazuje ishod integracije, OpenAPI faze oba izvršavanja, potpunost sljedivosti i nezavisnost vezivanja resursa. Izvještaj faze 8.6.7 opisuje provjerene invarijante, pokrivenost zahtjeva teze i preduslove za minimizaciju. [Izvještaj faze 8.6.7](docs/implementation-v8-6-7-core-integration-validation.md)

### Generisanje izvršive OpenAPI sekvence

Pokreni lokalni API na portu 5081. Iz direktorija rješenja pokreni:

```powershell
$env:ALICE_TEST_USER = 'alice'
$env:BOB_TEST_USER = 'bob'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --generate-executable-sequence-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/executable-sequence-lifecycle.json
```

Ulaz navodi resurse, vlasnike, veze i opcione namjere izmjene ili brisanja priloga. Generator izvodi izvršive Read korake iz podržanog OpenAPI mapiranja i mutacije iz eksplicitnih namjera. Nevlasnički slučajevi ostaju logički. [Izvještaj faze 8.7.1](docs/implementation-v8-7-1-executable-scenario-generation.md)

### Kontrolisana provjera autorizacije

Uz lokalni API na portu 5081 i postojeće sintetičke kredencijale za Alice i Boba, pokreni:

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --controlled-authorization-verification-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/executable-sequence-lifecycle.json
```

Izvještaj odvaja opažene vlasničke Read rezultate od logičkih nevlasničkih slučajeva. Postojeći integracioni test zasebno provjerava opaženo odbijanje u istoj organizaciji. [Izvještaj faze 8.7.2](docs/implementation-v8-7-2-controlled-authorization-verification.md)

### Runtime provjera promjena stanja

Uz projektni API na portu 5081 i sintetičke kredencijale Alice i Boba, iz direktorija rješenja pokreni:

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --runtime-state-change-verification-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/executable-sequence-lifecycle.json
```

Objedinjeni autorizacioni izvještaj pokriva dva vlasnička Read koraka te Write i Delete priloga s tačnim redoslijedom nezavisnih opažanja. Nevlasnički slučajevi ostaju logički. [Izvještaj faze 8.7.3](docs/implementation-v8-7-3-runtime-state-change-verification.md)

### Provjera prethodno prikupljenih HTTP opažanja

Komanda `--controlled-authorization-verification-demo` prihvata opcioni četvrti argument s lokalnim JSON snimkom opažanja. U tom režimu validira OpenAPI i prikazuje korelaciju, dokaze i presudu bez pokretanja HTTP ili lifecycle izvršavanja. [Format snimka i ograničenja](docs/implementation-v8-7-5-runtime-evidence-integration-and-traceability.md)

Opcije `--redact-to` i `--review-redacted` iste komande izvoze i provjeravaju verzionirani artefakt bez tijela odgovora i zaglavlja. [Upute za redigovanje i provjeru integriteta](docs/implementation-v8-7-6-redacted-capture-provenance-and-integrity.md)

Opcija `--compare-captures` poredi dva nezavisno prikupljena snimka offline. [Poređenje dokaza i granice reprodukcije](docs/implementation-v8-8-finding-evidence-comparison.md)

### Zavisnosti izvršive sekvence

Generator izlaže provjereni graf zavisnosti za logičke korake, resurse, autorizaciju, dokaze i čišćenje. Graf koristi postojeće deklaracije zavisnosti i nudi deterministički topološki redoslijed za pregled. Izvršavanje zadržava deklarisani redoslijed koraka i postojeće čišćenje. [Izvještaj faze 9.1](docs/implementation-v9-1-sequence-dependency-modeling.md)

### Redukcija sintetičke regresione sekvence

Komanda `--regression-sequence-reduction-demo` prikazuje strukturno poređenje. Opcija `--validate-execution` dodatno pokreće obje sekvence u zasebnim memorijskim skladištima i poredi tri funkcionalne provjere. [Upotreba i rezultati faze 9.5](docs/implementation-v9-5-regression-sequence-integration-and-validation.md)

### Očuvanje dokaza pri izmjeni sekvence

Offline procjena provjerava da li kandidat čuva referencu na nalaz, autorizacijski kontekst, potrebne korake, zavisnosti i obaveze čišćenja. Semantičku procjenu zasniva na dostupnim koreliranim opažanjima. [Izvještaj faze 9.2](docs/implementation-v9-2-evidence-preservation-criteria.md)

## Ostali dijelovi šablona

Glavni `BolaDetector.Api` ima MySQL/EF Core/Identity osnovu. Demo se pokreće zasebno. Projekat koristi Database First. Fizičku šemu definišu lokalne SQL skripte u direktoriju `database/scripts/`, a primjenjuju se ručno kroz MySQL Workbench. Akademski zahtjev zabranjuje dodavanje SQL skripti, dumpova i fizičkih datoteka baze u Git commit ili njihovo slanje na GitHub, uključujući kopije u arhivama i dokumentaciji. Dokumentacija šeme pripada repozitoriju. Lokalni MySQL podaci ostaju u Docker volumenu.

1. Na praznoj šemi `bola` jednom izvrši lokalnu skriptu `001_identity_schema.sql`, zatim `001_identity_schema_verify.sql`. Ako Identity tabele već postoje, provjeri ih bez ponovnog izvršavanja prve skripte. [Postupak za Identity šemu](docs/implementation-v10-2-2-identity-database-schema.md)
2. Poslije provjere Identity ključa, jednom izvrši lokalnu skriptu `002_project_configuration_schema.sql`, zatim pokreni `002_project_configuration_schema_verify.sql` za provjeru. [Postupak za projekte i verzije konfiguracije](docs/implementation-v10-2-3-project-and-configuration-tables.md)
3. Nakon provjere šeme 002 jednom izvrši lokalnu skriptu `003_detection_run_finding_schema.sql`, zatim pokreni `003_detection_run_finding_schema_verify.sql`. [Postupak za pokretanja detekcije, izvršenja scenarija i nalaze](docs/implementation-v10-2-4-detection-run-and-finding-tables.md)
4. Nakon provjere šeme 003 jednom izvrši lokalnu skriptu `004_report_lifecycle_schema.sql`, zatim pokreni `004_report_lifecycle_schema_verify.sql`. [Postupak za izvještaje, procjene i životni ciklus resursa](docs/implementation-v10-2-5-report-and-lifecycle-tables.md)
5. Nakon provjere šeme 004 jednom izvrši lokalnu skriptu `005_replay_artifact_schema.sql`, zatim pokreni `005_replay_artifact_schema_verify.sql`. Očekuj 19 osnovnih tabela i 66 rezultata `PASS`. [Postupak za artefakte i rezultate ponovne analize](docs/implementation-v10-2-6-replay-artifact-tables.md)
6. Nakon svih metapodatkovnih provjera, zaustavi lokalne procese koji upisuju podatke i otvori novu Workbench sesiju za `bola`. Pokreni ignorisanu lokalnu skriptu `006_database_schema_validation.sql` prema postupku za validaciju. Očekuj 149 testnih i tri kontrolna rezultata `PASS`, bez preostalih sintetičkih zapisa i validacione procedure. [Postupak i matrica validacije](docs/implementation-v10-2-7-database-schema-validation.md)

Test upisa kroz EF Core pokreni uz eksplicitno postavljenu varijablu `BOLA_PERSISTENCE_TEST_CONNECTION` za lokalnu bazu. [Postupak i granice integracije](docs/implementation-v10-2-9-backend-persistence-integration.md)

Registracija je podrazumijevano isključena. Za lokalnu HTTPS provjeru koristi `Registration__Enabled=true` i antiforgery token. [Ugovor za registraciju i provjera na MySQL-u](docs/implementation-v10-3-2-user-registration.md)

Prijava i odjava koriste Identity kolačić i antiforgery token preko HTTPS-a. [Ugovor sesije, lokalna konfiguracija ključeva i MySQL provjera](docs/implementation-v10-3-3-login-and-session-management.md)

`GET /api/auth/me` preko HTTPS-a vraća `id`, `email` i `emailConfirmed` za aktivnu sesiju, odnosno `401` kada sesija nije važeća. Poziv ne zahtijeva antiforgery token. [Ugovor za trenutnog korisnika](docs/implementation-v10-3-4-current-user-management.md)

`GET /api/projects` vraća projekte autentikovanog vlasnika. Provjera pristupa pojedinačnom projektu koristi vlasništvo i stanje arhive iz baze i dostupna je budućim rutama. [Autorizacija pristupa projektima](docs/implementation-v10-3-5-resource-based-authorization.md)

[Validacija autentikacije i autorizacije, rezultati testova i otvorene MySQL provjere](docs/implementation-v10-3-6-authentication-and-authorization-validation.md)

`POST /api/projects` kreira aktivan projekt za autentikovanog vlasnika. Zahtjev koristi HTTPS, Identity kolačić i antiforgery token. [Ugovor i provjera kreiranja projekta](docs/implementation-v10-4-2-project-creation.md)

`GET /api/projects?view=managed` vraća stranicu projekata po stanju arhive. `GET /api/projects/{projectId}` prikazuje detalje vlasniku. Odgovor pri kreiranju upućuje na tu rutu kroz `Location`. [Ugovor i provjera liste i detalja](docs/implementation-v10-4-3-project-listing-and-details.md)

Vlasnik može preimenovati aktivan projekt te arhivirati ili vratiti svoj projekt. Promjene i postojeći upisi koji zahtijevaju aktivan projekt koriste isti zaključani red u MySQL transakciji. [Ugovor i provjera promjena projekta](docs/implementation-v10-4-4-project-update-and-archiving.md)

Vlasnik može učitati OpenAPI 3.0.x specifikaciju u JSON ili YAML formatu, pregledati verzije i preuzeti izvorni sadržaj. Arhivirani projekti dopuštaju čitanje postojećih verzija. [Ugovor i provjera upravljanja OpenAPI specifikacijama](docs/implementation-v10-4-5-openapi-specification-management.md)

Vlasnik može validirati i sačuvati nepromjenljivu verziju autorizacionog modela. Validacija koristi postojeća pravila detektora bez izvršavanja zahtjeva prema ciljnom API-ju. [Ugovor i provjera autorizacionih modela](docs/implementation-v10-4-6-authorization-model-management.md)

Vlasnik može validirati i sačuvati nepromjenljivu konfiguraciju detekcije povezanu sa tačno odabranim verzijama modela i specifikacije. Validacija se izvodi bez mrežnih poziva. [Ugovor i provjera konfiguracija detekcije](docs/implementation-v10-4-7-detection-configuration-management.md)

[Prihvatna provjera upravljanja projektima i otvorene MySQL provjere](docs/implementation-v10-4-8-project-management-validation.md)

[Predložena arhitektura i API za pokretanja detekcije](docs/implementation-v10-5-1-detection-run-architecture-and-api-design.md)

Vlasnik aktivnog projekta može prijaviti pokretanje detekcije s tačno odabranom verzijom konfiguracije. Prijava upisuje stanje `submitted`. [Ugovor i provjera prijave pokretanja](docs/implementation-v10-5-2-detection-run-creation.md)

Vlasnik aktivnog ili arhiviranog projekta može čitati stranicu pokretanja i pojedinačne metapodatke putem URI-ja iz `Location` zaglavlja. [Ugovor i provjera čitanja pokretanja](docs/implementation-v10-5-3-detection-run-listing-and-details.md)

Interni servis primjenjuje pravila životnog ciklusa uz transakcijsko zaključavanje projekta i runa. Pokretanje detekcije i javno otkazivanje ostaju za kasnije faze. [Pravila i provjera životnog ciklusa](docs/implementation-v10-5-4-detection-run-lifecycle-management.md)

Git pravila isključuju lokalni direktorij baze i uobičajene formate skripti, dumpova i datoteka baze. Provjeri sadržaj pripremljen za commit jer pravila ignorišu nove datoteke prema putanji i nazivu, a Git i dalje pamti ranije praćene datoteke.

Compose definiše bazu, glavni API i testni API. EF Core mapiranja aplikacionih tabela nalaze se u Infrastructure sloju. [Postupak za Database First reverse engineering](docs/implementation-v10-2-8-ef-core-reverse-engineering.md) opisuje kako ponoviti generisanje u izolovanom direktoriju. Za pokretanje React šablona koristi `cd src/BolaDetector.Web`, `npm install` i `npm run dev`.

[Primjena SOLID principa i arhitektonske granice](docs/solid-architecture.md). [Istorijski zapis prve implementacije](docs/implementation-v1.md).
