# Pregled arhitekture i SOLID principa poslije faze 10.5.4

Polazište je revizija `81154b6` sa lokalnim izmjenama. Pregled prati [pravila projekta](architecture-rules.md) i opšte kriterijume kvaliteta koda. Posebna pravila drugog predmeta o distribuiranoj bazi, JWT-u, timovima i organizaciji repozitorijuma nisu zahtjevi BOLA Detektora.

## Šta se promijenilo

### Granica između HTTP-a i aplikacije

Upiti za listanje projekata i poslova ranije su koristili izuzetke za neke neispravne vrijednosti. Posebna provjera verzija imala je još jednu kopiju pravila za veličinu stranice.

- [PageSize](../src/BolaDetector.Api/Endpoints/PageSize.cs) čita limit na jednom mjestu za sve tri grupe upita. Podrazumijevana vrijednost je 25, a dozvoljeni opseg 1–100.
- [PageCursor](../src/BolaDetector.Api/Endpoints/PageCursor.cs) čita Base64Url bez bacanja izuzetka za pogrešan format. Provjerava tačnu dužinu, verziju i kanonski zapis. Svaka ruta provjerava pripadnost svojim filterima i, kod posla, projektu.
- [PageBoundary](../src/BolaDetector.Application/Abstractions/Projects/PageBoundary.cs) definiše zajedničke uslove za redoslijed po UTC vremenu i UUID-u. Vrijeme mora odgovarati preciznosti MySQL datetime(6). Isto pravilo koriste HTTP parser i konstruktori aplikacionih upita.

Rizik je promjena značenja već izdatog kursora. Kodiranje i raspored polja ostali su isti. Testovi pokrivaju nastavak stranice, promjenu filtera, neispravno vrijeme, gubitak preciznosti i prazan ID. Neispravan HTTP upit daje 400 prije čitanja liste. Kursor nije dokaz prava na projekat.

### Dosljednost provjere opsega

[ManageDetectionConfigurations](../src/BolaDetector.Application/UseCases/ManageDetectionConfigurations.cs) ranije nije provjeravao sve preduslove koje su primjenjivali slučajevi upotrebe za specifikacije i modele. HTTP provjera nije dovoljna za druge pozivaoce aplikacionog porta.

[ProjectScope](../src/BolaDetector.Application/UseCases/ProjectScope.cs) provjerava identifikator platformskog korisnika, projekat i prekid poziva. Za istoriju verzija provjerava i veličinu stranice i pozitivnu granicu verzije. Poziv sa neispravnim internim argumentima zaustavlja se prije pristupa skladištu. U javnom HTTP toku očekivane greške ulaza i dalje se vraćaju kao klijentske greške.

Provjera oblika ID-a ne utvrđuje vlasništvo. [ProjectOwnerRequirement](../src/BolaDetector.Api/Authorization/ProjectOwnerRequirement.cs) i upiti ograničeni vlasnikom ostaju neophodni. EF adapter pri upisu pod zaključavanjem ponovo provjerava aktuelno stanje projekta. Nisu mijenjane šema, migracije ni SQL skripte.

### Kvar logovanja tokom obrade greške

Windows Event Log bez prava upisa izazvao je dodatni izuzetak dok je middleware obrađivao prvobitni kvar. [PlatformErrorMiddleware](../src/BolaDetector.Api/Endpoints/PlatformErrorMiddleware.cs) sada odvaja prijavu kvara od izbora HTTP odgovora. Za AggregateException koji Microsoft logger vraća pri kvaru provajdera koristi rezervni Trace sa oznakom zahtjeva i tipom greške. Sirovi sadržaj izuzetka i tijelo zahtjeva ostaju izvan poruke.

Testni host ne zavisi od pristupa sistemskom dnevniku. Poseban test namjerno koristi nedostupan provajder i potvrđuje da greška skladišta i dalje vraća sanitizovan 503. Ovo ne garantuje oporavak od proizvoljnog kvara procesa ili od već započetog HTTP odgovora.

## SOLID u ovom rješenju

| Princip | Konkretan dokaz | Granica zaključka |
|---|---|---|
| SRP, jedna odgovornost | API tumači ulaz, Application definiše preduslove upita, Domain donosi poslovne odluke, a EF adapteri upravljaju bazom. | ManageDetectionConfigurations i dalje koordinira jedanaest saradnika. Sljedeća promjena te klase treba da preispita odvajanje provjere kompatibilnosti od upisa verzije. |
| OCP, proširenje preko ugovora | RunDetection dobija generator i izvršioca kroz aplikacione portove. Testni transport može zamijeniti stvarni bez izmjene orkestracije. | Nova poslovna radnja i dalje traži eksplicitna pravila i testove. |
| LSP, zamjenljivost | DetectionPortTests provjerava ponašanje druge implementacije porta. Konfiguracija se predaje kao stabilan snimak. | TestExecution.Result ostaje nullable radi postojećeg ugovora. RunDetection provjerava postuslov tokom rada. |
| ISP, ograničeni interfejsi | Čitanje, prijava i upravljanje stanjem posla koriste odvojene portove. | Store ugovori verzija uključuju i čitanje i upis. Njihovo cijepanje zahtijeva provjeru postojećih implementacija i pozivalaca. |
| DIP, smjer zavisnosti | Unutrašnji slojevi ne zavise od EF-a, ASP.NET Core-a i JSON parsera. Novi test provjerava da javni konstruktori unutrašnjih slojeva ne primaju IServiceProvider. | Provjera konstruktora ne otkriva svaku moguću upotrebu globalnog stanja. |

Registracije servisa ostaju na mjestima sastavljanja. Novi integracioni test gradi DI kontejner sa ValidateScopes i ValidateOnBuild, razrješava RunDetection i provjerava da ulazna konfiguracija i snimak sesije nisu registrovani kao servisi.

## Dodatna zapažanja

- Platforma koristi ASP.NET Core Identity i sesijski cookie. Provjereni su registracija, serverske provjere projekta i centralizovana EF registracija. U pregledanim ručno pisanim EF upitima koristi se FromSqlInterpolated. Pregled nije obuhvatio punu istoriju tajni ni reviziju postavljenog sistema.
- U TypeScript izvorima nije pronađena eksplicitna upotreba any ili unknown. Uključen je strict režim. Ispravljeni su oštećeni znakovi i formatiranje početnog React prikaza.
- Testni servis ostaje izolovan. Opseg izvršenja detektora i javne HTTP rute nisu prošireni. U radu sa izvještajima treba razlikovati tehnički ishod, klasifikaciju i status posla.

## Provjera izmjena

| Provjera | Rezultat |
|---|---|
| Release build rješenja | 0 grešaka, 0 upozorenja |
| NUnit unit testovi | 465 prošlo, uključujući 9 arhitektonskih |
| Odabrana integracija platforme, konfiguracije i EF modela | 133 prošla, 1 preskočen |
| Vlasnička CRUD regresija u kontrolisanom servisu | 1 prošla |
| TypeScript i Vite build | Prošao |
| dotnet format whitespace za izmijenjene C# fajlove ovog pregleda | Prošao |

LiveSchemaMatchesModelAndProjectQueryExecutes zahtijeva lokalnu konekciju BOLA_SCHEMA_READ_CONNECTION koja nije bila podešena. Cijeli integracioni i E2E skup nisu pokretani. Rezultati opisuju provjereni obim i ne predstavljaju potvrdu svih mogućih ponašanja.
