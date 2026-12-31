# Fișiere de geodate

🇬🇧 [English](../../features/geodata.md) · 🇷🇴 **Română**

[← Referință](README.md) · Flux:
[Importul unui sezon de puncte GPS](../workflows/import-a-gps-file.md)

---

**Registru → Geodate** conține fișierele vectoriale pe care le-ai încărcat, hărțile raster și
registrul a ce a creat fiecare import.

Trei file: **Fișiere vectoriale**, **Hărți raster**, **Importuri**.

---

## Fișiere vectoriale

### Încărcarea

Trage fișiere înăuntru sau fă clic pentru a alege. Acceptate:

**GPX · KML · KMZ · GeoJSON · shapefile arhivat · CSV cu coloane de coordonate · WKT** — cel mult
**150 MB** pe fișier.

**Fiecare fișier lăsat aici primește un rând propriu** sub zona de încărcare, pe această filă și
pe **Hărți raster**: o bară de progres cât timp este trimis, *serverul verifică fișierul* după ce a
ajuns, apoi ce a făcut serverul cu el — sau **de ce a fost refuzat**, în cuvinte: motivul dat de
server, o legătură pierdută sau un fișier mai mare decât lasă să treacă un proxy aflat în fața
serverului. Rândul rămâne până când îl închizi; **Șterge cele terminate** le șterge dintr-odată pe
cele terminate.

**Dacă poți încărca doar pentru grupul tău de speologie**, pagina o spune deasupra zonei de
încărcare, pe ambele file: ce încarci va aparține acelui grup. Dacă sunt mai multe grupuri,
întreabă pentru care și nu primește niciun fișier până nu alegi. Cine din grup poate citi și
corecta fișierul este hotărât de regulile grupului, oricare ar fi vizibilitatea. Ce ai încărcat tu
poți corecta și șterge oricând.

Importul rulează în fundal. Stare: *În așteptare → Se importă… → Importat* (sau *Eșuat*).

Fiecare fișier devine un **strat** pe care îl poți aprinde în arborele de straturi al hărții,
cu propriul dreptunghi de încadrare și cu suprascrieri de stil. Acesta este fișierul *desenat pe
hartă* — încă nu este în registru.

### În registru

Desenarea este jumătate din treabă. **Verifică și importă în registru** transformă punctele în
peșteri, intrări și fenomene de suprafață, propunând ce este fiecare pornind de la obiceiurile de
denumire ale clubului. Acesta este un flux întreg:
[Importul unui sezon de puncte GPS](../workflows/import-a-gps-file.md).

Contururile nu sunt propuse după nume: revizuirii i se spune o singură dată în ce tip de zonă
devine fiecare contur. O hartă geologică de poligoane devine **unități geologice**, iar coloana ei
de tip de rocă devine litologia lor — vezi [Importul unei hărți geologice](geology.md#importul-unei-hărți-geologice).

### Administrare

Caută după nume, editează detaliile unui fișier, șterge-l — ceea ce îi șterge și obiectele
importate, iar confirmarea o spune.

**Înlocuiește fișierul** dă unui strat un fișier mai nou. SilexGIS te întreabă întâi și îți spune cine vede stratul: nu se
verifică a cui peșteră este desenată în fișier. Stratul își păstrează numele, stilul, cine îl vede și peștera și este desenat
ca înainte până când este citit fișierul nou; dacă nu poate fi citit, stratul rămâne cum este, iar lista spune de ce
(*Fișierul nou nu a fost preluat*). Fișierul nou trebuie să fie în același format. Un shapefile este un `.zip` cu `.shp`,
`.shx`, `.dbf` și `.prj` direct în rădăcină, toate cu același nume; unul fără `.prj` este refuzat, pentru că nimic nu spune
unde se află.

**Când o peșteră îți este închisă.** Dacă ai legat un strat sau o hartă de o peșteră pe care nu o mai poți vedea, acestea
dispar din listele tale și de pe hartă. Pagina arată atunci un anunț, *Un strat al tău este legat de o peșteră pe care nu o
poți vedea*, cu câte un rând pentru fiecare: ce fel este și ziua în care l-ai încărcat, nimic mai mult. Îl poți șterge de
acolo. Dacă vrei în schimb să fie dezlegat de peșteră, cere-i unui administrator.

### Filtrarea listei

Lângă caseta de căutare, **Condiții…** deschide același editor de condiții ca galeria, pe lumea
fișierelor geodata: *Formatul fișierului*, numele, proprietarul, vizibilitatea, datele și *Poziția*
amprentei fișierului. **Aplică** restrânge lista și pune condițiile în adresa paginii, așa că
linkul le poartă. **Aplică un filtru salvat…** alege unul după nume (pot fi alese doar filtrele
despre fișiere geodata), **Salvează ca filtru…** păstrează condițiile de pe ecran sub un nume și
pentru publicul alese de tine, iar eticheta de lângă butoane spune din ce filtru salvat vin
condițiile și dacă le-ai schimbat între timp. Lista este mereu cerută cu accesul tău: un filtru
partajat de altcineva arată exact fișierele pe care le-ai fi găsit scriind aceleași condiții, iar
un fișier pe care nu ai voie să-l citești nu este niciodată numărat. Trecerea la altă filă lasă
condițiile în urmă.

---

## Hărți raster

Vezi [Hărți raster georeferențiate](georeferenced-maps.md).

---

## Importuri

Registrul fiecărui import confirmat. Un rând per import, arătând:

| Coloană | |
|---|---|
| **Fișier** | Fișierul de geodate, fotografiile sau încărcarea de pe telefon din care a venit |
| **Cum** | *Verificat* sau *Fără verificare* |
| **Confirmat** | Când |
| **Ce a creat acest import** | Detaliu extensibil |

Și lucrul care face importul sigur de experimentat: **Anulează**. Șterge toate obiectele create
de acel import — *„Ștergi toate cele n obiecte create de acest import?"* — inclusiv pe cele
agățate de înregistrări care existau deja. Un import anulat este marcat ca atare, nu dispare.

Confirmarea spune că **fiecare peșteră și obiect creat de import poate fi restaurat**: anularea
le șterge așa cum le-ai șterge de mână, câte o ștergere pentru fiecare, deci ajung apoi la
[Peșteri și obiecte șterse](caves-and-entrances.md#peșteri-și-obiecte-șterse). Pentru un import
care a creat **ture**, adaugă că și acestea pot fi restaurate și pentru cât timp — ele ajung la
[Ture șterse](trips.md#ștergerea-și-restaurarea-unei-ture). Detaliul unui import anulat marchează
fiecare astfel de obiect ca *Șters* și trimite acolo de unde poate fi restaurat.

Un import se anulează întreg sau deloc. Când una dintre intrările făcute de el are o regulă care te oprește să o ștergi,
anularea este refuzată și spune de ce; o poate face un administrator.

Dacă fișierul-sursă a fost șters între timp, rândul o spune; dacă importul nu a creat nimic, o
spune și pe asta.

### Anularea unei încărcări de pe telefon

Încărcările de pe **telefon** apar tot aici, dar diferă de un import de fișier: majoritatea liniilor
lor **schimbă peșteri și obiecte care existau deja**, nu creează altele noi. De aceea o încărcare se
anulează punând lucrurile înapoi, nu doar ștergând.

Deschide o încărcare ca să-i vezi liniile. Fiecare linie numește peștera sau obiectul vizat;
deschide o linie ca să vezi **ce a schimbat încărcarea în el** — fiecare câmp cu valoarea dinainte și
de după. Ecranul nu ghicește care câmpuri au fost schimbate din nou între timp: asta o stabilește
serverul, cu aceeași regulă după care anulează.

- **Anulează această încărcare** pune fiecare valoare înapoi cum era înainte de încărcare, șterge ce a
  creat încărcarea și aduce înapoi ce a șters. Un câmp pe care altcineva l-a schimbat din nou după încărcare **rămâne cum
  este**, iar rezultatul de dedesubt spune ce câmpuri au rămas și de ce.
- **Anulează acest rând** face la fel pentru o singură linie și lasă restul încărcării în vigoare.
  Încărcarea se consideră anulată când toate liniile au fost anulate.
- **Anulează oricum** pune înapoi și câmpurile schimbate între timp. Modificările de după sunt
  înlocuite, dar rămân în [istoricul](history-and-audit.md) peșterii, de unde pot fi readuse. O
  poziție pe care nu ai voie s-o vezi exact nu este niciodată pusă înapoi, orice ai apăsa, iar o intrare a cărei regulă
  proprie te oprește să o editezi rămâne cum este.

O încărcare o poate anula doar contul care a confirmat-o sau un administrator. După ce o linie a fost
anulată — chiar și cu un câmp rămas — nu mai poate fi anulată de aici; câmpul rămas poate fi readus
din istoricul peșterii.

Vezi și [Telefon și sincronizare offline](mobile-sync.md).

---

## Exportul

Direcția inversă se află pe paginile de listă și pe hartă, nu aici. Peșterile, obiectele și
fișierele de geodate se exportă ca:

**GeoJSON · GPX · KML · CSV · shapefile arhivat**

Unde un loc are **altitudine**, exportul o poartă, iar importul fișierului o păstrează. În CSV face
parte din geometria scrisă. Un shapefile ține altitudini pentru tot stratul sau deloc, așa că le
poartă numai când toate locurile din export au una.

Un export din registrul peșterilor sau din lista de obiecte cuprinde **tot ce găsește filtrul
listei**, nu doar pagina de pe ecran — vezi
[Căutare și filtre](search-and-filters.md#filtrarea-pe-paginile-de-listă). Peșterile se pot
exporta și pentru interschimb, ca
[KarstLink](caves-and-entrances.md#partajarea-peșterilor-în-formatul-de-interschimb).

Pe pagina **Geodate**, **Exportă fișierele din listă** scrie rândurile importate ale **tuturor
fișierelor pe care le arată lista** — se aplică atât căutarea după denumire, cât și condițiile — ca un
singur strat, fiecare rând purtând numele fișierului său într-o coloană `geofile`. Un fișier pe care
nu ai voie să-l citești nu apare în el, oricine ar trimite legătura. O selecție de peste 200 de
fișiere sau de peste 200.000 de rânduri este **refuzată**, cu îndemnul de a restrânge filtrul și de a
exporta pe părți, în loc să fie tăiată. Butonul de export de pe un rând exportă în continuare doar
acel fișier.

Lista de ture își păstrează controalele proprii, iar exportul ei în foaie de calcul le urmează.
Ruta de export acceptă și un filtru de ture (condiția dintr-o legătură sau un filtru salvat) pentru
programele care o apelează: o tură trebuie să le îndeplinească pe amândouă, iar un filtru care nu
poate fi citit este refuzat în loc să exporte toate turele. Deocamdată nicio pagină a listei de ture
nu trimite un astfel de filtru. Turele pe care nu ai voie să le citești nu ajung niciodată în fișier.

Un export poartă doar ce ai voie să citești, cu aceeași protecție a locațiilor ca ecranul.

---

Flux: [Importul unui sezon de puncte GPS](../workflows/import-a-gps-file.md) ·
Înrudite: [Reguli de detectare](../admin/vocabularies.md#configurare--reguli-de-detectare)
