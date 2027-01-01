# Fișierul de pipeline al unui depozit legat

🇬🇧 [English](../../features/pipeline-file.md) · 🇷🇴 **Română**

[← Referință](README.md) · Înrudite:
[O topografie construită dintr-un depozit git](topodroid-uploads.md#o-topografie-construită-dintr-un-depozit-git-experimental) ·
[Topografii, drumuiri și modele 3D](surveys-and-models.md)

---

Un depozit legat de o peșteră (vezi
[O topografie construită dintr-un depozit git](topodroid-uploads.md#o-topografie-construită-dintr-un-depozit-git-experimental))
este construit cu setările din cardul **Depozite** al peșterii: configurația Therion, scara desenelor. Un club
care preferă să țină aceste setări lângă topografie poate pune în commit un fișier numit
**`silexgis.pipeline.yaml`**, la rădăcina depozitului. Fișierul este opțional. Când un commit îl are,
construirea se face după fișier, nu după card, iar cardul spune asta:

> Construirea este descrisă de silexgis.pipeline.yaml din depozit.

Setările proprii ale cardului sunt atunci marcate *„Nu este folosit cât timp depozitul are silexgis.pipeline.yaml;
se aplică din nou dacă fișierul este șters.”* Fișierul câștigă în întregime: nimic din card nu se amestecă în el.

Fișierul este citit chiar din commitul care se construiește, după ce a fost preluat. O greșeală în el face ca
acea construire să eșueze, iar construirea arată ce este greșit, rând cu rând (vezi
[Când fișierul este refuzat](#când-fișierul-este-refuzat)).

---

## Două exemple

Cel mai scurt fișier util numește doar configurația Therion și lasă restul la valorile implicite:

```yaml
version: 1
kind: therion-project
inputs: { thconfig: therion/example.thconfig }
```

Un fișier care spune ce se construiește, la ce scară și ce rezultate se fac:

```yaml
# yaml-language-server: $schema=therion-1.json
version: 1
kind: therion-project
targets:
  - id: main
    thconfig: therion/example.thconfig
    scale: 250
    outputs:
      - lox
      - id: plan
        export: { type: map, format: pdf, projection: plan }
```

Primul rând al celui de-al doilea exemplu este un comentariu, pe care SilexGIS îl ignoră. El permite unui editor
care înțelege schemele YAML (Visual Studio Code cu o extensie YAML, de pildă) să verifice fișierul pe măsură ce
scrii, dacă lângă el se află o copie a descrierii fișierului, `therion-1.json`. Instalarea dă această descriere
doar conturilor autentificate: autentificat, deschide `/api/v1/pipelines/schema/therion-1.json` la adresa
instalării tale și salvează ce afișează lângă fișier.

---

## Fiecare cheie

Descrierile de mai jos sunt cele pe care le dă schema fișierului (aici traduse). O cheie care nu apare aici este
refuzată, cu rândul și coloana ei: o cheie scrisă greșit nu este niciodată ignorată pe tăcute.

### La începutul fișierului

| Cheie | Obligatorie | Valoare | Ce înseamnă |
|---|---|---|---|
| `version` | da | `1` | Versiunea formatului acestui fișier. |
| `kind` | da | `therion-project` | Tipul de proiect descris. Se construiesc doar proiecte Therion. |
| `extends` | nu | `proprietar/nume@versiune`, de pildă `silexgis/default@1` | Un șablon păstrat în SilexGIS. Lipsind, fără `targets`: `silexgis/default@1`. |
| `inputs` | nu | o listă de cel mult 32 de nume cu valori | Valorile de intrare ale șablonului. Care sunt permise spune șablonul. |
| `targets` | nu | o listă de 1 până la 16 ținte | Ce se construiește: fiecare țintă, o configurație Therion. Un server poate construi mai puțin de șaisprezece dintr-un depozit. Dată aici, o înlocuiește pe a șablonului. |
| `checks` | nu | o listă de cel mult 16 verificări (vezi [Verificări](#verificări)) | Ce se verifică la fiecare construire. O verificare eșuată face ca acea construire să nu fie publicată singură. Dată aici, o înlocuiește pe a șablonului. |
| `steps` | nu | o listă de cel mult 8 pași (vezi [Pași suplimentari](#pași-suplimentari)) | Pași adăugați după compilări, fiecare cu un fișier al lui. Un pas care eșuează face construirea să eșueze. Dată aici, o înlocuiește pe a șablonului. |
| `stages` | nu | o listă de cel mult 8 etape (vezi [Etape](#etape)) | Locuri cu nume în care cineva poate muta o ediție, între construirea ei și ce arată peștera. Dată aici, o înlocuiește pe a șablonului. |
| `after-build` | nu | o listă de cel mult 8 pași (vezi [După o construire, după o publicare](#după-o-construire-după-o-publicare)) | Adresele externe anunțate după fiecare construire a ramurii proprii a depozitului, reușită, eșuată sau oprită. Dată aici, o înlocuiește pe a șablonului. |
| `after-publish` | nu | la fel | Adresele externe anunțate după fiecare publicare a unei ediții. Dată aici, o înlocuiește pe a șablonului. |
| `scans` | nu | o listă de cel mult 8 scanări (vezi [Compară fiecare ediție cu o scanare laser](#compară-fiecare-ediție-cu-o-scanare-laser)) | Scanările laser ale peșterii cu care se compară fiecare ediție. Dată aici, o înlocuiește pe a șablonului. |

### O țintă

| Cheie | Obligatorie | Valoare | Ce înseamnă |
|---|---|---|---|
| `id` | da | un nume (vezi [Nume](#nume)) | Un nume stabil pentru țintă. |
| `thconfig` | da | o cale, 1–260 de caractere | Fișierul de configurație Therion, relativ la rădăcina depozitului. |
| `scale` | nu | un număr întreg de la 50 la 100000 | Scara hărții, 1 : n. Lipsind: scara layout-ului folosit de prima hartă PDF, SVG sau XHTML a configurației înseși, iar fără una, valoarea implicită a instalării. |
| `outputs` | nu | o listă de 1 până la 32 de rezultate | Ce i se cere lui Therion să exporte. Lipsind: rezultatele implicite ale instalării. |
| `everyCommit` | nu | `true` sau `false` | `true`: fiecare commit nou este compilat și face o versiune nouă, chiar și unul care nu schimbă nimic din ce citește topografia. Lipsind sau `false`: un astfel de commit nu face o versiune nouă, decât dacă instalarea compilează fiecare commit. |
| `ownExports` | nu | `true` sau `false` | Păstrează comenzile de export ale configurației Therion înseși. Lipsind: sunt oprite și rulează doar cele ale SilexGIS. Păstrate, rulează după cele ale SilexGIS, așa că una care eșuează nu duce la pierderea modelului; dosarele lipsă în care scriu sunt create, doar în interiorul proiectului. |
| `caveRecord` | nu | `length` și `depth`, fiecare `keep` sau `update` | Dacă publicarea scrie lungimea și adâncimea topografiei în fișa peșterii. Sunt cele ale galeriilor subterane din modelul 3D al țintei: vizele de la suprafață și cele laterale (splay) nu intră în niciuna. O țintă fără model nu are ce valori scrie. Lipsind: `keep`. |

### Un rezultat

Un rezultat se scrie în unul din trei feluri.

**Prin numele lui scurt** — numele este și identificatorul rezultatului:

| Nume scurt | Ce este |
|---|---|
| `lox` | Model 3D Therion (.lox) |
| `3d` | Model 3D Survex (.3d) |
| `plan-pdf` | Plan (PDF) |
| `extended-pdf` | Profil dezvoltat (PDF) |
| `plan-svg` | Plan (SVG) |
| `extended-svg` | Profil dezvoltat (SVG) |
| `kml` | Google Earth (KML) |
| `dxf` | Desen CAD (DXF) |
| `sql` | Date de topografie (SQL) |
| `csv` | Date de topografie (CSV) |
| `survey-list-html` | Lista topografiilor (HTML) |
| `continuation-list-html` | Lista continuărilor (HTML). Din ea citește SilexGIS continuările desenate pe hărți, când ținta poate citi continuări — vezi [Datele topografiei](repository-data-and-sharing.md#intrări-și-continuări) |
| `shp` | Shapefile GIS (SHP) |

**Ca export cu un identificator propriu:**

| Cheie | Obligatorie | Valoare | Ce înseamnă |
|---|---|---|---|
| `id` | da | un nume | Un nume stabil pentru rezultat. Dacă îl redenumești, devine un rezultat nou. |
| `export` | da | `type`, `format` și, pentru hărți, `projection` | Ce export, dintre combinațiile de mai jos. |
| `publish` | nu | vezi [Publicarea unui rezultat](#publicarea-unui-rezultat) | Ce face publicarea cu rezultatul. |

| `type` | `format` | `projection` | Este același export ca |
|---|---|---|---|
| `model` | `loch` / `survex` / `kml` / `dxf` / `esri` | — | `lox` / `3d` / `kml` / `dxf` / `shp` |
| `map` | `pdf` | `plan` / `extended` | `plan-pdf` / `extended-pdf` |
| `map` | `svg` | `plan` / `extended` | `plan-svg` / `extended-svg` |
| `database` | `sql` / `csv` | — | `sql` / `csv` |
| `survey-list` | `html` | — | `survey-list-html` |
| `continuation-list` | `html` | — | `continuation-list-html` |

Orice altă combinație — o hartă fără proiecție, un model cu proiecție, o hartă ca shapefile — este refuzată.
Fișierul poate cere doar exporturi pe care SilexGIS le cunoaște; nu poate scrie o comandă `export` Therion
proprie. Liniile `export` proprii ale depozitului sunt lăsate deoparte la construire, ca și fără fișier — dacă
ținta nu le păstrează cu `ownExports: true`.

**Ca fișier al proiectului**, scris de liniile `export` proprii ale configurației:

| Cheie | Obligatorie | Valoare | Ce înseamnă |
|---|---|---|---|
| `id` | da | un nume | Un nume stabil pentru rezultat. Dacă îl redenumești, devine un rezultat nou. |
| `from-thconfig` | da | o cale care se termină în `.pdf`, `.svg`, `.lox`, `.3d`, `.kml`, `.shp`, `.csv`, `.sql` sau `.html` | Un fișier scris de exporturile proprii ale configurației, relativ la rădăcina depozitului. Therion scrie o cale relativă de ieșire lângă configurația care o numește. Cere `ownExports: true` pe țintă. |
| `publish` | nu | vezi mai jos | Ce face publicarea cu rezultatul. |

### Publicarea unui rezultat

`publish` spune ce face o publicare din rezultat. Lipsind: un model ajunge modelul topografic al peșterii, un
desen devine document, orice altceva este doar de descărcat.

| Cheie | Obligatorie | Valoare | Ce înseamnă |
|---|---|---|---|
| `to` | da | `none`, `survey-model`, `document`, `vector-layer` sau `data` | `none`: doar de descărcat. `survey-model`: doar un model. `vector-layer`: doar un KML sau un shapefile — vezi [O hartă ca strat](#o-hartă-ca-strat). `data`: doar exportul SQL — citit pentru [datele topografiei](repository-data-and-sharing.md#datele-topografiei), cel mult un rezultat al unei ținte. |
| `title` | nu | text, 1–200 de caractere | Numele lucrului făcut. Lipsind: numele depozitului și al rezultatului. |
| `current` | nu | `true` sau `false` | Doar `survey-model`: cere marcajul de model curent al peșterii. |
| `overlay` | nu | `{ kind: map-sheet, placement: manual }` | Doar `document`, un plan în PDF: îl pune și pe hartă ca planșă, poziționată după propria georeferențiere sau o dată, manual. |
| `bind` | nu | `persons`, `sessions`, `entrances`, `leads`, fiecare `off` sau `review` | Doar `data`: ce se citește din topografie ca să lege oamenii. Lipsind: toate patru, `review`. |

### O hartă ca strat

O hartă exportată în formatul esri al Therion poate deveni un strat al hărții, cu galeriile, pereții și liniile desenate de
tine. Scrie exportul în configurație și ia același fișier ca sursă a unui strat:

```
export map -fmt esri -o gis/plan.shp
```

```yaml
targets:
  - id: main
    thconfig: cave/thconfig
    ownExports: true
    outputs:
      - lox
      - id: plan-layer
        from-thconfig: cave/gis/plan.shp
        publish: { to: vector-layer }
```

Therion face un dosar de shapefile-uri, pe care SilexGIS îl ia ca o singură arhivă zip. Calea începe de la rădăcina
depozitului, iar `-o` începe de la dosarul configurației; scrie exportul sub acel dosar, pentru că o cale care iese din el
cu `../` nu mai este găsită. Configurația are nevoie de un sistem de coordonate (`cs`): fără el Therion nu scrie niciun
fișier `.prj`, iar stratul nu se face.

**Cine vede stratul.** La început îl văd cei care văd peștera pentru care este făcut. Dacă localizarea vreunei peșteri a
depozitului este [protejată](../admin/location-protection.md), stratul îl văd doar cei care au voie să vadă exact unde se
află fiecare peșteră a depozitului, pentru că un singur export le poate desena pe toate; pentru toți ceilalți nu există,
oricui i l-ai deschide. O peșteră care nu este protejată, dar pe care o pot citi mai puțini oameni decât peștera pentru
care este făcut stratul, contează la fel: stratul îl văd doar cei care pot citi fiecare peșteră a depozitului. Pagina îți
spune asta înainte să publici. Regula se verifică la fiecare citire a stratului, deci ține cont și de o peșteră pe care o
protejezi sau o adaugi la depozit mai târziu. Fișierul din spatele stratului urmează aceeași regulă, chiar și pentru cel
care l-a publicat primul.

Un strat păstrează peșterile tuturor versiunilor publicate în el și pe cele adăugate la depozit cât timp stratul a existat.
Așadar, o peșteră care nu mai ține de depozit contează în continuare, iar dacă deschizi stratul mai multor oameni, asta nu
se schimbă. Ca să îl vadă mai mulți, șterge stratul și publică o ediție **construită după ce peștera a ieșit din
depozit**: una mai veche încă numără peștera. Dacă depozitul este ținut chiar de SilexGIS, un administrator deplin scoate
mai întâi peștera din setul depozitului.

### Cine vede un plan sau o planșă publicată

Un document sau o planșă publicată de un depozit le văd la început cei care văd peștera pentru care sunt făcute, iar
documentul apare pe pagina acelei peșteri (planul unei peșteri care este ea însăși protejată nu apare: cei care au voie să
vadă unde se află îl iau de pe cardul depozitului). Un singur desen poate arăta toate peșterile depozitului, așa că, dacă
localizarea vreuneia dintre ele este [protejată](../admin/location-protection.md), documentul și planșa le văd doar cei care
au voie să vadă exact unde se află fiecare peșteră protejată a depozitului. Pentru toți ceilalți nu există — nici pe pagina
peșterii, nici în liste, nici pe hartă, nici în căutări, nici pe telefon —, nici pentru cel care le-a publicat primul. Nu
ajung nici la cei fără cont: pagina unei ture publicate, un album partajat și galeria publică le lasă deoparte. Pagina îți
spune asta înainte să publici și încă o dată în rezultatul publicării. Regula se verifică la fiecare citire, deci ține cont
și de o peșteră pe care o protejezi sau o adaugi la depozit mai târziu; când nicio peșteră a depozitului nu este protejată,
nu se schimbă nimic pentru nimeni. Spre deosebire de un strat, o peșteră care nu este protejată nu închide nimic, chiar
dacă o pot citi mai puțini oameni.

Ele păstrează peșterile tuturor versiunilor publicate în ele, ca un strat, iar calea prin care le văd mai mulți oameni după
ce o peșteră protejată nu mai ține de depozit este aceeași: șterge documentul sau planșa și publică o ediție **construită
după ce peștera a ieșit din depozit** — la un depozit ținut chiar de SilexGIS, după ce un administrator deplin a scos
peștera din setul lui. Dacă deschizi documentul mai multor oameni, tot nu îl văd. Un document pe care îl **salvezi** tu
dintr-o construire este al tău, iar tu hotărăști cine îl citește; paginile pentru cei fără cont îl lasă totuși deoparte cât
timp poate arăta o peșteră protejată.

Versiunea de topografie pe care o publicare o adaugă la peșteră ține jurnalul compilatorului și configurația compilată, care
pot numi stațiile și punctele fixe ale tuturor peșterilor depozitului. Dacă o altă peșteră a depozitului este protejată, ele
nu sunt adăugate la versiune; jurnalul îl găsești la construire.

### Șablonul `silexgis/default@1`

Șablonul livrat cu SilexGIS. Construiește o configurație Therion, ca setările cardului, cu exporturile
proprii ale SilexGIS. Primește patru valori de intrare:

| Valoare de intrare | Obligatorie | Valoare | Ce înseamnă |
|---|---|---|---|
| `thconfig` | da | o cale, 1–260 de caractere | Fișierul de configurație Therion, relativ la rădăcina depozitului. |
| `scale` | nu | un număr întreg de la 50 la 100000 | Scara hărții, 1 : n. Lipsind: scara layout-ului folosit de prima hartă PDF, SVG sau XHTML a configurației înseși, iar fără una, valoarea implicită a instalării. |
| `outputs` | nu | o listă de 1 până la 32 de nume scurte diferite | Lipsind: rezultatele implicite ale instalării. |
| `everyCommit` | nu | `true` sau `false` | Trecută în `everyCommit` al țintei. Lipsind: `false`. |

Ce șablon se folosește: cel numit de `extends`; fără `extends` și fără `targets`, `silexgis/default@1`; cu
`targets` și fără `extends`, niciunul — țintele se construiesc așa cum sunt scrise, iar `inputs` sunt atunci
refuzate, pentru că nimic nu le primește. Când se folosește un șablon și fișierul dă și `targets`, țintele
fișierului le înlocuiesc în întregime pe ale șablonului; nimic nu se îmbină.

### Șabloanele instalării tale (`local/…`)

Pe lângă șabloanele livrate, o instalare poate avea șabloane proprii, făcute în pagina ei
[Șabloane de pipeline](pipeline-templates.md) și numite `local/<nume>@<versiune>`:

```yaml
version: 1
kind: therion-project
extends: local/survey-plan@2
inputs: { thconfig: therion/example.thconfig, scale: 500 }
```

Ce intrări primește și ce construiește afli din acea pagină: deschide versiunea și citește-i formularul. Poate
fi numită doar o versiune publicată sau retrasă; o ciornă nu construiește nimic. O versiune retrasă construiește
în continuare, cu avertismentul că nu mai este oferită.

**Un șablon `local/…` leagă fișierul de instalarea lui.** O altă instalare nu are un asemenea șablon, sau are
altul cu același nume, și refuză fișierul acolo. Verificarea (**Verifică** în setările depozitului și
[verificatorul](pipeline-file-ci.md)) avertizează `pipeline.template_local` din acest motiv. Un fișier care
trebuie construit pe mai multe instalări numește un șablon livrat sau își dă propriile `targets`.

### Verificări

`checks` spune ce i se cere unei construiri:

```yaml
checks:
  - uses: quality.therion-log
    with:
      fail-on: { errors: 0, loop-closure: 5 }
      warn-on: { loop-closure: 2 }
  - uses: quality.survey-model
    with: { warn-on: { zero-length: 0, longest-leg: 60 } }
```

| Cheie | Obligatorie | Valoare | Ce înseamnă |
|---|---|---|---|
| `uses` | da | `quality.therion-log` sau `quality.survey-model` | La ce se uită: la ce spune jurnalul Therion despre construire sau la vizele modelului 3D făcut de construire. |
| `target` | nu | id-ul unei ținte | Ținta a cărei construire se verifică. Lipsind: fiecare țintă. |
| `with.fail-on` | una din două | cifrele de mai jos | Verificarea eșuează când se găsește mai mult de atât. |
| `with.warn-on` | una din două | la fel | Verificarea avertizează când se găsește mai mult de atât. |

Fiecare cifră este **cel mult cât se admite**:

| Verificare | Cifră | Ce se numără |
|---|---|---|
| `quality.therion-log` | `errors` | Erorile din jurnal |
| | `warnings` | Avertismentele din jurnal |
| | `loop-closure` | Eroarea oricărei bucle, în procente din lungimea ei |
| | `separate-parts` | Părțile topografiei pe care nu le leagă nimic; `1` pentru o topografie legată toată |
| `quality.survey-model` | `zero-length` | Vizele fără lungime |
| | `longest-leg` | Cea mai lungă viză, în metri |
| | `no-dimensions` | Vizele fără dimensiunile galeriei la niciun capăt |

**O verificare eșuată nu face construirea să eșueze.** Construirea și fișierele ei se păstrează, dar nu se publică
singură. Cine are dreptul să publice o poate publica totuși: construirea, ediția și dialogul **Publică** spun în
cuvinte ce s-a găsit, de pildă *Cea mai proastă buclă se închide cu o eroare de 7,4 % (cel mult 5 % permis)*. O
verificare care nu s-a putut face — nu s-a construit modelul pe care îl citește, de pildă — apare ca *Nefăcută* și ține
construirea pe loc ca una eșuată, dacă are `fail-on`.

### Etape

O etapă este un nume dat de clubul tău unui punct dintre construire și peșteră, cum ar fi *De verificat*:

```yaml
stages:
  - id: review
    title: De verificat
    who: build
  - id: live
    needs: [review]
    checks: passed
```

| Cheie | Obligatorie | Valoare | Ce înseamnă |
|---|---|---|---|
| `id` | da | un [nume](#nume) | Un nume stabil pentru etapă. `live` înseamnă publicarea însăși și primește doar `needs` și `checks`; `preview` nu poate fi folosit, pentru că înseamnă mereu cea mai nouă ediție. |
| `title` | nu | text, 1–80 de caractere | Cum îi spun oamenii. Lipsind: id-ul ei. |
| `who` | nu | `publish` sau `build` | Cine poate muta aici o ediție: cei care o pot publica sau cei care pot porni construiri. Lipsind: `publish`. |
| `checks` | nu | `passed` sau `any` | Dacă poate ajunge aici o ediție ținută pe loc de o verificare. Lipsind: `passed`; pentru `live`, `any`. |
| `needs` | nu | o listă de id-uri de etape | Etapele prin care ediția trebuie să fi trecut. |

Pe pagina peșterii, deschide **Ediții…** la depozit, apasă **Etape** lângă o ediție, apoi **Mută aici**.

> Mutarea unei ediții la o etapă nu schimbă nimic la peșteră. Doar publicarea o face.

O mutare rămâne în istoricul depozitului și nu dă nimănui un drept pe care nu îl avea. Cu o etapă `live` ca mai sus,
o ediție poate fi publicată doar după ce a fost la *De verificat* și cu toate verificările trecute; o ediție care a
mai fost publicată poate fi publicată oricând din nou. Publicarea automată așteaptă aceleași condiții și este
încercată din nou când muți o ediție.

Fișierele ediției aflate la o etapă sunt la adresa celui mai nou fișier publicat, cu numele etapei adăugat:
`…/latest/plan?stage=review`. Cere aceleași drepturi ca orice alt fișier al depozitului.

### Pași suplimentari

`steps` adaugă unei construiri până la opt fișiere, făcute din ce a compilat:

```yaml
steps:
  - id: loops
    uses: survey.loops
  - id: maps
    uses: files.bundle
    with: { outputs: [plan, extended], steps: [loops] }
```

| Pas | Ce face | Ce primește `with` |
|---|---|---|
| `files.bundle` | O arhivă ZIP cu rezultatele țintei | `outputs`: id-urile rezultatelor de pus în ea (lipsind, toate); `steps`: pașii anteriori ale căror fișiere intră și ele |
| `survey.loops` | Un tabel CSV cu buclele închise ale topografiei și erorile lor, din jurnalul Therion | nimic |
| `run.shell` | O arhivă ZIP cu ce au scris comenzile tale | `image`, `script`, `seconds`, `outputs`, `steps` — vezi [Comenzi](#comenzi) |

Fiecare pas mai are un `id`, un `target` (necesar când fișierul are mai multe ținte) și, dacă vrei, `needs`: pașii
după care rulează. Fișierul unui pas se păstrează sub `id`-ul pasului, lângă celelalte fișiere ale construirii, și îl
descarcă cei care le pot descărca pe acelea. Nu este scris niciodată în peșteră și nu este dat niciodată de o
[partajare publică](repository-data-and-sharing.md#partajarea-publică). **Un pas care eșuează face construirea să
eșueze.** Pașii suplimentari nu rulează într-o probă la altă scară.

### Comenzi

`run.shell` rulează comenzi ale tale: un convertor, un raport. Merge doar unde operatorul serverului oferă o imagine în
care să ruleze și unde un administrator deplin le-a permis pentru acest depozit.

```yaml
steps:
  - id: report
    uses: run.shell
    with:
      image: tools
      outputs: [plan]
      script: |
        ls -l "$SILEXGIS_IN" > "$SILEXGIS_OUT/list.txt"
```

| Cheie în `with` | Obligatorie | Valoare | Ce înseamnă |
|---|---|---|---|
| `image` | da | un nume | Numele dat imaginii de operatorul serverului. |
| `script` | da | text, cel mult 8.000 de caractere | Comenzile, pentru `/bin/sh`, care se oprește la prima care eșuează. Citesc din `$SILEXGIS_IN` și scriu în `$SILEXGIS_OUT`. |
| `seconds` | nu | de la 1 la 3600 | Cât pot dura. Serverul poate permite mai puțin. |
| `outputs` | nu | o listă de id-uri de rezultate | Rezultatele pe care le primesc. Lipsind: toate. |
| `steps` | nu | o listă de id-uri de pași | Pașii ale căror fișiere le primesc. |

Tot ce lasă comenzile în `$SILEXGIS_OUT` se păstrează ca o singură arhivă ZIP. Trebuie să lase acolo cel puțin un
fișier obișnuit. **Nu au rețea și nicio parolă**, văd doar fișierele făcute de construire, iar ce afișează este în
jurnalul pasului.

**Cum le permiți.** Un administrator deplin apasă **Comenzi…** la depozit, bifează *Am încredere în cei care pot
schimba acest depozit* și apasă **Permite comenzile**. De atunci, oricine poate schimba fișierele depozitului
hotărăște ce rulează pe server. Cardul depozitului arată *Comenzi permise*. Dacă se schimbă adresa sau ramura
depozitului, permisiunea se retrage; **Nu mai permite comenzile** o retrage de mână.

**Cum le pornești.** Doar o construire pornită de mână de cineva rulează comenzi. O construire pornită singură de un
commit nou eșuează și spune de ce; apasă **Construiește acum**.

Ce pregătește operatorul, ce ține comenzile închise și ce nu, găsești în
[ghidul de instalare](../../../INSTALL.md#commands-of-a-repositorys-pipeline-file-optional) (în engleză).

### După o construire, după o publicare

`after-build` și `after-publish` au fiecare cel mult opt pași, iar `webhook` este singurul pas care există:

```yaml
after-publish:
  - uses: webhook
    with: { endpoint: example-club-site }
```

| Cheie | Obligatorie | Valoare | Ce înseamnă |
|---|---|---|---|
| `uses` | da | `webhook` | Anunță o adresă externă. |
| `with.endpoint` | da | un [nume](#nume) | Id-ul unei adrese externe definite în SilexGIS de un administrator. Adresa și secretul ei nu sunt niciodată în acest fișier. |

Un id care nu numește nicio adresă a instalării nu este o greșeală, așa că un fișier scris pentru o instalare se
construiește și pe alta; setările depozitului îl arată ca indisponibil. O adresă numită de fișier nu trimite nimic
până nu o permite cineva care poate modifica depozitul, o dată pentru fiecare dintre cele două liste. Niciuna
dintre liste nu compilează nimic din nou și nu face o ediție nouă. Totul este în
[Anunțarea altor sisteme](repository-data-and-sharing.md#anunțarea-altor-sisteme).

### Compară fiecare ediție cu o scanare laser

Dacă peștera are o scanare laser, fiecare ediție poate spune cât de departe este topografia ei de roca scanată.

1. Pe pagina peșterii, deschide cardul scanării și alege **Copiază id-ul scanării**.
2. Adaugă scanarea în fișierul de pipeline sau alege **Scanări → Adaugă o scanare** pe cardul depozitului:
   ```yaml
   scans:
     - id: main-passage
       scan: 00000000-0000-0000-0000-000000000000
       target: cave
       warn-over: 1.5
   ```
   `warn-over` este în metri, de la 0,05 la 5, și poate lipsi. Cu el, apare un avertisment când una din zece stații sau mai multe
   sunt mai departe de roca scanată decât atât. Mai mult de 5 se refuză: roca aflată la peste 5 m de o stație nu contează, deci nicio
   cifră nu depășește vreodată 5. Unde nu există o cifră — scanarea și topografia se află în locuri diferite, prea puține stații au
   rocă aproape sau încă nu a comparat nimeni — **Publică** o spune.
3. Construiește. Deschide **Ediții → Scanări** la ediția nouă. Prima dată alege **Pregătește scanarea** și așteaptă câteva minute;
   edițiile de după ea sunt comparate de la sine.

Cifrele sunt ale stațiilor care au rocă scanată la cel mult 5 m, iar paginile spun câte sunt acestea și din câte. Stațiile după care
a fost plasată scanarea sunt lăsate deoparte, fiindcă sunt oricum aproape de ea; o stație este socotită una dintre ele când are
același nume și se află la cel mult un metru de locul unde era atunci. Pagina spune după câte stații a fost plasată scanarea și câte
dintre ele s-au găsit aici: dacă sunt mai puține, celelalte au alt nume în această topografie sau se află în altă parte și intră în
cifre. Nici scanarea nu este adevărul: o diferență poate veni din topografie, din scanare sau din felul în care a fost plasată. Ea nu
oprește niciodată o construire sau o publicare.

Edițiile noi sunt comparate după tot ce așteaptă cineva, iar când o ediție mai nouă îi ia înainte, cea veche rămâne necomparată.
La acea ediție, deschide **Scanări** și alege **Compară** ca să fie comparată acum. Compararea a două ediții pune cifrele alături doar
când amândouă sunt ale scanării așa cum este acum; altfel compară din nou cu scanarea ediția pe care o numește.

*Nu s-a găsit o astfel de scanare printre peșterile acestui depozit* înseamnă că id-ul este greșit, că scanarea este a unei peșteri
pe care depozitul nu o alimentează sau că nu ai voie să o vezi. Faptul că fișierul numește o scanare nu dă nimănui dreptul să o vadă.

### Nume

`id`-ul unei ținte, al unui rezultat, al unui pas sau al unei etape începe cu o literă mică și conține litere mici, cifre și cratime simple,
se termină cu o literă sau o cifră și are cel mult 40 de caractere: `main`, `plan-2` și `pestera-a` sunt nume;
`1`, `2024-main`, `a--b`, `Main` și `main-` nu sunt. Numele scurte ale rezultatelor (inclusiv `3d`) sunt singura
excepție, pentru că sunt propriii lor identificatori.

### Textul rămâne text

Acolo unde fișierul așteaptă text — o cale, un identificator — ce scrii este luat ca text, chiar dacă arată ca un
număr sau ca da/nu: `thconfig: 2024` este calea `2024`, iar `id: true` este identificatorul `true`. Invers nu
merge niciodată: `scale: "500"`, între ghilimele, este text și este refuzat acolo unde se așteaptă un număr.

---

## Când fișierul este refuzat

Un fișier refuzat face ca construirea să eșueze imediat după preluare: nu se compilează nimic și nu se face nicio
versiune. Rândul construirii din card arată **Ce este greșit în fișierul de pipeline**, fiecare problemă cu
rândul și coloana ei, până la cincizeci. Corectează fișierul și pune un commit nou; următoarea construire (sau
**Construiește acum**) citește commitul nou. **Rulează din nou** nu este oferit pentru o construire al cărei
fișier a fost refuzat — ar citi același fișier.

Ce este refuzat și de ce:

| Cardul spune | De ce este refuzat |
|---|---|
| Fișierul de pipeline din commit este o legătură sau un dosar, nu un fișier. | Se citește doar un fișier obișnuit; o legătură ar putea indica oriunde. |
| Fișierul de pipeline este mai mare decât poate fi un fișier de pipeline. | Peste 256 KB, peste 5.000 de valori sau o listă cu mai mult de 64 de elemente. Fișierul este mic prin natura lui; limitele țin citirea rapidă orice s-ar pune în commit. |
| Fișierul de pipeline nu este text UTF-8 sau conține un caracter care nu este acceptat. | Caractere de control, separatorii invizibili de rând și de paragraf și un marcaj de ordine a octeților oriunde în afară de început. Unele programe le citesc ca sfârșit de rând, altele nu, așa că o cheie s-ar putea ascunde în ce un diff arată ca un singur rând. |
| Fișierul de pipeline nu este YAML valid. | Rândul și coloana sunt locul unde cititorul YAML a renunțat. |
| Fișierul de pipeline conține mai multe documente YAML. | Un fișier, o descriere. |
| Fișierul de pipeline are o directivă YAML (un rând care începe cu %), care nu este acceptată. | Directivele schimbă felul în care se citește restul. |
| Fișierul de pipeline nu este o listă de chei cu valori. | Un fișier gol, sau doar cu comentarii, nu spune nimic. |
| Fișierul de pipeline folosește o ancoră YAML (&), care nu este acceptată. | Ancorele, aliasurile, etichetele și cheile de îmbinare permit unui fișier scurt să se umfle enorm sau să însemne altceva decât arată. Fișierul acesta nu are nevoie de ele. |
| Fișierul de pipeline folosește un alias YAML (*), care nu este acceptat. | Ca mai sus. |
| Fișierul de pipeline folosește o etichetă YAML (!), care nu este acceptată. | Ca mai sus. |
| Fișierul de pipeline folosește cheia de îmbinare YAML (<<), care nu este acceptată. | Ca mai sus — cu sau fără ghilimele. |
| Fișierul de pipeline dă aceeași cheie de două ori în aceeași listă de chei. | Programele nu sunt de acord care dintre cele două câștigă. |
| Fișierul de pipeline are o cheie care nu este text simplu sau care are peste 100 de caractere. | Cheile sunt nume scurte. |
| Fișierul de pipeline are mai multe niveluri imbricate decât sunt permise. | Peste 16 niveluri; formatul însuși are nevoie de șase. |
| Fișierul de pipeline conține o valoare mai lungă decât este permis. | Peste 16 KB într-o valoare. |
| Fișierul de pipeline conține un număr în afara intervalului acceptat. | Prea mare ca să fie păstrat exact, sau `.inf` / `.nan`. |
| Fișierul de pipeline nu respectă formatul unui fișier de pipeline. | Un tip greșit, o cheie necunoscută sau lipsă, o valoare în afara intervalului, un nume care nu este un [nume](#nume). Problema spune care. |
| Fișierul de pipeline are o versiune pe care acest server nu o citește. | Se citește doar versiunea 1. |
| Fișierul de pipeline descrie un tip de proiect pe care acest server nu îl construiește. | Doar `therion-project`. |
| Fișierul de pipeline folosește ceva ce nu există în această versiune SilexGIS. | O cheie plănuită pentru mai târziu — `publish`, `from-thconfig`, `needs` pe o țintă; `needs` pe un rezultat; `visibility` în `publish`; `encoding` într-un `export` — și, cu propoziții proprii (în engleză): verificarea `quality.survey-report`; după o construire sau o publicare, un pas altul decât `webhook` (*„Watchers are always told; remove this step."* pentru `notify.watchers`); `bind` cu `on` sau `propose` (*„Binding without review is not in this version of SilexGIS."*); `bind` cu `surveys` (*„Binding surveys is not in this version of SilexGIS."*). |
| Fișierul de pipeline publică un rezultat ca ceva ce acesta nu poate fi. | `survey-model` pe altceva decât un model, `vector-layer` pe altceva decât un KML sau un shapefile, `data` pe altceva decât un export SQL; `current`, `overlay` sau `bind` cu alt `to`. |
| Fișierul de pipeline preia un fișier scris de exporturile proprii ale configurației, dar nu păstrează acele exporturi (ownExports: true). | Un rezultat `from-thconfig` într-o țintă fără `ownExports: true`. |
| Fișierul de pipeline cere ca două rezultate ale aceleiași ținte să fie citite ca datele topografiei ei. | Doar un singur rezultat al unei ținte poate fi citit ca date. |
| Fișierul de pipeline numește o adresă externă de două ori după o construcție sau de două ori după o publicare. | Id-ul aceleiași adrese de două ori în `after-build` sau de două ori în `after-publish`. |
| Fișierul de pipeline numește o țintă pe care nu o are. | `target` al unei verificări sau al unui pas nu numește nicio țintă a fișierului. |
| Fișierul de pipeline cere o verificare pe care acest server nu o are. | `uses` nu numește niciuna dintre cele două [verificări](#verificări). |
| Fișierul de pipeline cere aceeași verificare a aceleiași ținte de două ori. | O singură intrare ține și `fail-on`, și `warn-on`. |
| Fișierul de pipeline cere un pas pe care acest server nu îl are. | `uses` nu numește niciunul dintre cei trei [pași](#pași-suplimentari). |
| Fișierul de pipeline cere mai mulți pași decât poate avea un fișier. | Peste opt în `steps`. |
| Fișierul de pipeline are mai multe ținte, așa că fiecare pas trebuie să spună de care ține. | Un pas fără `target` într-un fișier cu cel puțin două ținte. |
| Un pas din fișierul de pipeline cere un rezultat pe care ținta lui nu îl produce. | Un id din `outputs` care nu este al niciunui rezultat al țintei pasului. |
| Fișierul de pipeline spune că ceva are nevoie de un pas sau de o etapă pe care fișierul nu o are. | Un id necunoscut în `needs` sau în `steps` al unui pas. |
| Pașii sau etapele din fișierul de pipeline au nevoie unele de altele în cerc, așa că niciuna nu poate fi prima. | `a` are nevoie de `b`, iar `b` de `a`. |
| Fișierul de pipeline dă unei etape un nume, sau îi cere ceva, ce SilexGIS păstrează pentru sine. | O etapă numită `preview`, sau `live` cu `title` ori `who`. |
| Fișierul de pipeline numește o cale absolută, care iese din depozit sau care conține un caracter neacceptat. | O cale trebuie să rămână în depozit. Caracterele invizibile și cele care schimbă direcția textului sunt refuzate și ele, ca două căi care arată la fel să nu fie niciodată două fișiere diferite. |
| Fișierul de pipeline dă același identificator la două elemente. | Două ținte, două rezultate ale aceleiași ținte, doi pași sau două etape cu același identificator, ori un pas cu identificatorul unui rezultat al țintei lui. |
| Fișierul de pipeline cere un rezultat pe care acest server nu îl produce. | O combinație `export` care nu e în tabelul de mai sus. |
| Fișierul de pipeline cere același rezultat de două ori. | Therion ar scrie același fișier de două ori. |
| Fișierul de pipeline dă valori de intrare, dar nu extinde niciun șablon căruia să i le dea. | `inputs` lângă `targets`, fără `extends`. |
| Fișierul de pipeline extinde un șablon pe care acest server nu îl are. | Numele nu este nici un șablon livrat, nici un [șablon `local/…`](#șabloanele-instalării-tale-local) publicat sau retras al acestei instalări. O ciornă nu este găsită niciodată. |
| Fișierul de pipeline dă șablonului valori de intrare pe care acesta nu le acceptă. | O valoare de intrare necunoscută, lipsa lui `thconfig` sau o valoare de tip greșit. |

Dacă fișierul de configurație Therion numit există în commit și dacă cere ceva ce o construire nu permite (comanda
`system` a Therion, un fișier din afara depozitului) se află mai târziu, la compilare — exact ca fără fișier.

Un fișier în regulă poate cere totuși [comenzi](#comenzi) pe care acest server nu le rulează. Construirea eșuează
atunci și spune de ce:

| Construirea spune | Ce faci |
|---|---|
| Fișierul pipeline rulează comenzi într-o imagine pe care acest server nu o oferă. | Numește o imagine oferită de server; **Comenzi…** le arată. |
| Fișierul pipeline rulează comenzi, iar un administrator nu a permis asta pentru acest depozit. | Cere-i unui administrator deplin. |
| Fișierul pipeline rulează comenzi, așa că cineva care poate porni construirile acestui depozit trebuie să pornească de mână construirea. Un commit nou nu ajunge. | Apasă **Construiește acum**. |
| Serviciul care rulează comenzi nu a putut fi contactat. Încearcă mai târziu sau întreabă administratorul. | Ce spune mesajul. |
| Comenzile s-au terminat cu o eroare. Jurnalul pasului arată ce au afișat. | Citește jurnalul și corectează scriptul. |
| Ce au lăsat comenzile nu a fost folosit. Trebuie să lase cel puțin un fișier obișnuit în $SILEXGIS_OUT: fără legături, cu nume simple și nu mai mult decât poate scrie un pas. | Corectează scriptul. |

---

## Verificarea fișierului înainte de commit

Două căi, amândouă cu regulile unei construiri:

- În setările unui depozit, **Ce se construiește** → **Text**: lipește fișierul și apasă **Verifică**; spune ce
  este greșit, rând cu rând, fără nicio construire. Caseta este un editor: colorează textul, îți oferă numele pe care
  le poți folosi (Ctrl+Space), marchează ce este greșit pe măsură ce scrii și sare la problema următoare cu F8. Tab
  iese din text. Bifează **Casetă de text simplă** dacă preferi o casetă obișnuită; browserul ține minte.
- În CI-ul propriu al clubului, verificatorul `silexgis-pipeline-lint` face același lucru la fiecare push — vezi
  [Verificarea fișierului de pipeline în propriul CI](pipeline-file-ci.md), cu joburi gata făcute pentru GitHub,
  GitLab și Forgejo.

---

## Ce nu face niciodată fișierul

- Nu își dă singur dreptul de a rula ceva. Alege dintre ce construiește SilexGIS; [comenzile](#comenzi) proprii
  rulează doar unde operatorul oferă o imagine, un administrator deplin le-a permis pentru acest depozit și cineva a
  pornit construirea de mână.
- Nu dă nimănui niciun drept: cine poate construi, publica sau muta o ediție la o etapă se hotărăște în SilexGIS.
- Nu cere un `export` Therion propriu, doar exporturile de mai sus — o țintă care păstrează exporturile proprii ale
  configurației ia fișierele lor așa cum sunt scrise.
- Nu se amestecă cu setările cardului: cu fișierul, configurația și scara din card nu sunt folosite.
- Nu ține nicio adresă externă și niciun secret: `after-build` și `after-publish` numesc, după id, o adresă
  definită de un administrator.

---

[← Referință](README.md) · [O topografie construită dintr-un depozit git](topodroid-uploads.md#o-topografie-construită-dintr-un-depozit-git-experimental) ·
[Șabloane de pipeline](pipeline-templates.md) · [Verificarea fișierului de pipeline în propriul CI](pipeline-file-ci.md)
