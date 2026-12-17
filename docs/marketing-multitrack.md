# Flerspårig Windows-inspelning i Marketing Agent

Öppna Marketing Agent, välj **Spela in** och sedan **Flerspårig Windows-inspelning**. Panelen använder VideoAIAgent på den anslutna Windows-datorn. Mediebiblioteket tillhör företaget som datorn är kopplad till. Bild, processljud och mikrofon får egna oföränderliga tillgångar. Äldre inspelningar och videoproduktioner öppnas fortfarande via sina tidigare vyer.

## Anslut arbetsstationen

1. Bygg Windows-workern i VideoAIAgent med `npm.cmd run build:capture`. Ange företagets UUID i `VIDEO_CAPTURE_COMPANY` **innan** du kör `.\build\capture\Release\capture-worker.exe approve` i den interaktiva Windows-sessionen. Godkänn de bild- och ljudkällor som ska synas för företaget. Kommandot `revoke` i samma miljö tar bort källgodkännanden för kommande inspelningar.
2. Ange `VIDEO_CAPTURE_WORKER` till workerns absoluta sökväg. Använd en separat `VIDEO_DATA_DIR` per företag, ange företagets UUID i `VIDEO_CAPTURE_COMPANY` och skapa en slumpmässig lokal hemlighet i `VIDEO_CAPTURE_TOKEN`. Starta tjänsten med `npm.cmd start` i VideoAIAgent. Standardadressen är `http://127.0.0.1:4310`.
3. Skapa en **annan** hemlighet för skrivbordsbryggan. Konfigurera endast dess SHA-256 i Virtual Company API under `MarketingCapture:Workstations:<företags-UUID>:TokenSha256`. Följande PowerShell-exempel fungerar med PowerShell 7 och lämnar råvärdet i processens miljö. Kopiera hashvärdet till API:ts konfiguration och hantera råvärdet som en arbetsstationshemlighet.
4. Ange `VC_CAPTURE_BRIDGE_URL` till `wss://<api-värd>/api/marketing/capture-bridge/<företags-UUID>` på arbetsstationen. Starta bryggan i samma miljö som `VIDEO_CAPTURE_TOKEN`. För en lokal API-instans kan du använda `ws://127.0.0.1:<port>/...`. Om renderaren körs på en annan lokal port kan du ange `VIDEO_CAPTURE_SERVICE_URL` till den numeriska loopbackadressen.

```powershell
$env:VC_CAPTURE_BRIDGE_TOKEN = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($env:VC_CAPTURE_BRIDGE_TOKEN)))
dotnet run --project .\src\VirtualCompany.CaptureBridge
```

Bryggan öppnar en utgående WebSocket till API:t och återansluter vid avbrott. Protokollet tillåter enbart de namngivna inspelnings- och tidslinjeoperationerna. Media överförs i fragment. En ny verifierad anslutning för samma företag ersätter den gamla. Första versionen använder en API-instans per brygganslutning. Under drift med flera repliker måste både bryggan och företagets inspelningsanrop nå samma instans. WSS och uppgradering till WebSocket måste fungera hela vägen till API:t. Vid byte av företag används separat datakatalog och ny nyckel.

## Spela in, redigera och granska

Välj godkända källor, upplösning, bildfrekvens och maximal längd. Panelen har profiler för 720p och 1080p samt 30, 50 och 60 bilder per sekund. En hel webbläsarprocess kan omfatta flera flikar. Använd en separat webbläsarinstans och profil när ljudet ska isoleras från andra program. Efter stopp kan du öppna manifestets segment i tidslinjen eller lägga till tidigare tillgångar från biblioteket. Sessionsvyn visar rapporterade bildbortfall och tidsstämplade avbrott per källa. En avbruten session behåller återställda segment. Starta en ny session för fortsatt inspelning.

Ändra källstart, placering, längd och lager per klipp. Ljudspåren har separata nivåer. Använd spårkontrollerna för att justera flera sammanhängande segment och bild-i-bild för en mindre bild ovanpå huvudbilden. Den färdiga tidslinjen skickas till VideoAIAgents befintliga jobbkö. Renderarens FFprobe-kontroll, utdatahash och redaktionella granskning hör till den specifika exporten. Företagets befintliga kampanj- och publiceringsgodkännanden gäller vid vidare användning.

Marketing Agent kan föreslå en inspelningsplan och ett klippurval från utvalda bildprover. Ett godkänt manus kan genereras som berättarröst via den befintliga röstintegrationen. Instrumentalmusik använder arbetsstationens ElevenLabs-konfiguration, `ELEVENLABS_API_KEY` och ett uttryckligt tillval med `VIDEO_CAPTURE_ALLOW_MUSIC=true`. Generering kräver chefsbehörighet och bekräftelse före leverantörsanropet. Musik och berättarröst går också att importera som ljudfiler.

Efter renderingen kan en chef begära kreativ återkoppling. Efter samtycke skickas briefen och upp till tre verifierade bildrutor från den färdiga filmens början, mitt och slut till företagets AI-leverantör. Klippförslag från källmaterialet och återkoppling på den exporterade filmen visas för respektive arbetssteg. Återkopplingen hänvisar till bildrutornas tidskoder. Spela upp filmen för att bedöma ljud, rörelse och helhet och registrera därefter granskningsbeslutet.

## HTTP och verifiering

Webbklienten använder `/api/marketing/capture/agents/{agentId}` med företagets normala identitet och marknadsansvar. Skrivoperationer har en stabil nyckel i rutten. Medieimport via bryggan är begränsad till 256 MiB per fil. Inspelade segment överförs först när användaren behöver mediet. För redigering räcker tillgångens ID, checksumma och tidsgränser. Lokala åtkomstnycklar och sökvägar skickas aldrig till webbläsaren.

Läsning kräver företagsmedlemskap, marknadsansvar och en aktiv marknadsagent för företaget. Ändringar kräver dessutom chefsbehörighet. Företagets revisionslogg knyter begäran och dess utfall till användaren, agenten, åtgärdsnyckeln och målet. Vid ett avbrutet svar kan utfallet vara okänt. Uppdatera då arbetsytan och använd samma åtgärdsnyckel vid en teknisk omkörning. MP4-spelaren kan begära ett enskilt byteintervall genom bryggan.

VideoAIAgents `docs/openapi.yaml` refererar till inspelningskontraktet och till separata scheman för inspelningar, manifest och tidslinje v2. Där finns även kontraktsvalidering, FFmpeg-test, återställningskontroll och prov för native-inspelning. Virtual Companys fokuserade tester ligger i `MarketingCaptureBridgeTests` och webbprojektets tester av flerspårspanelen.

För ett lokalt systemprov, bygg `tests/VirtualCompany.Workspace.Uat` och `src/VirtualCompany.CaptureBridge` i Debug. Kör sedan `scripts/test-marketing-capture-bridge.ps1 -ArtifactParent <befintlig-testmapp>` i PowerShell 7. Välj en disk med minst 2 GiB ledigt för renderarens arbetskatalog. Provet startar egna tillfälliga processer, genererar bild och ljud, renderar en sekund, kontrollerar åtkomst och nätverksöverföring samt registrerar ett avslag som granskningsbeslut. Resultatet sparas som `acceptance.json` tillsammans med testfilmen.

För att även testa den lokala Windows-inspelningen, bygg VideoAIAgents capture-fixturer och lägg till `-WithNativeFixture` i kommandot. Provet väljer bara sitt eget rörliga testfönster och sitt eget processljud. Det skapar och stoppar sessionen genom Virtual Company, hämtar manifestet och renderar dess bild och ljud tillsammans med ett importerat ljudspår.

## Spårbarhet till acceptansproven

| Prov | Kontroller och underlag |
|---|---|
| C01, C02 | VideoAIAgents regressionssvit kör äldre renderingsjobb och testar parallella och upprepade sessionsanrop med samma nyckel. |
| C05, C07, C09 | Dedikerade WebGL2- och WebGPU-fönster spelades in i 65 sekunder vardera. WebGL2-fönstret ändrade storlek två gånger. Fullskärmsfallet täckte kantlöst fönster. Exklusivt fullskärmsläge återstår. Se `docs/acceptance/browser-capture.md` i VideoAIAgent. |
| C06, C10 | Video- och ljudsegment avkodades och verifierades var för sig. Även efter framtvingade avslut av både inspelningsworkern och API-processen kunde tidigare förseglade segment läsas med rätt SHA-256. |
| C08, C16 | VideoAIAgents `docs/acceptance/windows-multitrack.md` redovisar ljud-/bildavvikelse, drift och andel saknade eller upprepade bildrutor. Bedöm varje gräns för den uppmätta skärmkonfigurationen. |
| C11, C12 | FFmpeg-proven kontrollerar ljudkällornas placering och nivå i den avkodade exporten, bildlager över segmentgränser samt avvisning av en ändrad källfil. AI-leverantörerna testades med kontrollerade svar. |
| C14 | HTTP-, brygg- och företagstesterna kontrollerar åtkomst för anonyma anrop, fel företag och otillräcklig behörighet. |
