# Încărcarea topografiilor din TopoDroid

🇬🇧 [English](../../features/topodroid-uploads.md) · 🇷🇴 **Română**

[← Referință](README.md) · Înrudite:
[Topografii, drumuiri și modele 3D](surveys-and-models.md) ·
[Contul și setările](account-and-settings.md) ·
[Protecția locațiilor](../admin/location-protection.md)

---

**TopoDroid** este aplicația Android cu care topografiază mulți speologi. Poate trimite o topografie
direct în SilexGIS, din fereastra de export, așa că fișierele ajung pe pagina peșterii fără un
laptop la mijloc. Pagina aceasta este partea ta: cheia pe care o ține telefonul, locul unde urmărești
ce se întâmplă cu o încărcare și linkul pe care îl poți da altcuiva.

Pașii de pe telefon (unde stă intrarea *SilexGIS* în fereastra de export și în setările
TopoDroid) sunt descriși în documentația TopoDroid pentru această funcție; nimic de aici nu depinde
de ei în afară de adresa acestei instalări și de cheie.

---

## O cheie de acces pentru telefon

Telefonul nu ține parola ta. Ține o **cheie de acces**: un text lung, aleator, care poate face un
singur lucru — să încarce topografii în numele tău.

**Setări → Chei de acces.**

1. Scrie un **nume** pentru cheie — una pe dispozitiv e obiceiul util, pentru că un telefon pierdut
   înseamnă atunci o singură revocare și nimic altceva („TopoDroid pe telefonul meu").
2. Alege **cât timp e valabilă**. Alegerile vin de la instalare, care stabilește și cea mai lungă
   viață a unei chei.
3. Apasă **Creează cheia**.

Cheia se afișează **o singură dată**, cu un buton de copiere și un avertisment. Lipește-o imediat în
setările SilexGIS din TopoDroid. După ce închizi mesajul, nimeni — nici tu — nu mai poate citi
cheia; lista păstrează doar primele ei caractere, care servesc la deosebirea cheilor tale. Dacă s-a
pierdut, revocă-o și fă alta.

Lista arată pentru fiecare cheie numele, cum începe, pentru ce e, când a fost făcută, când a fost
folosită ultima oară, când expiră și **starea**: *Activă*, *Expirată* sau *Revocată*.

### Ce nu face niciodată o cheie

- **Nu poate citi restul contului tău**, nu schimbă nimic în afara încărcărilor de topografii și nu
  poate face sau lista alte chei. Cine găsește o cheie poate încărca topografii în numele tău și atât.
- **Nu poate deschide această pagină.** Cheile de acces se gestionează doar când ești autentificat
  cu parola; de pe un dispozitiv care ține o cheie, pagina refuză.
- **Nu se poate recupera.** Serverul păstrează o amprentă a ei, nu textul.

### Revocarea

**Revocă** lângă cheie, apoi confirmă. Telefonul care o ține este refuzat la următoarea încărcare.
O cheie revocată rămâne în listă, ca să vezi ce a fost retras.

**Schimbarea parolei nu îți revocă cheile decât dacă ceri asta.** Formularul de schimbare a parolei
(**Setări → Securitate**) și pagina de *resetare a parolei* au fiecare un comutator, **Revocă și
cheile mele de acces**, oprit implicit. Sesiunile tale autentificate se încheie oricum; cu
comutatorul pornit se revocă și fiecare cheie a ta, iar fiecare telefon are nevoie de una nouă.
Pornește-l când schimbi parola pentru că altcineva s-ar putea s-o fi avut sau ai pierdut un telefon.

Un administrator care îți resetează autentificarea în doi pași îți revocă întotdeauna toate cheile.

### Cheile sunt personale

O cheie aparține contului tău și acționează ca tine. Nu există o listă a cheilor unui club sau unui
grup de speologie, iar un administrator nici nu vede, nici nu gestionează cheile tale pe această
pagină: fiecare își face și își revocă propriile chei.

---

## Ce poate face telefonul cu încărcările tale

**Setări → Încărcări de topografii.**

| Setare | Ce face |
|---|---|
| **Produce întotdeauna** | Rezultatele pe care le vrei din fiecare topografie încărcată, în plus față de ce cere telefonul. Alegerile sunt rezultatele pe care instalarea le poate produce. Dacă nu bifezi nimic și telefonul nu cere nimic, instalarea produce setul ei implicit, pe care pagina îl numește |
| **Legături publice pentru încărcările mele** | Dacă fiecare încărcare a ta primește un link la rezultatele ei (vezi mai jos). Implicit, pornit. Telefonul poate totuși cere un link, sau niciunul, pentru o singură încărcare |
| **Publicul implicit al legăturii** | Pentru cine se deschide un link nou: **Oricine are linkul** (implicit) sau **Doar conturile autentificate** — orice cont al acestei instalări, căruia i se cere întâi să se autentifice. Telefonul poate alege altfel pentru o singură încărcare |

Toate trei sunt doar ale tale și se aplică încărcărilor de acum încolo.

---

## Unde ajunge o încărcare

O topografie trimisă din TopoDroid se păstrează la o **peșteră**. Dacă telefonul numește o peșteră,
topografia merge acolo (trebuie să ai voie să scrii în ea). Dacă nu numește niciuna, serverul face o
peșteră cu titlul topografiei.

**O peșteră făcută de pe telefon pornește cu poziția neprotejată**, dacă telefonul nu cere protecție
când trimite, și este deschisă publicului ales pe telefon — care poate fi *public*. Dacă poziția
peșterii trebuie protejată, alege asta pe telefon înainte de trimitere sau protejeaz-o pe pagina
peșterii imediat ce apare.

**O peșteră făcută de încărcare ia prima ei topografie drept formă.** Când încărcarea însăși a creat
peștera, iar peștera nu are alt model, modelul Therion al primei încărcări devine modelul curent al
peșterii, iar drumuirea lui linia cu care este desenată peștera. Versiunile următoare și încărcările
la o peșteră care exista deja nu iau niciodată singure acest loc: ce topografie desenează peștera
rămâne alegerea cuiva pe pagina peșterii. Administratorul poate opri asta (**Administrare →
Setările instalației → Încărcări de topografii**).

O peșteră poate ține **multe topografii**, iar niciuna nu este „topografia". De fiecare dată când
aceeași topografie este trimisă din nou, devine o **versiune** nouă a ei, cu momentul trimiterii;
versiunile mai vechi se păstrează.

Pe **pagina peșterii**, un card **Topografii** listează topografiile sosite de pe un dispozitiv:

| Coloană | |
|---|---|
| **Topografie** | Titlul ei |
| **De la** | Instrumentul care a trimis-o |
| **Versiuni** | De câte ori a fost trimisă |
| **Cea mai nouă versiune** | Când a sosit ultima |

Deschide o topografie ca să-i vezi versiunile, cele mai noi primele, fiecare cu starea ei și cu cine a
trimis-o. Deschide o versiune ca să vezi fișierele trimise (arhiva TopoDroid și eventualele fișiere
Therion, fiecare cu descărcare) și ce s-a făcut din ele. **Pagina de stare** deschide pagina
descrisă mai jos.

Când versiunile mai vechi ale unei topografii țin multe rezultate — peste dimensiunea de avertizare a
instalării, 500 MB dacă administratorul nu a schimbat-o — cardul arată un avertisment cu dimensiunea
lor și setarea care hotărăște câte versiuni își păstrează rezultatele (`KeepArtefactVersions`: 0
păstrează rezultatele fiecărei versiuni, 1 doar pe ale celei mai noi). Doar administratorul o poate
schimba; din cauza avertismentului nu se șterge nimic.

Cardul apare doar la peșterile care au avut o încărcare și **doar pentru cei care văd exact poziția
peșterii**: pentru ceilalți secțiunea pur și simplu lipsește, ca la o peșteră fără încărcări.
Cardul *Surse topografice* și lista de modele de mai jos sunt întregul peșterii; cardul Topografii
spune din ce încărcare vine fiecare piesă și nu le repetă.

---

## Pagina de stare a unei încărcări

Fiecare încărcare are o pagină proprie, la care ajungi din **Pagina de stare** de pe peșteră, din
notificarea primită la sfârșitul rulării sau din linkul arătat de telefon.

- **O bară de progres** cu procentul și **etapele** rulării, fiecare cu starea ei — *Arhivare*,
  *Citirea arhivei*, *Pregătirea compilării*, *Compilare*, *Salvarea rezultatelor*, *Citirea
  rezultatelor*. O etapă de care rularea nu a avut nevoie este marcată *Nu era nevoie*, iar o rulare
  oprită devreme lasă etapele următoare vizibil neatinse.
- **Ultimul lucru spus de server** și, dacă rularea a eșuat, **eroarea** cu codul ei. Codul merită
  citat când ceri ajutor.
- **Jurnalul** — afișat doar celor care pot edita peștera și îi văd exact poziția.
- **Fișierele trimise**, fiecare cu descărcare.
- **Ce s-a produs**, cu descărcare pentru fiecare și, unde SilexGIS are o pagină pentru el, cu o
  cale de a-l deschide.
- **Linkul public**, cu pentru cine se deschide, *Copiază*, *Fă un link nou* și *Retrage*. Oricine
  poate vedea încărcarea vede și adresa.
- **Un avertisment de dimensiune**, ca pe cardul peșterii, când versiunile mai vechi ale topografiei
  țin multe rezultate.
- **Rulează din nou**, pentru cei care pot edita peștera, după ce rularea s-a încheiat.
- **Racordează la un proiect…**, când topografia a venit cu fișierul ei Therion și peștera are un depozit legat la
  care o poți racorda — vezi [Racordarea unei topografii la proiectul unui depozit](joining-a-survey.md).

Pagina întreabă din nou la câteva secunde cât timp rularea merge și se oprește când se termină.

**Dacă pierzi dreptul de a vedea exact poziția peșterii** după trimitere, vezi în continuare cum a
mers propria ta încărcare — progresul, etapele, mesajul și eroarea — dar nu ce ar plasa peștera:
descărcările, jurnalul, fișierele trimise și adresa linkului public sunt lăsate deoparte.

**O instalare fără compilator** primește și citește totuși fișierele: rularea se termină la 100 % și
spune într-o propoziție că nu s-a compilat nimic. Este o notă la un succes, nu un avertisment. Dacă
o instalare compilează sau nu este decizia administratorului.

### Încă nu există „șterge această încărcare"

O încărcare terminată nu poate fi retrasă din această pagină: fișierele aduse sunt arhivate la
peșteră în clipa în care sosesc, iar ștergerea lor se face acolo unde sunt listate — *Surse
topografice* ale peșterii.

---

## Pagina de rezultate

După ce o rulare s-a încheiat, **Vezi rezultatele** de pe pagina de stare — și de pe pagina linkului
public — deschide o singură pagină cu tot ce a produs ridicarea, la aceeași adresă cu `/view` adăugat.
Merge și pe lățimea unui telefon.

- **Sus**, titlul ridicării și peștera, **Copiază linkul** și drumul către SilexGIS. *Copiază linkul*
  copiază linkul public al încărcării când are unul — oricine îl are poate deschide rezultatele — și
  altfel adresa acestei pagini, care se deschide doar pentru conturile care au voie să vadă
  încărcarea. Pe pagina din aplicație butonul deschide peștera; pe pagina unui link public, un cititor
  autentificat care are voie să vadă încărcarea primește **Deschide în SilexGIS**, iar oricui altcuiva
  i se oferă autentificarea.
- **Modelul 3D**, în două file: vizualizatorul integrat și același fișier în LochViewer (în probă).
- **Hartă și date geospațiale**: când topografia a fost așezată în lume (are un punct fix sau un
  sistem de coordonate), linia centrală de descărcat ca **KML**, **GeoJSON** sau **GPX** și o hartă cu
  linia centrală — pe pagina din aplicație peste fundalul implicit al instalării (OpenTopoMap când nu
  există unul), pe pagina unui link public peste OpenTopoMap. O topografie care nu a putut fi așezată
  spune asta.
- **Cifre de la compilator**: lungimea topografiată, lungimea după compensarea buclelor, lungimea în
  plan și cea verticală, denivelarea, extinderea nord–sud și est–vest cu stația de la fiecare capăt și
  altitudinea, nordul sau estul ei, stațiile, vizele, buclele și eroarea medie de închidere, sistemul de
  coordonate și declinațiile magnetice folosite, un grafic al erorii fiecărei bucle și un tabel al
  buclelor cu stațiile prin care trec. Când topografia nu are niciun punct fix, pagina spune că
  altitudinile și coordonatele ei sunt relative.
- **Analiza topografiei din această încărcare**: statisticile, rețeaua, orientarea și profilul de
  adâncime, măsurate pe topografia din această încărcare — nu pe cea după care este desenată acum
  peștera, care poate fi altă încărcare. O topografie care nu a putut fi așezată pe hartă, sau a cărei
  citire nu s-a încheiat, nu are ce analiza, iar pagina spune asta.

**Ce arată un link public.** Pagina unui link public arată tot ce e mai sus: harta, descărcările și
cifrele cu numele stațiilor, altitudinile și coordonatele. Cine are linkul poate deja descărca modelul
compilat și jurnalul compilatorului, care le conțin pe toate. Arată doar ce provine din fișierele
acestei încărcări — niciodată poziția înregistrată a intrării peșterii sau altceva din fișa peșterii,
care rămân protejate ca peste tot în SilexGIS. Retragerea linkului, sau protejarea peșterii când
linkul a fost făcut fără confirmarea protecției, le închide pe toate deodată. În SilexGIS e la fel:
oricine are voie să deschidă și să descarce fișierele trimise în această încărcare vede harta,
descărcările și cifrele. Analizele nu sunt comparate niciodată cu lungimea și adâncimea înregistrate
pentru peșteră: o încărcare poate acoperi doar o parte a peșterii sau poate fi o topografie parțială
mai veche ori mai nouă.

---

## Linkul public

Când comutatorul din **Setări → Încărcări de topografii** e pornit și instalarea permite, o încărcare
terminată primește un link de forma `…/p/survey/…`. Telefonul poate cere și el un link, sau niciunul,
pentru o singură încărcare. Fiecare link are un **public**:

- **Oricine are linkul** — se deschide **fără cont**.
- **Doar conturile autentificate** — cui îl deschide i se cere să se autentifice cu un cont al
  acestei instalări, apoi vede pagina. Nu e nevoie de niciun drept asupra peșterii în afară de a
  avea adresa.

Cine îl deschide vede:

- titlul topografiei, **numele** peșterii și momentul trimiterii;
- aceeași bară de progres și aceleași etape;
- rezultatele care pot fi deschise sau descărcate;
- **jurnalul compilatorului**: ultimele lui rânduri pe pagină și tot jurnalul de descărcat — după o
  compilare eșuată, unde spune ce nu a mers, ca și după una reușită.

**Pagina se deschide în limba celui care a trimis topografia** — limba interfeței contului său —
dacă vizitatorul nu și-a ales deja o limbă în acel browser. Comutatorul de limbă de pe pagină
funcționează ca peste tot în rest.

### Ce nu arată niciodată linkul public

- **Arhiva TopoDroid sau fișierele sursă Therion.**
- Echipa.
- **Unde se află peștera.** Pagina numește peștera și nu dă nicio poziție a ei. Rezultatele
  însele — modelul și desenele — și jurnalul compilatorului, care poate numi stații și poate repeta
  punctul fix al topografiei, sunt pentru cine are linkul: pentru asta există linkul.

### Ce este linkul și ce nu este

- **Este o adresă secretă.** Tratează-l ca pe o partajare fără parolă: cine îl are poate vedea
  rezultatele. **Retrage** linkul pe pagina de stare și nu mai funcționează pe loc; **Fă un link
  nou** îl înlocuiește, iar adresa veche nu mai funcționează nici ea.
- **O peșteră cu locația protejată primește un link doar când îl ceri explicit.** Rezultatele —
  modelul 3D și desenele — arată pe unde trec galeriile peșterii. Pe telefon îl ceri pentru acea
  singură încărcare; pe pagina de stare, **Fă un link** arată același avertisment și o casetă de
  bifat, *Înțeleg și vreau un link la rezultatele acestei peșteri protejate.* Nicio setare nu face
  asta în locul tău. Un link făcut așa este marcat *Peșteră protejată — link făcut cu știință*,
  ține minte cine l-a cerut și când, și funcționează cât timp peștera rămâne protejată. Un link
  obișnuit nu mai răspunde pe loc dacă peștera devine protejată după ce a fost făcut.
- Când nu există link, pagina de stare spune de ce, atunci când serverul dă un motiv — comutatorul
  tău, încărcarea nu a cerut niciunul, setarea instalării, lipsa dreptului de a partaja peștera sau
  protecția peșterii. **Fă un link** te lasă să alegi publicul, iar ecranul de rezultat al
  telefonului oferă și el *Fă un link nou* și *Retrage linkul*.
  **Deschide** de lângă link arată ce vede un vizitator.
- Un link greșit, retras sau care nu mai e permis spune doar „Acest link nu funcționează". Din
  răspuns nu se poate deduce care dintre cele trei a fost. Un link pentru conturile autentificate,
  deschis fără autentificare, îi cere vizitatorului să se autentifice.

---

## O topografie construită dintr-un depozit git (experimental)

Unde instalarea o pornește, pagina unei peșteri are sub topografii un card **Depozite**. Un club
care ține proiectul Therion al unei peșteri în git — pe serverul propriu sau la un serviciu
găzduit — leagă depozitul acolo o singură dată, iar fiecare commit nou pe ramura aleasă devine o
versiune nouă a unei topografii a peșterii, întocmai ca și cum cineva ar fi încărcat-o.

- **Leagă un depozit** cere adresa lui `https://` (cea de la care l-ai clona), ramura și calea
  configurației Therion în depozit (`thconfig` sau `pestera/thconfig`). Un depozit privat mai cere
  un nume de utilizator și un token de acces care îl poate doar citi. Tokenul este păstrat criptat
  și nu mai este afișat; formularul spune dacă există unul și îl înlocuiește doar când scrii altul.
  Schimbarea adresei uită tokenul păstrat, dacă nu scrii unul nou odată cu ea.
- Cu **Urmărește ramura** pornit, ramura este verificată la câteva minute (cardul spune cât de
  des), iar fiecare commit nou este construit. Oprit, o construire pornește doar când cineva apasă
  **Construiește acum**.
- O construire preia un singur commit, îl arhivează ca sursă a versiunii (`repository.tar`) și îl
  compilează în jurul configurației tale: liniile `source` și layout-urile sunt folosite așa cum
  sunt scrise, iar liniile `export` proprii sunt lăsate deoparte — construirea face rezultatele pe
  care le folosesc topografiile peșterii, la scara aleasă. Nimic din depozit nu este rulat, în afara
  [comenzilor](pipeline-file.md#comenzi) pe care i le-a permis un administrator, iar o
  configurație care dă comanda `system` a Therion este refuzată, cu fișierul și linia, la fel ca
  una care include un fișier din afara depozitului. Un depozit este compilat doar unde compilatorul
  rulează într-un sandbox; în rest este arhivat și spune că nu a fost compilat.
- Deschide rândul unui depozit ca să vezi ultimele construiri: ce a pornit-o, commitul, fiecare
  pas (**Preluare**, **Citire**, **Compilare**, **Stocare**) cu timpul și încercarea lui și, odată ce a devenit
  una, **Deschide versiunea** — pagina de stare a versiunii, cu rezultatele. Fiecare pas are un
  **Jurnal**, urmărit pe măsură ce crește cât timp pasul rulează; el spune, între altele, ce commit
  a fost construit.
- Compilarea poate rula pe alt calculator, un [nod de construire](../admin/build-workers.md), unde
  instalarea are unul. Pasul **Compilare** spune atunci **Pe** și numele acelui calculator; cât timp
  construirea așteaptă un calculator, spune *Se așteaptă un nod de construire.*
- O construire a unui commit deja construit cu aceleași setări și același compilator se termină
  imediat: pașii ei apar ca **Refolosită** și nu se face o a doua versiune.
- Înainte de compilare, o construire **citește** configurația și listează fișierele la care
  ajunge: fișierele `source`, fiecare fișier pe care îl includ cu `input`, schițele, imaginile și
  modelele pe care le numesc, plus fișierele TeX și de culori ale layout-urilor. Un commit
  ulterior care nu schimbă niciunul dintre ele — doar un README sau o fotografie, de pildă — nu
  este compilat din nou: construirea spune *Nu s-a schimbat nimic din ce citește
  această topografie*, iar versiunea făcută de un commit anterior rămâne. Când o configurație își numește
  fișierele într-un fel pe care construirea nu îl poate urmări, o spune și compilează în schimb
  fiecare commit.
- Lângă fiecare fișier compilat de o construire, **Salvează ca document al peșterii** păstrează doar acel fișier, fără să
  publici ediția. Prima dată alegi un titlu; data următoare când salvezi același rezultat, SilexGIS îți propune să îl adaugi
  ca revizie nouă a acelui document. Documentul este al tău și apare pe pagina peșterii. Fiindcă fișierul poate desena toate
  peșterile cuprinse în depozit, îl găsesc acolo doar cei care le pot citi pe toate și le pot vedea poziția; când una dintre
  peșteri devine mai târziu privată sau protejată, cine pierde peștera pierde, de la sine, și documentul. Când depozitul
  cuprinde o peșteră cu poziția deja protejată, sau una pe care o pot citi mai puține persoane, documentul îl vezi doar tu și
  nu apare pe pagina peșterii.
- Când se publică o ediție dintr-un depozit ținut pe serverul git al acestei instalări, pe commitul ei rămâne o etichetă
  git (`silexgis/live/…`), ca oricine clonează depozitul să vadă ce s-a publicat și când. Eticheta conține numere și o
  oră, fără niciun nume. **Etichetează fiecare publicare**, în setările depozitului, o oprește.
- **Compilează fiecare commit**, pe cardul unui depozit, face ca fiecare commit nou să fie
  compilat și să devină o versiune nouă, orice ar fi schimbat. Un administrator poate porni
  același lucru pentru toată instalarea, din [Setările instalației → Construiri din depozite](../admin/messaging.md#construiri-din-depozite); oprit acolo,
  fiecare depozit alege în continuare singur.
- **Oprește** încheie o construire în curs: pașii care nu au pornit sunt anulați imediat, iar cel
  care rulează, când se poate. **Rulează din nou** reia o construire încheiată de la pasul care a
  eșuat sau a fost oprit, iar **Rulează din nou de aici** de la pasul ales de tine, refolosind ce
  a fost înaintea lui.
- Un depozit își poate descrie singur construirea într-un fișier `silexgis.pipeline.yaml` aflat
  la rădăcina lui: ce configurație, ce scară, ce rezultate. Fișierul poate și să supună construirile unor
  **verificări**, să numească **etape** prin care trece o ediție spre peșteră și să adauge fișiere proprii, o
  arhivă ZIP sau un tabel al buclelor. Un commit care are acest fișier este construit după fișier, nu după
  card — vezi [Fișierul de pipeline](pipeline-file.md).
- **Racordează o topografie…**, pe rândul unui depozit, aduce în proiectul Therion al depozitului o topografie
  trimisă de cineva: spui ce stație au în comun, serverul o încearcă, iar tu descarci fișierele modificate —
  vezi [Racordarea unei topografii la proiectul unui depozit](joining-a-survey.md).
- **Construirile în timp**, pe rândul unui depozit, desenează cum au mers construirile lui în 7, 30 sau 90 de zile
  ori într-un an: cum s-au încheiat, cât au așteptat și cât au rulat și ce au consumat. Numără doar construirile
  pe care le poți vedea și care se mai păstrează.
- Ce mai poate face o ediție publicată, dincolo de topografiile peșterii — să i se citească datele
  topografiei, ca oamenii, turele, intrările și continuările pe care le numește să poată fi legate,
  să anunțe site-ul unui club sau alt sistem că s-a construit sau s-a publicat ceva, și să-și dea
  desenele oricui are o adresă — este în
  [Datele topografiei, alte sisteme și partajările publice](repository-data-and-sharing.md). Nimic
  din toate acestea nu face ceva până nu cere cineva.
- Therion poate termina fără eroare și totuși să nu scrie tot ce s-a cerut: un KML, de exemplu, are
  nevoie de o topografie cu o poziție fixată. Construirea reușește atunci cu o notă care spune asta
  și arată ce lipsește.
- Când o hartă este **prea mare pentru o pagină** la scara construirii, Therion face totuși modelul
  3D și celelalte desene, iar construirea spune asta, cu cât de mare ar fi fost pagina, aproximativ.
  **Încearcă o scară mai mică…** oferă până la trei scări care, după mărimea măsurată a peșterii,
  ar încăpea, cu mărimea planului la fiecare, sau o scară aleasă de tine. Pornește o **construire
  de probă**: același commit la acea scară, marcat *Probă 1:2000* în listă. O probă nu face nicio
  versiune a topografiei și nu schimbă nici depozitul, nici setările cardului; fișierele ei sunt
  păstrate și se descarcă la fel ca ale oricărei construiri. Proba cere aceleași drepturi ca
  o construire.
- Când Therion spune că harta **nu încape la nicio scară**, până la 1:100000, cea mai mică la care
  desenează o construire, nu se oferă nicio probă, iar construirea spune de ce. De obicei, o parte din topografie
  sau dintr-un desen se află atunci foarte departe de rest: verifică punctele fixe și scările
  scrap-urilor.
- O probă care a desenat toate hărțile oferă **Folosește 1:2000 de acum înainte…**. Unde scara vine
  din setările cardului, acestea se schimbă — e nevoie de dreptul de a modifica setările depozitului
  —, iar următoarea construire refolosește compilarea probei și face noua versiune. Unde scara vine
  din fișierele depozitului (`silexgis.pipeline.yaml` sau layout-ul configurației Therion),
  SilexGIS nu scrie în depozit: arată fișierul, rândul și textul de pus în commit.

Un depozit nu poate fi dezlegat cât timp o construire a lui este în curs — oprește întâi
construirea. Dezlegarea unui depozit lasă la peșteră topografia construită și toate versiunile ei. O
versiune făcută de o construire nu se rulează din nou din propria pagină de stare; rulează din nou
construirea ei din cardul depozitului.

### Cine ce poate face cu un depozit

Un depozit legat are drepturi proprii, ca un document sau o tură, sub o regulă care vine înaintea
tuturor: **nimeni nu ajunge la un depozit a cărui peșteră nu o poate vedea cu poziția ei exactă.** Cine
nu poate nu vede niciun card; pagina peșterii arată la fel ca și cum nu ar avea depozite.

| Ca să… | Îți trebuie, asupra depozitului | Și asupra peșterii |
|---|---|---|
| îl vezi, cu construirile și pașii lor | să-l poți vedea | — |
| îi schimbi numele, setările de construire, *Urmărește ramura* | să-l poți modifica | — |
| schimbi de unde este adus — adresa, ramura, numele de utilizator, tokenul | să-l poți modifica | dreptul de a modifica peștera |
| **Construiește acum**, **Rulează din nou** | să-l poți rula | dreptul de a modifica peștera |
| **Racordează o topografie…** | să-l poți modifica și rula | să vezi poziția exactă a fiecărei peșteri de care este legat |
| **Comenzi…** (lași fișierul lui de pipeline să ruleze comenzi) | să fii administrator deplin | — |
| **Oprește** o construire, citești **Jurnalul** unui pas | să-l poți rula | — |
| schimbi **Cine îl vede** sau clubul lui; **Acces…** (cine ce are asupra lui) | să-l poți administra | — |
| **Predă…** | să-l poți administra și să fii proprietarul lui, administrator deplin sau cineva care are toate drepturile asupra lui | — |
| îl dezlegi | să-l poți șterge | — |

**Legarea** unui depozit cere doar dreptul de a modifica peștera; cine îl leagă devine
**proprietarul** lui (*Proprietar: …* pe rândul lui) și are toate drepturile asupra lui. Construirea și
schimbarea adresei cer tuturor, proprietarului inclusiv, și dreptul de a modifica peștera.

**Cine ce are când nimeni nu a acordat nimic.** Un depozit nou este arătat celor cărora le este arătată
peștera și este legat de clubul peșterii. Membrii clubului îl pot modifica, construi și îi pot citi
jurnalele, cum pot și celelalte lucruri ale clubului; la fel Editorii instalării; Verificatorii se pot
uita. Butonul **Acces…** deschide regulile proprii ale depozitului, unde proprietarul sau cineva care îl
administrează numește alte persoane.

**Cine îl vede.** Trei variante în setările lui:

- **Orice cont autentificat** — îl vede oricine poate vedea peștera cu poziția ei; clubul de care este
  legat lucrează cu el.
- **Un club** — membrii clubului îl văd și lucrează cu el prin drepturile clubului.
- **Doar persoanele care au primit drepturi** — ascuns de publicul obișnuit al peșterii. *Nu* este
  ascuns de administratori, nici de Editorii și Verificatorii instalării, ale căror drepturi acoperă orice
  depozit, nici de membrii unui club ale cărui drepturi îl acoperă.

Când varianta aleasă ajunge la persoane cărora peștera însăși nu le este arătată, formularul spune *Este
arătat mai multor persoane decât peștera lui*. Schimbarea celor care văd un depozit, sau a clubului lui,
este o acordare de drepturi — dă membrilor unui club dreptul de a-l construi și de a-i citi jurnalele —
așa că cere dreptul de a **administra** depozitul, nu doar de a-l modifica; fără el, varianta este
arătată doar pentru citire.

**Adresa și tokenul.** Tokenul nu mai este arătat nimănui, nici proprietarului. Schimbarea adresei cere
dreptul de a modifica peștera și tokenul scris din nou odată cu schimbarea — fără el, tokenul păstrat
este uitat: un token păstrat pentru un depozit nu este trimis niciodată altuia, nici pe același server.

**Proprietarul.** Construirile automate — cele pornite de *Urmărește ramura* — rulează în numele
proprietarului și doar cât timp proprietarul ar putea porni una de mână: dacă proprietarul pierde
dreptul de a modifica peștera sau de a-i vedea poziția, rândul depozitului spune *Construirile automate
sunt oprite: proprietarul nu mai poate construi acest depozit* și nu se mai aduce nimic până când
situația este îndreptată sau depozitul este predat cuiva care îl poate construi. **Predă…** îl dă altui
cont care l-ar putea construi; noul proprietar este anunțat imediat și îl poate preda mai departe sau
înapoi. Tokenul salvat rămâne în folosință — noul proprietar poate construi cu el, dar nu îl poate citi —
deci înlocuiește-l dacă era personal.

**De ce un cont nu poate fi șters.** Un cont care deține un depozit legat nu poate fi șters; refuzul
numără *depozite legate* printre ce mai deține. Predă-le întâi pe fiecare. **Predarea nu ajunge
întotdeauna:** versiunile de topografie pe care construirile automate le-au făcut în numele
proprietarului sunt încărcările acelui cont, iar un cont care a făcut versiuni de topografie nu poate fi
șters nici el — refuzul o spune. Acele versiuni rămân ale contului și după ce depozitul își schimbă
proprietarul.

**Depozitele legate înainte ca depozitele să aibă drepturi** au fost date celui care le-a legat; unde
acel cont nu mai există, proprietarului peșterii, cu construirile automate oprite până când acesta le
pornește (*Doar proprietarul depozitului poate porni din nou construirile automate*). Cine putea construi
un depozit înainte poate descoperi că acum nu mai poate: cere-i proprietarului, sau cuiva care îl
administrează, să-i acorde dreptul.

---

## Ce poate merge prost și ce înseamnă

- **„Cheile de acces se gestionează doar când ești autentificat cu parola"** — ai deschis pagina de
  pe un dispozitiv care ține o cheie. Autentifică-te obișnuit.
- **Telefonul este refuzat** — cheia e revocată, expirată sau a fost copiată incomplet. Fă una nouă.
- **Cardul Topografii lipsește de la o peșteră despre care știi că are încărcări** — poate nu vezi
  exact poziția peșterii. Vezi [Protecția locațiilor](../admin/location-protection.md).
- **„Încărcarea nu a fost găsită sau nu ai voie să o vezi"** — adresa e greșită sau
  peștera nu îți este deschisă. Cele două nu se deosebesc intenționat.

---

[← Referință](README.md) · [Topografii, drumuiri și modele 3D](surveys-and-models.md) ·
[Contul și setările](account-and-settings.md)
