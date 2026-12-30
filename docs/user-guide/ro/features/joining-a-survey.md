# Racordarea unei topografii la proiectul unui depozit

🇬🇧 [English](../../features/joining-a-survey.md) · 🇷🇴 **Română**

[← Referință](README.md) · Înrudite:
[O topografie construită dintr-un depozit git](topodroid-uploads.md#o-topografie-construită-dintr-un-depozit-git-experimental) ·
[Încărcarea topografiilor din TopoDroid](topodroid-uploads.md) ·
[Fișierul de pipeline](pipeline-file.md)

---

O bucată nouă de topografie sosește de pe un telefon, iar peștera își are deja proiectul Therion într-un
[depozit legat](topodroid-uploads.md#o-topografie-construită-dintr-un-depozit-git-experimental). Ca să le aduci la un loc,
cineva trebuie să copieze fișierul, să scrie rândul care îl citește, să găsească stația comună, să construiască și să se
uite. **Racordarea** face această muncă împreună cu tine:

1. spui ce stație a topografiei noi este aceeași cu ce stație a proiectului;
2. SilexGIS găsește rândurile de scris, verifică dacă Therion va găsi ce numesc ele și ți le arată;
3. serverul construiește o dată proiectul cu topografia în el — o **probă** — și pune cifrele una lângă alta;
4. descarci fișierele modificate și le pui tu în depozit.

> SilexGIS pregătește rândurile care aduc topografia în proiect și le încearcă. Nu scrie nimic în depozit.

## De unde începi

- Pe pagina topografiei ([pagina de stare a încărcării](topodroid-uploads.md#pagina-de-stare-a-unei-încărcări)), apasă
  **Racordează la un proiect…**. Butonul apare când topografia a fost trimisă cu fișierul ei Therion și peștera are un
  depozit legat la care o poți racorda.
- Sau, pe pagina peșterii, pe rândul depozitului din cardul **Depozite**, apasă **Racordează o topografie…** și alege
  topografia.

SilexGIS citește apoi cel mai nou commit al depozitului și topografia. Poate dura un minut sau două; poți pleca de pe
pagină și reveni. **Racordarea te așteaptă**: este păstrată câteva zile după ultima ei schimbare (șapte, dacă instalarea
nu spune altfel; *Păstrată până la* arată data), apoi este ștearsă împreună cu construirile ei de probă. Este doar a ta:
nu o mai vede nimeni.

Commiturile care sosesc mai târziu nu se citesc singure. Pagina spune *Ramura are commituri noi de la pregătire*, iar
**Pregătește din nou pe ultimul commit** le citește, cel mult o dată pe minut.

## Alegerea stației

Completează două câmpuri: **Stația din topografia nouă** și **Același punct în proiect**. Scrie o parte din nume și ia un
rând din listă; fiecare rând spune în ce topografie și în ce fișier este stația. SilexGIS propune stațiile cu *același
nume* și pe cele de la un *capăt de galerie*.

Sau alege-o în modelul 3D. Deschide **Topografia nouă** sau **Proiect** la *Topografiile în 3D*, apasă pe o stație, apoi pe
**Folosește această stație**. O viză are două capete, așa că, dacă apeși pe una, ești întrebat care dintre ele. Pe telefon
modelul acoperă tot ecranul, iar stațiile din apropierea celei atinse îți sunt oferite sub el. Modelul proiectului este cel
al ultimei construiri: când este al unui commit mai vechi, *o stație care este doar în model nu poate fi folosită*. Totul se
poate face și fără 3D, doar din listă.

Fiecare schimbare se salvează și se verifică imediat. **Ce a găsit verificarea** spune ce stă în cale (*Fișierele nu pot fi
făcute încă*) și ce este doar bine de știut.

### Mai multe opțiuni

**Mai multe opțiuni** deschide tot ce poate ține o racordare:

| Opțiune | Ce face |
|---|---|
| **Legături** | Până la douăzeci de legături, fiecare între stații care sunt unul și același punct (până la zece într-o legătură) |
| **Punct fix** | O stație a topografiei noi ale cărei coordonate le știi. Singur, un punct fix așază topografia, dar nu o leagă de stațiile proiectului |
| **De unde este citită topografia nouă** | Topografia din proiect care primește rândul ce o citește pe cea nouă. Dacă nu alegi, alege SilexGIS. La un proiect cu mai multe topografii principale trebuie să alegi tu |
| **Cum stă acolo** | Alături de celelalte sau înăuntrul unei topografii cu numele ei, ca numele să nu se lovească |
| **Dosarul fișierelor noi** | În depozit |
| **Punctele fixe proprii ale topografiei** | Le faci comentarii, le scoți sau le păstrezi — vezi [mai jos](#un-punct-fix-spune-unde-este-peștera) |
| **Declinație** | Înlocuiește ce spune topografia și o rotește pe toată |
| **Hărți** | Care hartă a proiectului primește o hartă a topografiei noi |
| **Adu și desenele ei** | Schițele trimise cu ea |
| **Un comentariu deasupra rândurilor noi** | Un rând, pentru cine citește fișierele mai târziu |

## Ce se va schimba

**Ce se va schimba** listează fișierele, noi și schimbate, cu numărul de rânduri adăugate și scoase. **Arată rândurile** le
arată.

## Proba

**Încearcă racordarea** construiește o dată proiectul cu topografia în el. Proba nu face nicio versiune a topografiei și
nicio ediție și nu anunță nicio adresă externă; cine vede construirile depozitului o vede acolo, marcată ca probă. Așteaptă
cât timp altă construire a depozitului este în curs. Ești anunțat când se termină.

**Înainte și după** pune apoi trei coloane una lângă alta — proiectul înainte, topografia nouă și cele două racordate:
lungimea galeriilor, denivelarea, buclele, eroarea medie de închidere, bucățile separate și cele mai slabe bucle. Pentru
prima coloană commitul trebuie să fi fost construit; dacă nu a fost, apasă **Construiește întâi acest commit**. Cu **Arată
topografia racordată în 3D** vezi rezultatul.

**Unele greșeli nu le poate arăta nicio cifră, iar pagina o spune deasupra cifrelor:**

- **O singură legătură nu face o buclă**, așa că Therion nu poate spune dacă stația este cea bună. Uită-te la model sau
  leagă și a doua stație.
- Nici mai multe legături care nu au creat nicio buclă nouă nu dovedesc nimic.
- Fără o construire cu care să se compare nu se știe dacă sunt bucle noi. Construiește întâi proiectul.

O instalare fără un compilator izolat nu poate încerca o racordare; poți totuși descărca fișierele.

## Cum iei fișierele

**Descarcă fișierele modificate** îți dă un zip cu fișierele modificate, un patch și o notă despre cum se folosesc. Pune-le
tu în depozit sau trimite-le celui care se ocupă de el. Nota spune dacă racordarea a fost încercată și cum s-a terminat proba.
Poți descărca și fără probă.

### Un punct fix spune unde este peștera

O topografie trimisă cu punctul ei fix (poziția GPS) ar fi ținută de două ori după ce este legată de proiect, așa că
SilexGIS face din acel punct un comentariu. **Un comentariu poate fi citit în continuare de oricine citește depozitul.**
Alege **Scoate-le** când acei oameni nu trebuie să afle unde este peștera; pentru o peșteră cu poziția protejată SilexGIS face
asta singur, dacă nu spui altfel. Când fișierele dau poziția exactă a unei peșteri, verificarea o spune.

## Cine poate racorda

Îți trebuie dreptul de a **modifica** și de a **construi** depozitul și să vezi **poziția exactă** a fiecărei peșteri de care
este legat depozitul și a peșterii topografiei. O topografie poate fi racordată doar la un depozit legat de peștera ei. Dacă
pierzi unul dintre aceste drepturi, racordarea se închide ca și cum nu ar fi existat.

## Când ceva nu merge

| Pagina spune | Ce faci |
|---|---|
| SilexGIS s-a oprit în timp ce citea această topografie… | De multe ori o repornire obișnuită. Apasă **Pregătește din nou** |
| SilexGIS s-a oprit de două ori la rând în timp ce citea această topografie, așa că nu o mai citește | Schimbă ceva din ce ceri și o citește încă o dată sau **Șterge** racordarea și cere cuiva să verifice topografia |
| Adresa sau ramura depozitului a fost schimbată de la pregătire | **Pregătește din nou** |
| Proiectul sau topografia au blocuri în blocuri mai adânc decât citește SilexGIS | Topografiile imbricate pe mai mult de 64 de niveluri nu se citesc |
| Nu este destulă memorie liberă ca să citească atât | Încearcă mai târziu sau spune-i celui care se ocupă de instalare. Un proiect foarte mare are nevoie de circa 1,4 GB de memorie liberă |
| Un fișier are o codare pe care Therion nu o citește | Salvează fișierul ca UTF-8 |
| Topografia sau unul dintre desenele ei citește un fișier din afara ei… sau se termină cu o bară inversă | Îndreaptă rândul și trimite topografia din nou. După o bară inversă la sfârșitul unui fișier, Therion ar continua cu fișierul următor ca și cum ar fi același rând |
| Încărcarea are mai multe topografii Therion | Trimite-o singură pe cea care trebuie racordată |
| Sunt deja prea multe racordări deschise | Șterge una de care nu mai ai nevoie. Instalarea stabilește câte poate avea o persoană și câte un depozit |

**Șterge** elimină racordarea și construirile ei de probă. Topografia și depozitul rămân cum sunt.

---

[← Referință](README.md) · [Încărcarea topografiilor din TopoDroid](topodroid-uploads.md) ·
[Datele topografiei, alte sisteme și partajările publice](repository-data-and-sharing.md) · [Fișierul de pipeline](pipeline-file.md)
