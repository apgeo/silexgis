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
| `after-build` | nu | o listă de cel mult 8 pași (vezi [După o construire, după o publicare](#după-o-construire-după-o-publicare)) | Adresele externe anunțate după fiecare construire a ramurii proprii a depozitului, reușită, eșuată sau oprită. Dată aici, o înlocuiește pe a șablonului. |
| `after-publish` | nu | la fel | Adresele externe anunțate după fiecare publicare a unei ediții. Dată aici, o înlocuiește pe a șablonului. |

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
| `continuation-list-html` | Lista continuărilor (HTML) |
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
| `from-thconfig` | da | o cale care se termină în `.pdf`, `.svg`, `.lox`, `.3d`, `.kml`, `.csv`, `.sql` sau `.html` | Un fișier scris de exporturile proprii ale configurației, relativ la rădăcina depozitului. Therion scrie o cale relativă de ieșire lângă configurația care o numește. Cere `ownExports: true` pe țintă. |
| `publish` | nu | vezi mai jos | Ce face publicarea cu rezultatul. |

### Publicarea unui rezultat

`publish` spune ce face o publicare din rezultat. Lipsind: un model ajunge modelul topografic al peșterii, un
desen devine document, orice altceva este doar de descărcat.

| Cheie | Obligatorie | Valoare | Ce înseamnă |
|---|---|---|---|
| `to` | da | `none`, `survey-model`, `document`, `vector-layer` sau `data` | `none`: doar de descărcat. `survey-model`: doar un model. `vector-layer`: doar KML-ul. `data`: doar exportul SQL — citit pentru [datele topografiei](repository-data-and-sharing.md#datele-topografiei), cel mult un rezultat al unei ținte. |
| `title` | nu | text, 1–200 de caractere | Numele lucrului făcut. Lipsind: numele depozitului și al rezultatului. |
| `current` | nu | `true` sau `false` | Doar `survey-model`: cere marcajul de model curent al peșterii. |
| `overlay` | nu | `{ kind: map-sheet, placement: manual }` | Doar `document`, un plan în PDF: îl pune și pe hartă ca planșă, poziționată după propria georeferențiere sau o dată, manual. |
| `bind` | nu | `persons`, `sessions`, `entrances`, `leads`, fiecare `off` sau `review` | Doar `data`: ce se citește din topografie ca să lege oamenii. Lipsind: toate patru, `review`. |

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

### Nume

`id`-ul unei ținte sau al unui rezultat începe cu o literă mică și conține litere mici, cifre și cratime simple,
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
| Fișierul de pipeline folosește ceva ce nu există în această versiune SilexGIS. | O cheie plănuită pentru mai târziu — `checks`, `stages`, `steps` la început; `publish`, `from-thconfig`, `needs` pe o țintă; `needs` pe un rezultat; `visibility` în `publish`; `encoding` într-un `export` — și, cu propoziții proprii (în engleză): un pas altul decât `webhook` (*„Watchers are always told; remove this step."* pentru `notify.watchers`); `bind` cu `on` sau `propose` (*„Binding without review is not in this version of SilexGIS."*); `bind` cu `surveys` (*„Binding surveys is not in this version of SilexGIS."*). |
| Fișierul de pipeline publică un rezultat ca ceva ce acesta nu poate fi. | `survey-model` pe altceva decât un model, `vector-layer` pe altceva decât un KML, `data` pe altceva decât un export SQL; `current`, `overlay` sau `bind` cu alt `to`. |
| Fișierul de pipeline preia un fișier scris de exporturile proprii ale configurației, dar nu păstrează acele exporturi (ownExports: true). | Un rezultat `from-thconfig` într-o țintă fără `ownExports: true`. |
| Fișierul de pipeline cere ca două rezultate ale aceleiași ținte să fie citite ca datele topografiei ei. | Doar un singur rezultat al unei ținte poate fi citit ca date. |
| Fișierul de pipeline numește o adresă externă de două ori după o construcție sau de două ori după o publicare. | Id-ul aceleiași adrese de două ori în `after-build` sau de două ori în `after-publish`. |
| Fișierul de pipeline numește o cale absolută, care iese din depozit sau care conține un caracter neacceptat. | O cale trebuie să rămână în depozit. Caracterele invizibile și cele care schimbă direcția textului sunt refuzate și ele, ca două căi care arată la fel să nu fie niciodată două fișiere diferite. |
| Fișierul de pipeline dă același identificator la două elemente. | Două ținte, sau două rezultate ale aceleiași ținte, cu același identificator. |
| Fișierul de pipeline cere un rezultat pe care acest server nu îl produce. | O combinație `export` care nu e în tabelul de mai sus. |
| Fișierul de pipeline cere același rezultat de două ori. | Therion ar scrie același fișier de două ori. |
| Fișierul de pipeline dă valori de intrare, dar nu extinde niciun șablon căruia să i le dea. | `inputs` lângă `targets`, fără `extends`. |
| Fișierul de pipeline extinde un șablon pe care acest server nu îl are. | Numele nu este nici un șablon livrat, nici un [șablon `local/…`](#șabloanele-instalării-tale-local) publicat sau retras al acestei instalări. O ciornă nu este găsită niciodată. |
| Fișierul de pipeline dă șablonului valori de intrare pe care acesta nu le acceptă. | O valoare de intrare necunoscută, lipsa lui `thconfig` sau o valoare de tip greșit. |

Dacă fișierul de configurație Therion numit există în commit și dacă cere ceva ce o construire nu permite (comanda
`system` a Therion, un fișier din afara depozitului) se află mai târziu, la compilare — exact ca fără fișier.

---

## Verificarea fișierului înainte de commit

Două căi, amândouă cu regulile unei construiri:

- În setările unui depozit, **Ce se construiește** → **Text**: lipește fișierul și apasă **Verifică**; spune ce
  este greșit, rând cu rând, fără nicio construire.
- În CI-ul propriu al clubului, verificatorul `silexgis-pipeline-lint` face același lucru la fiecare push — vezi
  [Verificarea fișierului de pipeline în propriul CI](pipeline-file-ci.md), cu joburi gata făcute pentru GitHub,
  GitLab și Forgejo.

---

## Ce nu face niciodată fișierul

- Nu rulează nimic: nicio comandă, niciun script, niciun hook. Doar alege dintre ce construiește SilexGIS.
- Nu cere un `export` Therion propriu, doar exporturile de mai sus — o țintă care păstrează exporturile proprii ale
  configurației ia fișierele lor așa cum sunt scrise.
- Nu se amestecă cu setările cardului: cu fișierul, configurația și scara din card nu sunt folosite.
- Nu ține nicio adresă externă și niciun secret: `after-build` și `after-publish` numesc, după id, o adresă
  definită de un administrator.

---

[← Referință](README.md) · [O topografie construită dintr-un depozit git](topodroid-uploads.md#o-topografie-construită-dintr-un-depozit-git-experimental) ·
[Șabloane de pipeline](pipeline-templates.md) · [Verificarea fișierului de pipeline în propriul CI](pipeline-file-ci.md)
