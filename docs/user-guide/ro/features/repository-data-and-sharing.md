# Datele topografiei, alte sisteme și partajările publice ale unui depozit legat

🇬🇧 [English](../../features/repository-data-and-sharing.md) · 🇷🇴 **Română**

[← Referință](README.md) · Înrudite:
[O topografie construită dintr-un depozit git](topodroid-uploads.md#o-topografie-construită-dintr-un-depozit-git-experimental) ·
[Fișierul de pipeline](pipeline-file.md) ·
[Adrese externe și partajări publice (administratori)](../admin/outside-addresses-and-public-shares.md)

---

Un depozit legat de o peșteră construiește **ediții**, iar cineva care are dreptul de publicare pe el publică o
ediție: modelul ei 3D devine modelul topografic al peșterii, desenele ei devin documentele peșterii și așa mai
departe. După o publicare mai pot urma trei lucruri. **Niciunul nu face nimic până nu îl cere cineva**:

| Ce | Cerut de | Ce face |
|---|---|---|
| [Datele topografiei](#datele-topografiei) | setările depozitului sau fișierul lui `silexgis.pipeline.yaml` — și apoi permis de o persoană | Citește numele topografilor, sesiunile topografice și stațiile marcate ca intrări și continuări, ca o persoană să le poată lega de registrul de persoane, de ture și de peșteră |
| [Anunțarea altor sisteme](#anunțarea-altor-sisteme) | setările depozitului sau fișierul lui — numind o adresă definită de un administrator | Trimite un mesaj scurt, semnat, site-ului unui club sau unui releu, după fiecare construire sau fiecare publicare |
| [Partajarea publică](#partajarea-publică) | cineva care poate partaja peșterile depozitului — și apoi deschisă de un administrator deplin | Dă o pagină publică și o adresă publică pentru fiecare fișier, care servesc cele mai noi fișiere publicate sau păstrează o singură versiune publicată |

Toate trei se află pe cardul **Depozite** al peșterii: deschide rândul unui depozit ca să vezi panourile
**Datele topografiei** și **Partajare publică**, iar setările lui pentru **Alte sisteme**.

---

## Datele topografiei

### Ce se citește

O topografie compilată de Therion spune cine a făcut-o și când. Când i se cere, SilexGIS citește asta din două
fișiere ale ediției publicate:

- **Exportul SQL** (exportul de bază de date al compilatorului, rezultatul `sql`): ridicările și sesiunile lor —
  data unei sesiuni, ridicarea, titlul și lungimea ei — și persoanele pe care fiecare sesiune le numește în
  echipă. Doar acestea se păstrează. Fișierul este citit ca text și **nimic din el nu este rulat**; stațiile și
  vizele pe care le mai conține, cu coordonatele lor, sunt sărite și nu se păstrează niciodată.
- **Modelul 3D publicat**: stațiile pe care topografia le marchează ca **intrare** și ca **continuare**, după
  numele lor. O stație marcată astfel care nu are nume propriu nu poate fi urmărită de la o topografie la alta
  și este lăsată deoparte; panoul spune câte au fost.
- **Lista continuărilor**, când ținta produce ieșirea *Lista continuărilor (HTML)*: continuările **desenate pe
  hărțile topografiei** cu un text, fără să fie marcate pe o stație. Niciun desen nu este citit.

Nu se citește nimic până nu se cere. În setările depozitului, la un rezultat, alege
**Publicat ca → Datele topografiei: nume, sesiuni, stații** pe rezultatul lui `sql`. În fișierul depozitului,
publică acel rezultat ca `data`:

```yaml
version: 1
kind: therion-project
targets:
  - id: main
    thconfig: therion/example.thconfig
    outputs:
      - lox
      - id: sql
        export: { type: database, format: sql }
        publish:
          to: data
          bind: { persons: review, sessions: review, entrances: review, leads: review }
```

`bind` este opțional: dacă lipsește, se citesc toate patru. `off` oprește citirea acelui fel și îi ascunde fila;
ce s-a citit din el înainte rămâne și este marcat ca nemaifiind în topografie. `review` — o persoană hotărăște
fiecare rând — este singura altă valoare: un fișier care cere `on` sau `propose` este refuzat cu *„Binding without
review is not in this version of SilexGIS."* Un singur rezultat al unei ținte poate fi citit ca date, și doar un
export SQL poate fi: `sql` din catalog sau un fișier al proiectului al cărui nume se termină în `.sql`. Intrările
și continuările vin din modelul 3D publicat al țintei, așa că o țintă care citește date și nu publică niciun
model nu are stații de arătat.

### Nume cu diacritice

SilexGIS îi cere compilatorului exportul propriu `sql` în UTF-8, așa că numele își păstrează diacriticele și
literele.

Un rând de export al proiectului trebuie să o ceară singur. Fără o codificare, compilatorul scrie numele în setul
lui de caractere implicit și nu doar pierde diacriticele: **unele litere devin `_`**, iar potrivirea nu le poate
recupera. Dă-i rândului codificarea:

```
export database -o survey.sql -enc utf-8
```

Ca să fie citit acel fișier în locul celui din catalog, păstrează exporturile proprii ale configurației și publică
fișierul ca `data`:

```yaml
targets:
  - id: main
    thconfig: therion/example.thconfig
    ownExports: true
    outputs:
      - lox
      - id: survey-data
        from-thconfig: therion/survey.sql
        publish: { to: data }
```

Therion scrie o cale relativă de ieșire lângă configurația care o numește, așa că `-o survey.sql` din
`therion/example.thconfig` este `therion/survey.sql`.

Un nume citit mai demult fără literele lui rămâne așa până când proiectul este construit, publicat și citit din
nou. Un nume căruia îi lipseau doar diacriticele este atunci corectat pe loc, cu persoana de care e legat. Un nume
care avea `_` revine ca nume nou, deschis, pe care îl legi din nou: SilexGIS nu ghicește ce literă era în locul
lui `_`. Cel vechi dispare sau, dacă cineva hotărâse deja despre el, rămâne marcat ca dispărut din topografie.

### Cerut nu înseamnă permis

Salvarea setărilor depozitului cu datele topografiei alese este chiar permisiunea: cine salvează este cel care a
hotărât. **Un `to: data` care sosește într-un commit al fișierului depozitului nu citește nimic.** Panoul spune
atunci doar:

> Fișierul depozitului îi cere lui SilexGIS să citească numele topografilor și sesiunile țintei main din exportul ei.

cu **Permite**, pentru cine poate modifica depozitul. Odată permisă, o țintă rămâne permisă orice ar spune
commiturile de mai târziu; un fișier oprește citirea cu `bind: … off` sau publicând rezultatul altfel.

### Când se citește

După fiecare publicare a unei ținte permise și când cineva care poate modifica depozitul apasă
**Citește din nou**. Panoul spune unde se află fiecare țintă: *se citește*, *așteaptă să fie citit*, *citit din
publicarea 12 · 3 nume și 5 sesiuni* sau că ultima citire nu a reușit — și de ce — iar **ce s-a citit înainte
rămâne**.

| Panoul spune | De ce |
|---|---|
| Exportul nu a putut fi citit ca SQL-ul compilatorului. | Nu este UTF-8 valid, un șir rămas deschis, un rând cu alt număr de valori, un arbore de ridicări care se închide în cerc sau numește un părinte care nu există, ori o valoare mai lungă de 1.000 de caractere |
| Exportul este mai mare decât citește SilexGIS. | Peste 512 MiB, sau mai multe ridicări, sesiuni, persoane sau rânduri de echipă decât primește o citire |
| Citirea exportului a durat mai mult decât permite SilexGIS. | Treizeci de secunde pentru toată citirea |
| Exportul nu conține nicio topografie, sesiune sau persoană. | |
| Exportul nu mai este în depozitul compilărilor. | |

Un fișier refuzat nu este încercat din nou de la sine: același fișier ar eșua la fel. Corectează-l, publică din nou sau apasă
**Citește din nou**.

Exportul SQL acoperă tot proiectul, orice ar selecta configurația. Când depozitul are o singură țintă, se
păstrează toate sesiunile. Când are mai multe și ținta publică și un model 3D, se păstrează doar sesiunile
ridicărilor acelui model, iar panoul spune câte au fost lăsate deoparte. Când nu publică niciun model, sau
încă nu a fost citit vreunul, se păstrează toate sesiunile, iar panoul spune lângă cifre că pot cuprinde și ridicări
ale altor ținte.

O linie centrală scrisă în afara oricărei ridicări cu nume ține de întregul proiect. Sesiunile ei se păstrează la
fel ca celelalte, cu **Întregul proiect** în locul numelui ridicării.

### Nimic nu se scrie fără o persoană

Ce se citește sunt **dovezi**: rânduri ale depozitului, arătate pe cardul lui, care nu schimbă nimic altceva.
Fiecare rând așteaptă până când o persoană îl leagă, îl ignoră sau îl lasă. Filele panoului — **Persoane**,
**Sesiuni**, **Intrări**, **Continuări** — filtrează fiecare după stare:

| Stare | Înseamnă |
|---|---|
| **Deschise** | Nu a hotărât încă nimeni |
| **Legate** | O persoană a spus cine sau ce este |
| **Ignorate** | O persoană a spus că nu este nimeni din registru sau nimic care să merite un punct — nu mai este propus |
| **Dispărute din topografie** | Ultima citire nu îl mai are. Vezi [Dispărute din topografie](#dispărute-din-topografie) |

> De aici nu se șterge niciodată nimic: dezlegarea lasă intrarea sau continuarea așa cum sunt.

La fel pentru persoane și ture: dezlegarea unui nume lasă persoana din registru, dezlegarea unei sesiuni lasă
tura. Bifând mai multe rânduri, ți se oferă **Leagă cum e propus**.

Orice act cere mai întâi dreptul de a vedea depozitul (ca să citești panoul) și dreptul de a-l modifica (ca să
faci ceva în el), apoi **ce ar cere oricum lucrul în care scrie** — panoul nu lasă pe nimeni să facă registrului,
unei ture sau peșterii ce nu ar putea face pe pagina lor:

| Act | Mai cere |
|---|---|
| **Leagă** un nume sau **Alege…** o persoană din registru | dreptul de a citi registrul de persoane, și acea persoană |
| **Adaugă în registru…** | dreptul de a ține registrul de persoane |
| **Găsește tura…**, **Leagă** o sesiune | să poți citi tura și s-o poți modifica |
| **Creează o tură…** dintr-o sesiune | dreptul de a înregistra ture |
| **Leagă de aceasta** — o intrare sau o continuare existentă | să vezi acea intrare sau continuare cu poziția ei exactă |
| **Adaugă ca intrare nouă…** | ce cere adăugarea unei intrări la peșteră: dreptul de a modifica peștera și poziția ei exactă |
| **Adaugă drept continuare…** | la fel ca pentru o intrare, și dreptul de a crea obiecte |
| **Mută la poziția din topografie…** | dreptul de a modifica acea intrare și poziția ei exactă; la intrarea principală, și dreptul de a modifica peștera |
| **Nu e în registru**, **Ignoră**, **Dezleagă**, **Redeschide** | nimic în plus |

Un act refuzat pentru un drept spune care lipsește; un buton pe care nu îl poți folosi este arătat dezactivat,
cu motivul.

#### Persoane

Fiecare rând este un nume așa cum îl scrie topografia, cu câte sesiuni îl numesc și în ce ani. Cui poate citi
registrul de persoane, panoul îi propune și cine este — **Probabil** o persoană sau **Se potrivesc mai multe
persoane** — cu aceeași potrivire ca un import de urmărire: numele întreg, numele în orice ordine, un prenume și o
inițială, o inițială și numele de familie, doar prenumele. Diacriticele nu contează la potrivire. O propunere
făcută doar după o parte din nume spune asta: *Potrivit doar după o inițială și nume*. Cine nu are dreptul de a
citi registrul vede numele din topografie și starea lor, fără nicio propunere.

- **Leagă** ia propunerea; **Alege…** caută în registru pe altcineva.
- **Adaugă în registru…** adaugă o persoană cu un nume întreg pe care îl poți corecta înainte și leagă rândul de
  ea. Nimeni nu este adăugat de două ori: când registrul are deja pe cineva cu exact acel nume, nu se adaugă
  nimeni — iar cui poate citi registrul, panoul îi oferă să lege rândul de acea persoană.
- **Nu e în registru** ignoră rândul. **Redeschide** anulează oricare dintre acestea; persoana din registru
  rămâne.
- **Leagă cum e propus**, peste mai multe rânduri bifate, leagă **doar potrivirile pe numele întreg** și le lasă
  pe cele mai slabe să le verifici tu, una câte una, spunând câte.

O legare doar *numește*: sesiunile arată persoana din registru în locul textului, iar propunerile de ture o
numără. Nu scrie nimic la persoana din registru, la o tură sau la un cont. Două nume legate de aceeași persoană —
un nume întreg și o prescurtare ca *Ion A.* — sunt cazul obișnuit. Când o persoană legată este unificată cu alta,
legarea o urmează pe cea păstrată; când o persoană legată este ștearsă, rândul spune *Legat de cineva care a fost
șters*.

#### Sesiuni

Fiecare rând este o sesiune a unei ridicări: data, ridicarea, lungimea, echipa și tura de care este legată — sau
*Legată de o tură pe care nu o poți vedea*. **Găsește tura…** propune, cel mult zece odată:

> Îți sunt propuse doar turele care au deja această peșteră, din ziua sesiunii. Ca să legi sesiunea de altă tură,
> adaugă întâi peștera la acea tură, pe pagina turei.

Se propune și câte o zi înainte și după, iar turele sunt ordonate după câte dintre persoanele legate ale sesiunii
au fost în ele (*3 persoane în comun*). Unei sesiuni fără dată i se propun turele care au peștera, cele mai noi
întâi. Nu există o căutare liberă de ture.

Când tura nu a fost înregistrată, **Creează o tură…** deschide formularul obișnuit de tură nouă, completat cu data
sesiunii, această peșteră, persoanele deja legate din echipă și un titlu. **Nu se înregistrează nimic până nu salvezi
formularul**; apoi sesiunea este legată de tură. Dacă topografia mai are sesiuni deschise din aceeași zi, bifează-le pe
cele care țin de tură: fac o singură tură. Numele de care nu este legat nimeni sunt listate deasupra formularului și
nu sunt adăugate. Dacă o tură din acea zi are deja peștera, dialogul o spune întâi.

**Leagă** marchează tura ca tură în care s-a făcut topografia acestei peșteri — peștera este trecută la tură cu
acel rol, așa cum o citesc pagina turei, turele peșterii și statisticile. **Nimic altceva din tură nu se
schimbă**: nici datele, nici oamenii, nici lungimea topografiată; **Leagă** nu creează nicio tură. **Dezleagă**
redeschide sesiunea și lasă tura așa cum este — tura spune în continuare că a topografiat peștera, iar asta se
corectează pe tură, dacă este greșit.

#### Intrări și continuări

Fiecare rând este o stație pe care modelul publicat o marchează ca intrare sau ca continuare, cu ce din peșteră
se află lângă ea:

| Panoul spune | Când |
|---|---|
| *la 15 m de Intrarea de sus* | O intrare la cel mult 15 m de o intrare a peșterii; o continuare la cel mult 5 m de o continuare |
| *la 120 m de Intrarea de sus* | O intrare la cel mult 500 m de una a peșterii — probabil aceeași intrare, pusă în alt loc |
| *Nimic din peșteră nu este în apropiere* | Nimic la aceste distanțe |
| *la 3,4 km de peșteră — verifică sistemul de coordonate al ridicării* | La peste 2 km de punctul peșterii și de fiecare intrare: semnul obișnuit al unei topografii fixate în altă zonă sau cu estul și nordul inversate |

Lista nu arată nicio coordonată, doar distanțe, și doar până la lucruri pe care le poți vedea cu poziția lor.

Fila **Continuări** listează și continuările **desenate pe hărțile topografiei**: punctele `continuation` cu text din
Therion, citite din ieșirea *Lista continuărilor (HTML)*, când ținta o produce. Fiecare își arată textul, cât a fost
explorată și cea mai apropiată stație. Desenul nu spune exact unde este punctul, așa că o continuare adăugată de aici
este pusă la acea stație, iar dialogul o spune; una fără nicio stație lângă ea nu poate fi adăugată. Dacă textul din
desen se schimbă, apare ca o continuare nouă, iar cea veche arată *Nu mai este pe hărțile topografiei*.

- **Leagă de aceasta** leagă stația de acea intrare sau continuare. Păstrează poziția pe care o are fișa
  peșterii: **legarea nu mută nimic**.
- **Mută la poziția din topografie…**, la o intrare legată, arată unde este acum intrarea, unde o are topografia, cât
  de departe sunt una de alta și sistemul de coordonate al topografiei. **Mută intrarea** este o modificare a ta la
  acea intrare: istoricul ei spune că poziția vine din topografie și o poți pune la loc de acolo. Peste 2 km ești
  întrebat încă o dată. La intrarea principală se mută și punctul peșterii. **Topografiile următoare nu o mută
  niciodată singure.**
- **Adaugă ca intrare nouă…** adaugă o intrare la peșteră, la poziția din topografie. **Adaugă drept
  continuare…** adaugă un punct de continuare sub peșteră, privat, cu proprietarul și clubul peșterii, ca la o
  intrare. Fiecare deschide o confirmare care spune ce se va scrie, în numele cui, cine îl va vedea — *O vor vedea
  cei care pot vedea poziția exactă a peșterii* — și *Ridicarea îl plasează la 85 m de punctul peșterii*. Pentru o
  stație la peste 2 km, o a doua confirmare, explicită, întreabă *Îl adaugi totuși acolo?*. O intrare nouă devine
  intrarea principală a peșterii doar dacă peștera nu avea niciuna.
- O continuare adăugată de aici *apare în lista de continuări a unei expediții după ce o tură o numește*: nicio
  tură nu o numește de la sine.
- **Ignoră** — nu este o intrare a registrului sau nu este o continuare care să merite un punct.
- O topografie fără sistem de coordonate nu are loc pe pământ: stațiile ei pot fi legate de ce există, dar din ele
  nu se poate adăuga nimic.
- Când modelul din care provin stațiile nu mai este publicat, panoul spune asta și oferă să le preia din celălalt
  model publicat de țintă, spunând mai întâi câte stații legate nu are acel model.

Ce *este* apoi o intrare sau o continuare — starea, gradul, nota ei — se modifică pe obiectul însuși.

### Dispărute din topografie

Un rând pe care ultima citire nu îl mai găsește nu este șters dacă cineva l-a legat sau l-a ignorat: arată
**Nu mai e în topografie**, pentru o stație **Nu mai este marcată în ridicare**, pentru o continuare desenată **Nu mai
este pe hărțile topografiei**, iar ce este legat de el
rămâne cum este. Un rând deschis care a dispărut este pur și simplu scos.

O sesiune nu are nume în Therion, așa că SilexGIS o recunoaște după ridicare, dată și — pentru două sesiuni ale
aceleiași ridicări în aceeași zi — după lungime, titlu și echipă. **O ridicare redenumită sau mutată, o dată
corectată**, sau una dintre acestea corectată pentru două sesiuni dintr-o zi, face sesiunea să pară nouă: apare
ca rând deschis, iar cea veche ca dispărută din topografie, tura neatinsă. Leagă rândul nou și las-o pe cea
veche.

O stație marcată ca continuare într-o topografie și nemaimarcată în următoarea este **dovada că cineva a
schimbat-o** — momentul în care o persoană ar trebui să se uite. Nimic nu schimbă de la sine starea continuării.

---

## Anunțarea altor sisteme

Site-ul unui club poate afla când topografia lui are o publicare nouă și își poate reface pagina, fără ca cineva
să copieze fișiere de mână. SilexGIS trimite **un mesaj scurt, semnat** unei adrese externe:

- **după fiecare construire** a ramurii proprii a depozitului — reușită, eșuată sau oprită, oricine ar fi pornit-o
  (o construire de probă nu este anunțată);
- **după fiecare publicare** — manuală sau automată, inclusiv o revenire, și chiar o publicare care nu a schimbat
  nimic, ale cărei fișiere apar atunci ca neschimbate.

**Adresa însăși este definită de un administrator**, o singură dată, la *Adrese externe* — cu un id, depozitele
pentru care este (ale unui club sau toate depozitele instalării) și secretul ei de semnare (vezi
[Adrese externe](../admin/outside-addresses-and-public-shares.md#adrese-externe)). Un depozit doar numește o
adresă după id: adresa și secretul ei nu sunt niciodată în depozit.

În setările depozitului, **Alte sisteme** are două liste, *După fiecare construcție, anunță* și *După fiecare
publicare, anunță*, care oferă adresele ce primesc acest depozit. Salvarea setărilor permite ce numesc ele. În
fișierul depozitului, aceleași două liste sunt `after-build` și `after-publish`:

```yaml
version: 1
kind: therion-project
inputs: { thconfig: therion/example.thconfig }
after-publish:
  - uses: webhook
    with: { endpoint: example-club-site }
```

Fiecare listă are cel mult opt pași; `webhook` este singurul pas care există, iar numirea aceleiași adrese de două
ori într-o listă este refuzată. Dată în fișier, o listă o înlocuiește pe cea a șablonului. O schimbare a uneia
dintre liste nu compilează nimic din nou și nu face o ediție nouă.

### Fișierul depozitului cere; o persoană permite

O adresă care sosește într-un commit al fișierului depozitului nu trimite încă nimic. Setările o arată ca
**Cerut de fișierul din depozit**, cu **Permite**, pentru cine poate modifica depozitul. **Permisiunea acoperă
acea adresă doar pentru acel eveniment**: numirea aceleiași adrese la cealaltă cheie cere din nou. Așa, un commit
singur nu face niciodată SilexGIS să spună unei adrese ceva ce nu i s-a mai spus.

Un id care nu numește nicio adresă a acestei instalări, sau una care nu primește acest depozit, nu este o greșeală
în fișier: setările îl arată *Indisponibil pe acest server* și nu i se trimite nimic niciodată. Un fișier scris
pentru o instalare se construiește și pe alta.

### Ce nu se trimite niciodată

> Un mesaj nu conține nicio poziție, niciun nume de peșteră și nicio persoană, iar despre un depozit al unei
> peșteri cu poziția protejată nu se trimite nimic.

Un mesaj poartă id-ul și numele depozitului, numerele construirii sau ale publicării, date, ramura și commitul și —
după o publicare — numele, mărimile și amprentele fișierelor publicate și dacă fiecare s-a schimbat. Când o peșteră
a depozitului este protejată, setările spun *Nu se trimite nimic: poziția unei peșteri este protejată*. Forma
mesajului și cum își verifică un receptor semnătura sunt pe
[pagina administratorilor](../admin/outside-addresses-and-public-shares.md#ce-spune-un-mesaj).

---

## Partajarea publică

O **partajare publică** este o pagină a unui depozit pe care o poate deschide fără cont oricine are adresa ei: un
titlu, un text și până la douăzeci dintre fișierele publicate ale depozitului, fiecare cu **Descarcă**. Așa își
pune un club planul și modelul cele mai noi pe site, sau le dă unui ziar, fără să autentifice pe nimeni.

**Partajarea publică este oprită pe o instalare până când operatorul ei o pornește**, iar cât timp este oprită
panoul nu apare deloc. Se pot partaja doar desene și modele — modelele 3D (`.lox`, `.3d`), planurile și
profilele desfășurate în PDF și SVG, KML și DXF, și un fișier al proiectului care este PDF, SVG, `.lox`, `.3d`
sau KML. **Niciodată** exportul SQL sau CSV, listele de ridicări și de continuări, un shapefile sau o pagină
HTML: acestea numesc fiecare stație și persoană a proiectului.

### Facerea unei partajări

**Partajează fișiere…** pe panoul **Partajare publică**. Cere dreptul de publicare pe depozit și dreptul de a
**partaja fiecare peșteră de care este legat depozitul** și este refuzată cât timp depozitul publică singur fiecare
construire. O peșteră cu poziția protejată cere un pas în plus, vezi
[O peșteră cu poziția protejată](#o-peșteră-cu-poziția-protejată). Apoi: un titlu, un text afișat pe
pagină, o dată de încheiere (niciuna sau una până la cât permite instalarea), **Ce versiune** (vezi
[Mereu cea mai nouă sau o singură versiune](#mereu-cea-mai-nouă-sau-o-singură-versiune)), fișierele — fiecare cu o
etichetă și ultima parte a adresei lui — și propozițiile care spun ce înseamnă partajarea:

> Oricine are adresa poate descărca aceste fișiere. Ele arată galeriile peșterii pe o grilă de coordonate și
> numesc persoanele care au ridicat-o.
>
> Retragerea partajării oprește descărcările noi. Nu poate lua înapoi copiile deja descărcate.
>
> Fiecare fișier urmează cea mai nouă publicare: tot ce se publică ulterior devine public imediat.
>
> Un administrator deplin se uită la fișiere o singură dată, înainte ca partajarea să se deschidă: tot ce se publică
> ulterior devine public fără o a doua privire. Administratorii deplini sunt anunțați de fiecare astfel de publicare,
> iar partajarea este marcată până când unul dintre ei se uită din nou.
>
> Adresa fiecărui fișier conține adresa acestei partajări: cine primește legătura unui fișier poate deschide
> toată pagina, iar adresa nu poate fi schimbată ulterior fără a strica legăturile deja puse.
>
> Partajarea se închide singură dacă poziția unei peșteri de care este legat depozitul devine protejată și nimeni nu a
> confirmat acea peșteră, dacă depozitul este legat de alte peșteri sau dacă începe să publice singur fiecare
> construcție. SilexGIS nu poate vedea ce altceva arată desenele.

și două căsuțe care trebuie bifate amândouă: *Am citit* și *Aceste fișiere arată doar: Peștera Exemplu. Am
verificat că nu arată nicio altă peșteră cu poziția protejată.* — cu numele peșterilor de care este legat
depozitul. Cine a bifat, când și pentru ce peșteri se înregistrează.

### Mereu cea mai nouă sau o singură versiune

**Ce versiune** se alege când faci partajarea și nu se mai poate schimba după aceea: fă în schimb altă partajare.

- **Mereu cea mai nouă publicată** urmează publicările: tot ce se publică mai târziu devine public imediat.
- **O versiune publicată, care rămâne aceeași** dă fișierele acelei versiuni și după publicările următoare. Corecturile
  publicate mai târziu nu ajung în ea. Serverul păstrează acele fișiere cât timp partajarea este deschisă; retragerea
  le eliberează. Pagina ei spune ce versiune arată și, când există una mai nouă, spune și asta, fără o legătură către
  ea.

Dacă cineva șterge sau înlocuiește de mână documentul peșterii făcut de o versiune păstrată, fișierul iese din
partajare, iar o nouă publicare nu îl aduce înapoi.

### O peșteră cu poziția protejată

Fișierele unei peșteri protejate nu se partajează decât dacă o confirmi **pentru acea peșteră, pe nume**. Dialogul arată
atunci un avertisment roșu:

> Oricine are adresa află unde este această peșteră: desenele și modelele conțin coordonatele ei. Oamenii dau adresele
> mai departe.
>
> O descărcare nu poate fi luată înapoi. Retragerea partajării sau protejarea din nou a peșterii nu șterge o copie pe
> care o are deja cineva.

Trebuie să vezi exact unde este peștera și să o poți partaja. Numele tău, momentul și peșterile se înregistrează, iar
partajarea este marcată **Peșteră protejată** pentru administratori, care deschid în continuare fiecare partajare.

O astfel de partajare se închide singură, până o confirmă cineva din nou, când:

- SilexGIS constată că nu mai poți vedea exact unde este peștera sau nu o mai poți partaja — verifică la fiecare vizită
  și, fără vizite, la fiecare câteva minute. Un drept dat înapoi mai târziu nu redeschide partajarea;
- contul tău este șters;
- depozitul este legat de altă peșteră sau devine protejată o peșteră pe care nu ai confirmat-o;
- această peșteră nu mai este protejată și apoi este protejată din nou.

Cât timp contul tău este doar blocat, partajarea este închisă și ea și se redeschide singură odată cu contul. **Pagina
publică nu spune niciodată că o peșteră este protejată și nici de ce este închisă o partajare.**

### Fișiere făcute pentru o peșteră de care depozitul nu mai este legat

O versiune publicată ține minte peșterile de care era legat depozitul când a fost făcută. Dacă nu mai este legat de una
dintre ele, dialogul numește acea peșteră, iar versiunea o poți partaja doar dacă poți partaja și acea peșteră.
Versiunile pe care nu le poți partaja nu apar în listă. Administratorii văd numele peșterii lângă partajare.

### Tot ce desenează depozitul devine public

**SilexGIS verifică peșterile de care este legat depozitul. Nu poate vedea ce arată desenele.** Un depozit legat de
Peștera Exemplu al cărui proiect Therion conține și topografia unei peșteri vecine desenează și acea peșteră, pe
același plan, pe aceeași grilă — iar SilexGIS nu are cum să știe. De aceea există a doua căsuță și de aceea se uită
un administrator deplin înainte ca partajarea să se deschidă: cine cunoaște topografia este singura verificare
care există. Partajarea unui depozit legat de mai multe peșteri se închide în întregime când oricare dintre ele
devine protejată și nimeni nu a confirmat acea peșteră.

### O deschide un administrator deplin

O partajare nouă nu se deschide singură. *Se deschide după ce un administrator deplin a verificat-o*: cei care
administrează depozitul și administratorii deplini ai instalării sunt anunțați că așteaptă, iar un administrator
deplin o deschide din pagina administratorilor, după ce îi descarcă fișierele. Până atunci adresa ei nu duce
nicăieri. Adăugarea unui fișier la o partajare sau confirmarea ei din nou pentru alte peșteri o trimite înapoi să
aștepte un administrator deplin.

### Publicările de mai târziu devin publice fără o a doua privire

O partajare care urmează cea mai nouă publicare servește **cel mai nou fișier publicat** al fiecărui rezultat, așa că
**fiecare publicare de mai târziu devine publică imediat**, fără ca cineva să se mai uite. (O partajare care păstrează o
singură versiune nu este atinsă de publicările următoare.) În schimb, SilexGIS face vizibilă fiecare astfel de
schimbare: fiecare publicare care schimbă un fișier al unei partajări deschise este înregistrată, administratorii
deplini sunt anunțați, iar partajarea este marcată **„publicat de la deschidere"**, cu data, pe panoul depozitului
și pe pagina administratorilor, până când un administrator deplin se uită din nou la ea. O schimbare a titlului,
textului, datei de încheiere sau a numelui unui fișier pe pagina ei după deschidere este marcată la fel (**„schimbată de la deschidere"**). Un marcaj
cere o a doua privire; nu închide partajarea. Și dialogul de publicare o spune: *N partajări publice urmează aceste
fișiere: ce publici devine public imediat.*

### Ce închide singur o partajare

O partajare este verificată la fiecare cerere, de pagină și de fișier deopotrivă. Nu răspunde nimic — același
*Această adresă nu duce nicăieri* ca o adresă care nu a existat niciodată — cât timp este adevărat oricare dintre
acestea:

| Panoul spune | Ce o readuce |
|---|---|
| Așteaptă un administrator deplin | Un administrator deplin o deschide după ce se uită la fișiere |
| Închisă: poziția unei peșteri este protejată | **Confirmă din nou…**, numind peștera protejată, și apoi un administrator deplin; sau poziția peșterii nemaifiind protejată |
| Închisă: nu mai răspunde nimeni pentru partajarea peșterii protejate | **Confirmă din nou…** — de cineva care vede exact unde este peștera și o poate partaja |
| Închisă: s-a schimbat ceva la peșterile ei (când nu poți vedea una dintre ele) | **Confirmă din nou…** — de cineva care vede toate peșterile de care țin fișierele |
| Închisă: peșterile acestui depozit s-au schimbat | **Confirmă din nou…** pentru peșterile pe care le are acum depozitul — de cineva care le poate partaja pe toate |
| Închisă: o peșteră a acestui depozit nu mai există | Confirmarea din nou; dacă ediția publicată încă numește peștera care nu mai există, mai întâi o publicare nouă |
| Închisă: depozitul publică singur | Depozitul să nu mai publice singur fiecare construire |
| Încheiată | Nimic: i-a trecut data de încheiere sau cea mai lungă viață permisă de instalare. Fă una nouă |
| Retrasă | Nimic. Fă una nouă |
| Serverul nu mai partajează | Operatorul să pornească din nou partajarea — ce nu a fost retras se redeschide |
| Nu a mai rămas nimic de arătat | O publicare nouă a fișierelor sau o schimbare a partajării |

Un fișier al unei partajări poate ieși din ea în timp ce restul rămân: un fișier *Nu mai este publicat* (rezultatul
lui a fost redenumit sau scos) și un fișier *Înlocuit sau șters manual în peșteră — nu este servit*. Un fișier scris
în peșteră — un document, modelul, o planșă — este public doar cât timp peștera arată acel fișier, așa că
înlocuirea sau ștergerea lui pe pagina peșterii îl scoate din partajare; pagina peșterii spune asta (*Este public și
printr-o partajare…*). **Dezlegarea depozitului** îi încheie și partajările, iar confirmarea spune câte.

### Retragerea

**Retrage**, pe panou, pentru cine are dreptul de publicare sau de administrare pe depozit:

> Adresa nu mai funcționează din acest moment și nu poate fi readusă.

Următoarea cerere a paginii sau a oricărui fișier al ei este refuzată; nicio adresă de descărcare nu supraviețuiește
retragerii. Nu poate lua înapoi o copie pe care cineva a descărcat-o deja. Un administrator deplin poate retrage
dintr-odată toate partajările instalării.

### Pagina publică

Adresa partajării este `https://<instalarea>/p/builds/…`; **Copiază adresa** de pe panou o dă celui care poate
partaja depozitul. Pagina arată titlul, textul ca text simplu, numele peșterilor și fiecare fișier: eticheta,
mărimea, *Versiunea 12 · publicată la 20 decembrie 2026* și **Descarcă**, plus data de încheiere, dacă există. O
partajare care păstrează o singură versiune o spune: *Această pagină arată versiunea 12, publicată la 20 decembrie 2026,
și nu se schimbă când se publică una mai nouă.*

- **Vezi în 3D**, lângă un model `.lox` sau `.3d`, îl desenează pe pagină. Nimic din vizualizator nu se încarcă până nu
  apasă cineva; un browser care nu poate desena în 3D o spune, iar descărcarea rămâne.
- **Descarcă tot (zip)** dă toate fișierele odată, când sunt cel puțin două și încap împreună în mărimea permisă de
  operator (1024 MB, dacă nu este stabilită alta). Un fișier care încetează să fie partajat în timpul descărcării este
  lăsat afară și numit în `NOT-INCLUDED.txt`, în arhivă.

Desenele nu au previzualizare și nu există o hartă. **Pagina nu spune nimic despre protecție**: nu poate promite ce nu
arată un desen. Fișierele partajării și datele pe care le citește pagina ei cer motoarelor de căutare să nu le
indexeze; un link pus la vedere poate fi totuși găsit și urmat.

### Pentru site-ul unui club

- **Pune un link la adresa unui fișier** — adresa butonului lui **Descarcă** de pe pagina partajării — în loc să
  aduci fișierul pentru fiecare vizitator. La o partajare care urmează cea mai nouă publicare, acea adresă dă mereu cel
  mai nou fișier publicat, așa că un buton de pe pagina clubului nu trebuie schimbat niciodată.
- Instalarea limitează cât poate lua o adresă: cereri pe minut, **cel mult două fișiere publice odată** și un
  răspuns este întrerupt după o limită de timp stabilită de operator. Un site care aduce fișierele pe propriul
  server trimite toți vizitatorii de la acea singură adresă, așa că adu-le o dată, păstrează copia și întreabă din
  nou cu `If-None-Match` — un fișier neschimbat răspunde *not modified* și nu costă nimic. Un fișier ocupat
  răspunde *too many requests*, cu un *Retry-After*.
- **Un script din browserul unui vizitator nu poate citi datele paginii de pe altă origine.** Un link simplu
  merge; o cerere de pe serverul clubului merge; un script de pe pagina clubului care citește pagina partajării nu
  merge.
- **Adresa unui fișier dă de gol toată partajarea**: conține adresa partajării. Dă-o cuiva și poate deschide
  pagina și orice alt fișier al ei.
- Ca să reîmprospătezi copia site-ului imediat ce se publică ceva, combină cele două: o
  [adresă externă](#anunțarea-altor-sisteme) anunțată după fiecare publicare spune ce fișiere s-au schimbat.

---

## Ce nu face nimic din toate acestea

- Nu mută niciodată singur o poziție: o intrare se mută la locul din topografie doar când o cere o persoană. Nu șterge
  niciodată o persoană, o tură, o intrare sau o continuare și înregistrează o tură doar când o persoană salvează
  formularul.
- Nu citește niciodată datele unei topografii, nu anunță o adresă externă și nu deschide o partajare pentru că a
  cerut-o un commit: hotărăște o persoană, de fiecare dată.
- Nu trimite niciodată unei adrese externe o poziție, numele unei peșteri sau o persoană și nu spune niciodată
  nimic despre un depozit al unei peșteri cu poziția protejată.
- Nu face niciodată publică o partajare înainte ca un administrator deplin să se fi uitat la ea, nu partajează
  niciodată fișierele unei peșteri protejate fără ca o persoană cu nume să fi confirmat acea peșteră și nu pretinde
  niciodată, pe pagina publică, că un desen nu arată nimic protejat.

---

[← Referință](README.md) · [Fișierul de pipeline](pipeline-file.md) ·
[O topografie construită dintr-un depozit git](topodroid-uploads.md#o-topografie-construită-dintr-un-depozit-git-experimental) ·
[Adrese externe și partajări publice](../admin/outside-addresses-and-public-shares.md) ·
[Partajare, coduri QR și pagini publice](sharing-and-public-pages.md)
