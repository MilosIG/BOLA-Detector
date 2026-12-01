# Domenski rječnik

Očekivana odluka potiče iz eksplicitnog modela. HTTP odgovor i provjereni
dokazi predstavljaju opaženo ponašanje. Klasifikator poredi te dvije strane.

| Termin | Značenje i odgovornost | Kontekst i povezani tipovi |
| --- | --- | --- |
| API projekat | Evidencija API-ja, njegove adrese i specifikacije | Platforma, `ApiProject`, `IApiProjectReader` |
| Operacija | Identifikator, HTTP metoda i predložak putanje | Detektor, `ApiOperation`, `ConfiguredOperation` |
| Testni identitet | Subjekt pristupa s organizacijom, ulogom i referencom na kredencijal | Detektor, `TestIdentity`, `ConfiguredIdentity`, `ITestCredentialProvider` |
| Nalog platforme | Identitet korisnika glavnog ASP.NET Core API-ja | Platforma, `IdentityUser` |
| Organizacija | Granica pripadnosti identiteta i resursa | Autorizacija, `Organization`, `TestIdentity.OrganizationId`, `TestResource.OrganizationId` |
| Resurs | Objekat ciljnog API-ja s ID-em, tipom i vlasnikom | Autorizacija, `TestResource` |
| Vlasništvo | Veza između ID-a resursa i identiteta njegovog vlasnika | Detektor, `TestResource.OwnerId`, `AccessRule`. U testnom API-ju vlasnika predstavlja `TestDocument.Owner`. |
| Pravilo pristupa | Uslovi pripadnosti tipu, vlasništva i organizacije za datu akciju | Autorizacija, `AccessRule`, `AuthorizationOracle`. Politika označava skup primjenjivih pravila. |
| Scenario | Kontekst očekivane odluke, identiteti, resurs i operacije | Detektor, `TestScenario` |
| Korak scenarija | Konfigurisana operacija u `TestScenario.Steps`. Izvršilac trenutno prihvata jedan GET korak. | Detektor, `ApiOperation`, `DetectionEngine` |
| Kontrolni odgovor | Odgovor dobijen identitetom vlasnika za provjeru dokaza | Detektor, `ObservedResponse`, `IReadEvidenceVerifier` |
| Snimak resursa | Zabilježena čitljivost, identifikator i sadržaj prije pripreme dokaza | Application, `ResourceSnapshot` |
| Poređenje snimaka | Ishod poređenja dva upotrebljiva snimka, jednaki, različiti ili bez pouzdanog poređenja | Domain, `SnapshotComparison` |
| Dokaz o snimljenoj izmjeni | Nepromijenjeno stanje, namjeravana izmjena, druga izmjena ili neupotrebljiv dokaz | Domain, `RecordedWriteEvidence` |
| Dokaz | Podatak potreban za opravdavanje klasifikacije, npr. podudaranje polja i otisak | Analiza, `ReadEvidence`, `FindingAnalysis` |
| Izvršavanje | Jedno pokretanje scenarija s ID-em, vremenom i ishodom | Aplikacija, `TestExecution`, `ExecutionStatus` |
| Klasifikacija | Ocjena rezultata provjere autorizacije | Analiza, `FindingVerdict`, `FindingAnalyzer` |
| Nalaz | Potvrđeno ili potencijalno kršenje povezano s izvršavanjem | Detektor, `VulnerabilityFinding` |
| Rezultat scenarija | Javni pregled očekivanja, opažanja, klasifikacije i dokaza | Izvještavanje, `ScenarioResult`, `DetectionReport` |
| Rezultat validacije konfiguracije | Prazna ili popunjena lista grešaka nakon provjere spremnosti konfiguracije | Application, `ConfigurationValidator.Validate`, `IReadOnlyList<ConfigurationValidationError>` |
| Greška konfiguracije | Stabilan kod, putanja i sigurna poruka o neispravnom ulazu | Ulazna granica, `ConfigurationValidationError`, `ConfigurationValidationException` |
| Ulazna konfiguracija | Deserijalizovani ili programski sastavljen DTO s listama koje pozivalac može uređivati između pokretanja | Application i Infrastructure, `DetectionConfiguration`, `JsonDetectionConfigurationLoader` |
| Validirani snimak konfiguracije | Nepromjenljiv skup parametara, identiteta, operacija, resursa, pravila i zaštićenih polja za jedno izvršavanje | Application, `ValidatedDetectionConfiguration.Create`, `RunDetection`, portovi za generisanje i izvršavanje |
| Artefakt zabilježenih dokaza | Verzionisani opis postojeće procjene, pripremljenih dokaza i dostupnog redoslijeda opažanja | Application, `RecordedEvidenceArtifact`. Izvorna klasifikacija i porijeklo ostaju dio zapisa. |
| Testni dokument | Sintetički objekat zasebnog lokalnog REST API-ja | Testni API, `TestDocument`, `TestDocumentStore` |
| Sekvenca dokumenata | Uređeni autorizovani koraci nad privremenim lokalnim dokumentima | Application, `DocumentSequence`, `DocumentStep` |
| Logički resurs sekvence | Ime koje Create povezuje s generisanim ID-em u jednom izvršavanju | Application i Engine, `DocumentStep.Resource`, `DocumentSequenceExecutor` |
| Ishod koraka sekvence | Uspjeh, greška, preskakanje ili otkazivanje | Application, `DocumentStepResult`, `SequenceStepOutcome` |
| Praćeni resurs | Logički resurs jednog izvršavanja sa potvrđenim stvarnim ID-em kada je poznat | Engine i Application, `DocumentResourceRegistry`, `TrackedDocumentResult` |
| Očekivano i opaženo vlasništvo | Identitet i organizacija iz konfiguracije, te zasebne vrijednosti i podudaranja iz opažanja | Application, `ExpectedDocumentOwnership`, `ObservedDocumentOwnership` |
| Obaveza čišćenja | Status uklanjanja privremenog resursa, uključujući neriješeno kreiranje bez poznatog ID-a | Application, `ResourceCleanupStatus` |
| Potvrđeno odsustvo | Očekivani 404 iz zasebnog VerifyAbsent koraka | Application, `DocumentLifecycleState.AbsenceVerified` |
| Korelacija kreiranja | Stabilan ključ namjere, vezan za vlasnika, organizaciju i jedno izvršavanje | `DocumentCreationIntent`, `DocumentResourceRegistry` |
| Veza resursa (Resource Relationship) | Deklarisana veza između dva logička resursa | Application, `ResourceRelationship` |
| Roditeljski resurs (Parent Resource) | Dokument čiji se stvarni ID zasebno provjerava u stanju priloga | Application, `ResourceState.Parent` |
| Zavisni resurs (Dependent Resource) | Izvor veze koji se može kreirati kad je ciljni resurs dostupan | Engine, `RelatedResourcePlan` |
| Zavisnost resursa (Resource Dependency) | Ograničenje redoslijeda kreiranja i čišćenja. Strukturna veza ujedno predstavlja zavisnost. | Application, `ResourceRelationshipKind` |
| Opseg identiteta resursa (Resource Identity Scope) | GUID jedinstven među tipovima u sesiji, uz eksplicitni tip u adresi resursa | Application, `ResourceIdentity` |
| Opažanje stanja (State Observation) | Nezavisno čitanje prisutnosti, odsustva ili nedostupnosti | Application, `ResourceObservation` |
| Snimak stanja (State Snapshot) | Nepromjenljiv zapis redoslijeda, očekivanja, opažanja i poređenja | Application, `RelatedResourceSnapshot` |
| Dokaz veze (Relationship Evidence) | Opaženi identitet roditelja, zasebno upoređen s očekivanim | Application, `RelatedResourceSnapshot.ParentVerified` |
| Čišćenje prema zavisnostima (Dependency-Aware Cleanup) | Uklanjanje zavisnih resursa uz potvrdu odsustva prije roditelja | Engine, `RelatedResourceCleanup` |
| Blokirano čišćenje (Blocked Cleanup) | Neriješeno stanje zavisnog resursa sprečava brisanje resursa od kojeg zavisi | Engine, događaj `BlockedByDependent` |
| Prilog (Attachment) | Sintetički resurs s vlastitim ID-em, vlasništvom, obaveznim roditeljskim dokumentom i cjelobrojnim stanjem | Testni API, `TestAttachment` |
| Zapis nakon brisanja (Correlation Tombstone) | Sačuvana namjera kreiranja i originalni ID koji sprečavaju ponovno kreiranje istim ključem | Testni API, `AttachmentCreation` |
| Opseg opažanja izmjene | Izvršavanje, logički i stvarni resurs, vlasništvo, organizacija i roditelj koji povezuju oba opažanja | Application, `WriteObservationScope` |
| Pripisivanje izmjene operaciji | Veza između uređene sekvence opažanja i posmatrane operacije uz potvrđen izolovan interval | Application, `RecordedWriteOperation.Isolated` |
