# Nori de puncte (scanări LiDAR)

🇬🇧 [English](../../features/point-clouds.md) · 🇷🇴 **Română**

[← Referință](README.md) · Înrudite: [Topografii, drumuiri și modele 3D](surveys-and-models.md) ·
[Vizualizarea 3D](3d-view.md) · [Spațiu de stocare](../admin/storage.md)

---

Un scaner laser purtat printr-o peșteră înregistrează milioane de puncte ale pereților ei.
SilexGIS păstrează o astfel de **scanare** printre topografiile peșterii, o desenează de sine
stătător și în scena 3D și o plasează pe hartă. Primește o scanare în două forme:

- **un nor de puncte gata făcut** — un singur fișier `.laz` sau `.las`, produs de programul care a
  procesat înregistrarea scanerului;
- **o înregistrare brută de la un scaner MANDEYE** — dosarul scris de scaner, pe care serverul îl
  transformă singur în nor de puncte cu **HDMapping**, programul open-source de cartare pentru
  care sunt făcute înregistrările MANDEYE.

Totul începe pe **pagina unei peșteri**, în cardul **Modele topo 3D**.

---

## Încărcarea unui nor de puncte

**Încarcă nor de puncte** deschide un dialog cu două variante: *Un fișier nor de puncte* sau
*Dosarul unei înregistrări de scaner*.

Pentru **un fișier nor de puncte**, trage aici un fișier `.laz` sau `.las` și dă scanării un titlu
(este propus numele fișierului). Dialogul spune care este cel mai mare fișier acceptat de server
și refuză unul mai mare, sau un fișier de alt fel, înainte să trimită ceva. Deasupra butonului, un
scurt rezumat al [spațiului rămas în depozit](#spațiul-rămas-în-depozit) spune dacă fișierul
încape.

Fișierul este păstrat așa cum este. Antetul i se citește imediat; restul rulează pe server, iar
pagina de stare a încărcării arată fiecare etapă pe măsură ce trece prin ea: *Citirea antetului →
Estimare și rărire → Împărțire în dale*.

### Cât de mult din nor se afișează

Un nor de câteva sute de milioane de puncte este mai mult decât poate desena un browser. Înainte
de împărțirea în dale, serverul **estimează** ce ar păstra rărirea și arată un tabel, **Cât de
mult se afișează**: întregul nor, apoi un punct la atâția centimetri, fiecare rând cu punctele
lui, dalele lui și timpul pe care l-ar lua împărțirea în dale. Cel mai fin detaliu care se
încadrează în pragurile instalării este marcat *Sugerat*.

- Un nor sub praguri este împărțit în dale imediat.
- Un nor peste ele **se oprește după estimare** și întreabă: alege un rând, apoi **Împarte în
  dale cu această alegere**. Întregul nor poate fi ales în continuare; recomandarea spune la ce
  să te aștepți.
- O scanare deja împărțită în dale poate fi împărțită din nou cu altă alegere — **Împarte din nou
  în dale cu această alegere** — fără să o încarci din nou.

Rărirea schimbă doar ce se desenează. Fișierul original rămâne așa cum a fost încărcat.

### Cardul scanării

Pagina de stare și cardul **Topografii** al peșterii arată un card **Nor de puncte**: formatul,
câte puncte are, ce poartă fiecare punct (culoare, intensitate sau doar poziții), întinderea în
metri, dacă fișierul numește un sistem de coordonate, programul cu care a fost produs și cât de
mari sunt dalele lui. **Vezi scanarea** deschide [scanarea de sine stătătoare](#vizualizarea-unei-scanări).

## Înregistrări brute de la un scaner MANDEYE

Alege **Dosarul unei înregistrări de scaner** și trage aici dosarul scris de scaner (sau dă clic
ca să-l alegi). Dialogul enumeră ce va trimite și cât de mare este:

- bucățile `lidarNNNN.laz`, fiecare cu jurnalul ei `imuNNNN.csv` alături — **amândouă sunt
  obligatorii**, în perechi;
- opțional, fișierele `.sn` ale senzorilor, un jurnal de satelit (`.gnss` sau `.nmea`) și
  `calibration.json`.

**Pozele camerelor și alte dosare sunt lăsate deoparte** și nu se trimit. Dialogul spune ce nu
este în regulă înainte să se trimită ceva: o bucată fără jurnal IMU, două fișiere cu același nume,
un fișier gol, prea multe fișiere sau mai mult decât limita instalării (implicit 20 GB și 5.000 de
fișiere pe înregistrare). Spune și de cât spațiu are nevoie procesarea pe discul serviciului de
procesare cât rulează — cam de douăzeci de ori cât înregistrarea — iar titlul este luat din
numele dosarului.

Alege un **Profil de odometrie** — setările cu care rulează HDMapping (vezi
[profilurile de procesare](#profiluri-de-procesare)). Profilul ales ultima dată este preselectat,
iar dialogul spune dacă diferă de valorile implicite HDMapping și la câte setări.

### Ce face serverul cu ea

După ce fișierele au sosit, serverul le citește și completează un card **Înregistrare**: bucățile
lidar, senzorii, dacă există o calibrare și un jurnal de satelit, durata, numărul de puncte și
mărimea. Apoi procesarea continuă în etape:

*Calcul odometrie → Exportul norului de puncte → Verificarea exportului*, iar de acolo exact ca
pentru un nor încărcat: estimare, rărire dacă e nevoie, împărțire în dale.

- **Norul exportat** devine fișierul scanării, iar **traiectoria** urmată de scaner este păstrată
  lângă el.
- **Fiecare fișier al înregistrării este păstrat** așa cum a fost încărcat, ca să poată fi
  procesat din nou mai târziu.
- O procesare poate fi **pornită din nou de la un pas ulterior** — de exemplu odometria, cu alt
  profil — și refolosește ce au produs pașii de dinainte.
- O procesare **trece peste o repornire a serverului**: continuă de la pasul la care era, iar pașii
  terminați nu se repetă. Dacă cel oprit în mijlocul unui pas este serviciul de procesare, pasul mai
  este încercat o dată; oprit a doua oară, procesarea se încheie ca **întreruptă** și poate fi pornită
  din nou.
- O procesare poate fi **oprită**: **Oprește**, pe pagina de stare a încărcării, o încheie pe loc pe
  cea care își așteaptă rândul și în câteva secunde pe cea care lucrează. Ce au produs pașii terminați
  se păstrează, iar **Rulează din nou** continuă de acolo; pasul în curs se ia de la început. Cine
  poate porni procesarea o poate și opri, iar cel care a încărcat scanarea este anunțat când a oprit-o
  altcineva.
- Scanările se procesează **pe rând**, sau câte două acolo unde instalarea permite. A doua scanare,
  dacă pasul ei are nevoie de același serviciu de procesare sau de mai mult loc decât îi lasă cealaltă,
  spune pe pagina ei că așteaptă și continuă singură când pasul celeilalte s-a terminat.
- **Pașii procesării**, pe aceeași pagină, arată ce a făcut ultima rulare: fiecare pas, cum a mers,
  cât a durat și versiunea programului. Un pas păstrat dintr-o rulare anterioară spune acest lucru.

Procesarea unei înregistrări brute are nevoie de serviciul HDMapping al instalării, care este
opțional. Acolo unde nu rulează, încărcarea este păstrată și se încheie cu o notă care spune că
procesarea nu este disponibilă aici — doar dacă nu ai ales să
[rulezi odometria pe alt calculator](#odometria-pe-alt-calculator).

## Profiluri de procesare

**Setări → Scanări · Profiluri de procesare** păstrează seturi de setări cu nume, după care
rulează un pas de procesare: odometria HDMapping, apoi estimarea, rărirea și împărțirea în dale
ale unui nor.

- **Trei niveluri.** *Ale mele* (văzute doar de tine), *Grupuri de speologie* (ale unui grup de
  speologie) sau *Toată instalarea*. Crearea și modificarea profilurilor de grup și de instalare cer dreptul
  **scan-profiles** (în interfață, domeniul *Scanări · Profiluri de procesare*); unul personal nu
  cere nimic în afară de un cont.
- **Profilurile incluse** vin cu instalarea — valorile implicite HDMapping, o previzualizare
  rapidă și un profil pentru galerii înguste de peșteră, ale cărui valori urmează încă să fie
  reglate pe înregistrări din peșteri. Nu pot fi modificate; **duplică** unul ca să-l schimbi.
- **Editorul este construit din lista de setări a pasului însuși**, grupate cum le grupează
  HDMapping, cu fiecare valoare implicită afișată și valorile schimbate de tine evidențiate. Pentru
  HDMapping, lista vine din versiunea instalată efectiv, așa că un HDMapping mai nou își aduce
  setările noi cu el.
- **Importă** un fișier de parametri HDMapping (`.toml`) sau un profil salvat ca JSON. Înainte să
  se păstreze ceva, un raport spune, cheie cu cheie, ce a fost preluat, ce era necunoscut și a fost
  lăsat deoparte, ce lipsea și a fost completat cu valorile implicite și ce a fost refuzat pentru
  că era de tip greșit sau în afara limitelor; numește și o diferență de versiune HDMapping.
  **Exportul** scrie profilul înapoi într-un fișier — ca `.toml` propriu HDMapping pentru
  odometrie, ca JSON pentru orice pas.

Profilul folosit la fiecare rulare este scris în evidența acelei rulări, așa că o scanare poate
spune oricând ce setări au produs-o.

### Odometria pe alt calculator

Odometria este pasul greu. Acolo unde instalarea nu are procesorul HDMapping, sau dacă preferi să
o rulezi pe calculatorul tău, bifează **Rulează odometria pe alt calculator** în dialogul de
încărcare. Rularea se oprește atunci înainte de odometrie — *Așteaptă un pas făcut pe alt
calculator* — iar cardul scanării oferă **Descarcă fișierele de intrare**: înregistrarea,
parametrii profilului ales și un README cu comanda de rulat. Rulezi tu HDMapping, apoi trimiți
înapoi fiecare produs cu **Alege fișierul…**; oricum s-ar numi fișierul, este păstrat sub numele
afișat pe card. După ce ultimul a fost primit, procesarea continuă de la export. Doar cine poate
modifica peștera vede panoul; ceilalți văd un singur rând care spune că rularea așteaptă.

**Rafinarea unei scanări terminate.** Programul HDMapping pentru calculator poate îmbunătăți de mână
o sesiune. O scanare terminată oferă **Descarcă sesiunea** celui care poate vedea locația exactă a
peșterii; rafineaz-o, arhivează conținutul dosarului sesiunii și folosește **Trimite sesiunea
rafinată…**. Sosește ca **următoarea versiune** a scanării și este procesată de la export încolo,
așa că versiunea anterioară rămâne cum era.

### Linia centrală, planul și profilul

După verificare, serverul desenează din înregistrare încă două lucruri:

- O **linie centrală**: traiectoria parcursă, simplificată la o linie (un vârf doar acolo unde drumul se
  abate cu mai mult de 0,2 m). **Vezi scanarea** o desenează în galben prin nor, cu un comutator
  **Linia centrală** pentru a o ascunde, iar harta 3D o desenează împreună cu fiecare scanare plasată. Nu
  este scrisă în datele topografice ale peșterii.
- Un **plan** (vedere de sus) și un **profil** desfășurat (înălțimea față de distanța parcursă
  de-a lungul liniei centrale), ca imagini pe cardul scanării. Fiecare pixel are 5 cm; culoarea este după
  înălțimea podelei sau după intensitate, cu o legendă sub imagini. O înregistrare prea scurtă
  pentru o linie primește planul și o notă în loc de profil.

## Vizualizarea unei scanări

**Vezi scanarea** o desenează **de sine stătător**, în metrii ei proprii, nu pe hartă: trage ca
s-o rotești, derulează ca să te apropii, **Toată scanarea** ca s-o încadrezi din nou întreagă.
**Colorare după** oferă culoarea înregistrată, intensitatea sau înălțimea, iar punctele sunt
umbrite astfel încât forma unei galerii se citește și fără culoare. **Măsoară** dă distanța dintre
două puncte pe care dai clic.

Cât de fin este desenată o scanare este o setare a **acestui browser**: **Setări → Avansat → Nori
de puncte → Detaliul punctelor** (redus, normal sau ridicat). Un detaliu mai fin descarcă mai mult
și ține mai mult în memoria grafică; un telefon sau o tabletă pornesc de la redus.

### Topografia în interiorul scanării

Când peștera are o topografie, iar scanarea ei este [plasată pe hartă](#plasarea-unei-scanări-pe-hartă), topografia este
desenată în interiorul scanării. Debifează **Topografie** în bară ca să o ascunzi, alege altă topografie când sunt mai
multe și dă clic pe o stație ca să îi citești numele. Când topografia nu poate fi desenată, bara spune de ce.

### Cât de departe sunt una de alta

**Compară cu topografia**, pentru cine poate modifica peștera, îți spune cât de departe sunt scanarea și topografia una de
alta. Prima dată scanarea este pregătită pentru asta, ceea ce poate dura câteva minute; poți închide și reveni mai târziu.
Un panou de lângă scanare spune apoi:

- **cât din topografie acoperă scanarea**: stațiile cu rocă scanată la cel mult 5 m. Celelalte nu intră în nicio altă
  cifră, pentru că despre ele nu se știe nimic;
- **cât de aproape sunt acele stații de roca scanată**: jumătate dintre ele, nouă din zece și cea mai îndepărtată. Cu mai
  puțin de cinci astfel de stații se dă doar cea mai îndepărtată;
- **câte vize trec prin roca scanată**;
- stațiile cele mai îndepărtate de roca scanată și vizele care trec prin ea. Vizele topografiei sunt colorate după
  distanță, iar un clic pe o stație din listă te duce la ea.

Distanțele sunt **până la cea mai apropiată rocă scanată**, oricare ar fi ea: abaterea adevărată poate fi mai mare, iar o
deplasare de-a lungul unei galerii drepte abia se vede. Stațiile după care a fost plasată scanarea sunt aproape prin
construcție și sunt listate separat, așa că uită-te la celelalte. Când cele mai multe stații se află mult mai sus sau mai
jos decât scanarea, panoul o spune: poate că cele două folosesc feluri diferite de altitudine.

Dacă muți scanarea sau înlocuiești topografia, panoul spune că cifrele sunt vechi, iar culorile dispar; **Compară din nou**
le face din nou. Cine poate doar să vadă scanarea și locul ei citește cifrele, dar nu poate cere altele. O comparație nu
schimbă nimic: nici scanarea, nici topografia.

*…pe acest server nu rulează un proces de prelucrare a scanărilor care să poată face asta* înseamnă că procesul de prelucrare
a scanărilor este oprit sau mai vechi decât această funcție: spune-i celui care se ocupă de instalare.

## Plasarea unei scanări pe hartă

O scanare este utilă și singură, dar în
[vizualizarea 3D](3d-view.md#norii-de-puncte-ai-peșterilor-din-vedere) apare doar după ce este
**plasată**. Rândul scanării pe pagina peșterii spune cum este plasată, iar **Elimină plasarea** o
scoate din nou de pe hartă — rămâne vizibilă de sine stătător. Plasarea sau corectarea unei
scanări nu o împarte niciodată din nou în dale.

Există patru feluri, de la cel mai puțin la cel mai mult de lucru:

1. **Din coordonatele fișierului.** Când antetul unui nor numește un sistem de coordonate,
   scanarea este plasată automat după ce este împărțită în dale — *Plasată din coordonatele
   fișierului*.
2. **Din pozițiile prin satelit ale înregistrării.** O înregistrare brută cu un jurnal `.gnss` și
   fără altă plasare primește o **primă plasare** din pozițiile ei și din traiectorie: unde era și
   încotro era îndreptată, potrivită pe mersul de dinainte ca scanerul să piardă cerul la intrare,
   pentru că traseul propriu al scanerului deviază pe un drum lung. Un jurnal `.nmea` singur nu ajunge, pentru că nu poate fi potrivit cu
   ceasul propriu al scanerului. *Plasată după pozițiile prin satelit ale înregistrării* — un punct
   de pornire pe care punctele de control îl rafinează apoi.
3. **După intrare și azimut.** **Plasează pe hartă** pune punctul zero propriu al scanării într-o
   poziție și la o altitudine — este propusă intrarea principală a peșterii — și o rotește astfel
   încât nordul ei propriu să fie îndreptat pe un azimut pe care îl dai, în grade față de nordul
   geografic. *Plasată manual*.
4. **După puncte de control.** **Plasează după puncte de control** împerechează puncte ale
   scanării cu stații ale **modelului de drumuire curent** al peșterii. Pentru fiecare pereche
   apasă **Alege**, dă clic pe punctul de pe scanare și numește stația pe care se află; adaugă cel
   puțin două perechi. **Potrivește și plasează** găsește poziția și azimutul care se potrivesc
   cel mai bine perechilor și poate **potrivi și o mică înclinare** (de la trei perechi). Apoi
   arată, pentru fiecare pereche, cât de departe de stația ei ajunge punctul scanării — pe
   orizontală, pe verticală și în total — și RMS-ul tuturor. O pereche mai depărtată decât pragul
   instalării (jumătate de metru, dacă nu spune altfel) este semnalată: de obicei a fost
   împerecheată cu stația greșită. *Plasată după puncte de control · RMS …*.

## Pereți dintr-o scanare

O scanare plasată poate fi transformată în **pereți** pentru peșteră: pe pagina de stare a
scanării, **Fă o suprafață…** (sub *Suprafața pereților*, pentru cine poate modifica peștera) îi
cere serverului să refacă din puncte pereții ca o rețea de triunghiuri. În dialog alegi:

- un **profil** al pasului de suprafață — *Surface defaults*, *Quick surface* (mai grosier, ca să
  vezi dacă o scanare merită una completă) sau unul de-al tău. Valorile lui sunt mărimea voxelului
  la care se reduce norul, raza pe care se stabilește încotro e îndreptat fiecare perete, adâncimea
  reconstrucției, partea de fețe cel mai puțin susținute care se taie și numărul de triunghiuri la
  care se reduce rețeaua. Valorile livrate sunt primele valori, încă nereglate pe scanări de
  peșteri.
- **peștera** pentru care se salvează pereții: peștera acestei scanări sau **altă peșteră** pe care
  o poți modifica și a cărei locație exactă o poți vedea.

Pagina de stare urmărește rularea. La final, suprafața se adaugă la
[modelele](surveys-and-models.md) acelei peșteri ca model de pereți `.stl`, așezat acolo unde e
plasată scanarea, iar pagina dă legătura către peșteră. Devine pereții desenați de scena 3D doar
dacă peștera nu are încă niciunul; altfel **Setează ca model curent** din lista peșterii trece la
ea. Rețeaua e o copie: o nouă plasare a scanării mută scanarea, nu pereții deja făcuți din ea.

## Cine ce vede

O scanare este o imagine a interiorului unei peșteri, iar sistemul de referință al scanerului este
al lui propriu: **dalele sunt desenate în metrii proprii ai scanării și nu poartă nicio
poziție**. Așadar:

- Cardul scanării, cifrele ei, scanarea de sine stătătoare și descărcarea norului procesat urmează
  **regulile obișnuite pentru fișierele topografice ale peșterii**.
- **Unde se află scanarea** — plasarea ei, scanarea în scena 3D, traiectoria și linia centrală —
  și **imaginile ei în plan și în profil**, care arată la scară forma galeriei, cer dreptul de a vedea **locația exactă** a peșterii, ca orice altă cale care ar dezvălui poziția unei peșteri
  protejate. La fel **topografia desenată în interiorul scanării** și cifrele unei comparații.
- Un **original care poartă el însuși coordonate reale** — un nor al cărui antet numește un sistem
  de coordonate sau o înregistrare cu jurnal de satelit — cere dreptul de locație exactă și pentru
  descărcare. Cardul spune de ce nu există link de descărcare atunci când este cazul.
- O scanare **nu are link public**: pagina publică pe care o poate avea o încărcare de topografie
  arată desene și modele pe care o scanare nu le produce, așa că nu se oferă niciunul.

Vezi [Protecția locațiilor](../admin/location-protection.md) pentru mecanism.

## Spațiul rămas în depozit

Norii de puncte și înregistrările brute sunt mari, iar o instalare limitează cât se poate stoca:
un total, un total separat pentru scanări dacă îl stabilește și o cotă pe cont. Dialogul de
încărcare, estimarea și cererea de a procesa din nou o scanare arată toate **spațiul rămas** — tot
depozitul, norii de puncte, contul tău — și ce ar adăuga această încărcare sau rulare. Ce nu
încape este refuzat înainte să se trimită sau să pornească ceva, cu cât lipsește și sub ce limită.
Administratorii sunt avertizați pe măsură ce depozitul se umple; vezi
[Spațiu de stocare](../admin/storage.md).

## Încă nu

- Unirea mai multor înregistrări într-o singură scanare.

---

Înrudite: [Topografii, drumuiri și modele 3D](surveys-and-models.md) · [Vizualizarea 3D](3d-view.md) ·
[Contul și setările](account-and-settings.md)
