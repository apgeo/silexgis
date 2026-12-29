# Noduri de construire

🇬🇧 [English](../../admin/build-workers.md) · 🇷🇴 **Română**

[← Administrare](README.md) · Înrudite:
[O topografie construită dintr-un depozit git](../features/topodroid-uploads.md#o-topografie-construită-dintr-un-depozit-git-experimental) ·
[Protecția locațiilor](location-protection.md)

---

Când o peșteră este legată de un depozit git, fiecare versiune nouă a topografiei ei este compilată cu
Therion. De obicei o face chiar serverul. Un **nod de construire** este un alt calculator, care o face în
locul lui: preia o compilare, lucrează și trimite înapoi modelele și desenele.

**Serverul nu se conectează niciodată la acel calculator.** Calculatorul se anunță singur, la adresa web
obișnuită a serverului, cu un text secret pe care i-l dai o singură dată: **tokenul** lui. Poate deci să stea acasă la
cineva, în spatele unui router obișnuit, fără să deschizi nimic pentru el.

Se mută doar compilarea. Preluarea depozitului, citirea rezultatelor și transformarea lor în versiuni ale
topografiei rămân pe server, la fel și topografiile trimise de pe telefon cu TopoDroid.

Pagina este la **Administrare → Noduri de construire**, pentru cine are voie să citească setările
instalării.

## Când merită

| Situația ta | Un nod de construire… |
|---|---|
| Serverul este mic și nu are Therion | te lasă să construiești topografii |
| Serverul compilează, dar coada e des lungă sau totul merge greu cât timp compilează | îi ia povara asta |
| Serverul compilează și nu aștepți niciodată | nu îți aduce nimic: lasă nodurile oprite |

Are și un preț. Ai încă un calculator de îngrijit și de adus la zi odată cu serverul, iar calculatorul
acela **primește fișierele topografiei** — citește partea următoare înainte să te hotărăști.

## Ce primește și ce nu primește

| Primește | Nu primește niciodată |
|---|---|
| Întregul depozit, așa cum era la commitul construit: topografia, punctele fixe, desenele, numele topografilor și orice altceva a pus cineva în el | Adresa depozitului sau tokenul cu care se deschide |
| Știe deci **exact unde este peștera** | Nimic din pagina peșterii din SilexGIS: note, documente, fotografii, ture |
| | O construire care nu i-a fost dată sau vestea că așteaptă una pe care nu are voie s-o primească |
| | Un cont: tokenul lui nu deschide nicio pagină și nu dă acces la alte date |

> Ce a primit un calculator nu mai poate fi luat înapoi, iar o descărcare începută merge până la capăt. Dă
> un token doar unui calculator al cărui proprietar are voie să aibă aceste fișiere.

Trei lucruri hotărăsc ce primește un calculator.

**Cine răspunde de el.** Fiecare calculator are alături o persoană din această instalare. Primește o
construire doar dacă persoana aceea ar putea descărca și ea aceleași fișiere. Serverul verifică din nou
înaintea fiecărei descărcări: dacă persoana își pierde dreptul, sau contul ei este blocat ori șters,
calculatorul nu mai primește nimic.

**Peșterile protejate.** Un calculator nu primește construiri ale peșterilor cu [locația
protejată](location-protection.md), nici când persoana care răspunde de el are voie să le vadă. Un
administrator deplin poate porni **Peșteri protejate** pentru un anumit calculator. Fă asta doar pentru un
calculator căruia i-ai încredința și pozițiile.

**Declarația despre configurație.** SilexGIS vine cu o configurație gata făcută pentru acest calculator. Ea
îl ține pe Therion închis cât timp compilează, ca o topografie rău intenționată să nu poată citi tokenul și
nici să ajungă în rețea. Serverul nu poate vedea dacă pe calculator chiar rulează configurația asta, așa că
trebuie să o spună cineva: **Rulează configurația livrată**. Declară asta doar dacă ai pregătit tu
calculatorul sau ai încredere în cine l-a pregătit. Numele tău și data rămân pe pagină. Până atunci,
calculatorul nu primește nimic.

**Fiecare descărcare este înregistrată**, la fiecare peșteră a construirii. Cine poate modifica peștera și
îi vede poziția exactă o citește în **Istoricul** peșterii, ca *Trimis unui nod de construire*, cu numele
calculatorului și al persoanei care răspundea de el: un rând pentru fiecare construire și calculator. În
istoricul de modificări al instalării apare fiecare descărcare în parte.

## Cine ce poate face

| Ca să… | Îți trebuie |
|---|---|
| vezi pagina | **Citire** pe setările instalării |
| emiți un calculator de care răspunzi tu, îl modifici, îi dai un token nou | **Scriere** pe setările instalării |
| oprești **orice** calculator sau îl retragi | **Scriere** pe setările instalării |
| pui pe altcineva să răspundă de un calculator; pornești **Peșteri protejate**; modifici un calculator de care răspunde altcineva sau care poate primi peșteri protejate ori îi dai un token nou | să fii **administrator deplin** |

Mai mulți pot opri un calculator decât îl pot porni la loc. E făcut dinadins așa: cine vede că ceva nu e în
regulă îl poate opri pe loc.

## Cum pregătești unul

### 1. Pornește nodurile de construire

La instalarea SilexGIS sunt oprite, iar pagina o spune sus. Cine se ocupă de server adaugă rândul acesta în
setările lui și îl repornește:

```
SILEXGIS__Pipeline__Workers__Enabled=true
```

Poți pregăti calculatoare pe pagină și înainte de asta. Dacă serverul are compilatorul lui, îl folosește mai
departe pe acela întâi. Ca să fie întrebate întâi calculatoarele, pune și
`SILEXGIS__Pipeline__Workers__Prefer=workers`.

### 2. Pregătește calculatorul

Are nevoie de un Linux din ultimii ani (nucleu 5.13 sau mai nou), de
[Docker](https://docs.docker.com/engine/install/) cu extensia Compose, de git, de vreo 4 GB liberi pe disc
pentru program și de memorie pentru Therion, care poate ajunge la 8 GB la o topografie mare. Trebuie să
poată deschide adresa SilexGIS a clubului tău.

Pune pe el o copie a depozitului SilexGIS, **la aceeași versiune ca serverul** — întreabă-l pe cel care se
ocupă de server care este:

```bash
git clone --recurse-submodules https://github.com/apgeo/silexgis.git
cd silexgis
```

Rulează toate comenzile de mai jos în dosarul acesta.

### 3. Emite calculatorul

Apasă **Emite un nod de construire…** și completează:

| Câmp | |
|---|---|
| **Calculator** | Un nume pe care să-l recunoști. Îl vede oricine poate deschide o construire, așa că nu pune în el nimic personal |
| **Ce poate face** | *Compilare cu Therion*; deocamdată nu există altceva |
| **Cine răspunde de el** | Tu. Doar un administrator deplin poate alege pe altcineva |
| **Rulează configurația livrată** | Lasă-l oprit până la pasul 5, dacă nu e deja pregătit calculatorul |
| **Notă** | Ce știi despre calculator și cine are grijă de el |
| **Peșteri protejate** | Lasă-l oprit dacă nu ai nevoie de el |
| **Pornit la cerere** | Doar pentru un calculator pe care îl pornește ceva când este de lucru |
| **Câte construiri poate ține deodată** | 1 este bine pentru un calculator obișnuit |

Apasă **Emite tokenul**.

### 4. Pune tokenul pe calculator

Tokenul este afișat **o singură dată**. Aceeași fereastră arată comenzile, cu adresa serverului tău deja
scrisă în ele. Copiază-le de acolo; aici le găsești doar ca să știi la ce să te aștepți.

Scrie tokenul în fișierul lui. Pornește comanda, lipește tokenul, apasă Enter, apoi Ctrl+D:

```bash
sudo sh -c 'umask 077 && cat > deploy/worker-token && chown 1654:1654 deploy/worker-token'
```

Scrie setările:

```bash
cat > deploy/.env.worker <<END
SILEXGIS__Worker__Server=https://caves.example.org
SILEXGIS__SurveyCompiler__Mode=service
SILEXGIS__SurveyCompiler__ServiceSecret=$(openssl rand -hex 32)
END
```

Pornește-l. Prima dată durează destul de mult, fiindcă programul se construiește pe loc:

```bash
docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker up -d --build
```

Întreabă-l dacă totul e în regulă:

```bash
docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker exec worker silexgis-worker check
```

Răspunsul este în engleză și se încheie cu *Ready: yes* sau *Ready: no*. Acum spune „no” și de ce: *no
administrator has said that this machine runs the shipped set-up*, adică niciun administrator nu a declarat
încă despre configurație. Acesta e pasul următor. Dacă pierzi tokenul înainte să-l salvezi, apasă **Token
nou…** și reia pasul acesta.

### 5. Declară configurația

Pe pagină, rândul calculatorului spune acum **Se anunță**. Apasă **Modifică…**, pornește **Rulează
configurația livrată** și confirmă. În coloana *De ce nu i se oferă construiri* apare apoi o liniuță: nu mai
stă nimic în cale.

### 6. Încearcă o construire

Deschide o peșteră cu un depozit legat, una fără locație protejată, și apasă **Construiește acum**. Deschide
rândul depozitului și uită-te la pași. Sub **Compilare** scrie **Pe** și numele calculatorului.

Dacă nu scrie, a compilat chiar serverul, pentru că are un compilator și îl folosește întâi (pasul 1). Dacă
pasul apare ca **Refolosită**, nu se schimbase nimic de la ultima construire și nu era nimic de compilat.

## Cum citești pagina

| Stare | Înseamnă |
|---|---|
| **Se anunță** | Calculatorul s-a anunțat în ultimul minut și jumătate |
| **Nu se anunță** | Este stins, nu are rețea sau programul lui s-a oprit |
| **Pornit la cerere** | Tace fiindcă nu este de lucru, și așa trebuie |
| **Oprit** | L-a oprit cineva de aici; nu i se oferă nimic |
| **Retras** | Tokenul lui nu mai funcționează, definitiv. La **Ce poate primi** scrie atunci *Nimic: a fost retras* |

**De ce nu i se oferă construiri** dă fiecare motiv într-o propoziție și spune peste câte construiri s-a
trecut când calculatorul a cerut ultima dată de lucru. O liniuță înseamnă că nimic de pe pagina asta nu stă în
cale; dacă un calculator este sau nu acolo îți spune starea.

**Administrare → Construiri și coadă** arată aceleași calculatoare pe scurt: dacă sunt acolo și câte
construiri țin. Tot acolo scrie câți pași de construire rulează deodată pe acest server și, pe lângă aceștia,
câți pot aștepta noduri de construire sau pot rula pe ele deodată: un pas care așteaptă un calculator nu ține
ocupat nimic pe server.

### Graficele construirilor

Fila **Grafice** a aceleiași pagini desenează cum au mers construirile în 7, 30 sau 90 de zile ori într-un an: cum s-au
încheiat, cât au așteptat și cât au rulat, și cât timp de procesor, câtă memorie și cât spațiu au luat. **Unde a rulat**
restrânge la un singur loc în care rulează pași: acest server, compilatorul lui, serviciul de compilare sau un nod de
construire. **Arată ca tabel** dă aceleași cifre ca text. O construire se numără în ziua în care s-a încheiat.

Graficele numără doar construirile care se mai păstrează: când cele vechi sunt șterse, cifrele lor pleacă odată cu ele, iar
pagina spune până când se vede în urmă. Aceleași grafice pentru un singur depozit sunt pe rândul lui din cardul **Depozite**
al peșterii, la **Construirile în timp**, pentru cine îi poate vedea construirile.

## Ce spune o construire

| Construirea spune | Ce înseamnă și ce ai de făcut |
|---|---|
| *Se așteaptă un nod de construire.* | Compilarea așteaptă să o preia un calculator. Dacă nu e niciunul acolo, SilexGIS renunță după vreun sfert de oră; dacă sunt toate ocupate, așteaptă mai mult, cel mult vreo jumătate de oră. Celelalte construiri merg mai departe între timp. Dacă și serverul poate compila, o face el însuși după jumătate de minut |
| *Un nod de construire preia commitul.* · *Nodul de construire trimite rezultatele.* | O are un calculator |
| *Niciun nod de construire nu a preluat pasul la timp.* | Nu era acolo niciun calculator sau erau toate ocupate. SilexGIS a încercat de trei ori înainte să renunțe. Pornește calculatorul, apoi apasă **Rulează din nou** la acea construire |
| *Nodul de construire care rula pasul nu a mai răspuns.* | Calculatorul s-a oprit sau a rămas fără rețea la mijlocul lucrului, iar reîncercările nu au ajutat. Vezi ce are calculatorul, apoi **Rulează din nou** |
| *Niciun nod de construire al acestei instalări nu are voie să primească acest depozit…* | Peștera este protejată și niciun calculator nu are voie să primească peșteri protejate, sau persoana care răspunde de calculator nu are voie să vadă depozitul |
| *Arhivată, necompilată: niciun nod de construire al acestei instalări nu are voie să primească acest depozit, iar acest server nu are un compilator de topografii.* | Același lucru, aflat înainte de a încerca compilarea. Îndreaptă-l, apoi apasă **Construiește acum** |
| *Arhivată, necompilată: acest server nu are un compilator de topografii.* | Niciun calculator nu **poate** compila, deși serverul se bazează pe ele: programul calculatorului este prea vechi sau nu a declarat încă nimeni că rulează configurația livrată. Pagina spune care dintre ele. Îndreaptă lucrul acela, apoi apasă **Construiește acum** — SilexGIS nu se întoarce singur la acest commit |
| *Nodurile de construire care puteau rula acest pas au fost retrase sau oprite, sau nu îl pot prelua așa cum sunt configurate acum…* | Când a început construirea era un calculator acolo, iar acum niciunul nu mai are voie să preia pasul. Pagina spune de ce, pentru fiecare calculator. Pornește unul, schimbă-i setările sau emite altul, apoi apasă **Rulează din nou** |
| *Nodul de construire nu a putut rula pasul.* | Calculatorul a refuzat sau programul lui a dat greș. În **Jurnalul** pasului scrie ce a spus |

Pe un server care are compilatorul lui, dai rar peste vreuna dintre ele: când niciun calculator nu poate
prelua o construire, o compilează serverul.

## Cum îl ții la zi

**Actualizează întâi serverul, apoi fiecare calculator, la aceeași versiune.** În dosarul `silexgis` de pe
calculator:

```bash
git pull
git submodule update --init --recursive
docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker up -d --build
```

`git pull` aduce versiunea cea mai nouă. Dacă serverul tău rulează una mai veche, ia-o pe aceea.

Între cele două actualizări, calculatorul poate fi prea vechi pentru server. Rândul lui spune atunci *Nu a
spus că poate rula pașii versiunii acestui server* și nu primește nimic până nu îl actualizezi. Ce versiune
rulează se vede în coloana calculatorului.

## Token nou, oprire, retragere

**Token nou…** — când s-ar putea să fi văzut altcineva tokenul sau când l-ai pierdut. Cel vechi nu mai
funcționează de îndată, iar calculatorul nu mai lucrează până nu îl are pe cel nou. Fereastra îți arată cum
să faci: scrii tokenul în fișierul lui, ca la pasul 4, repornești programul și îl întrebi dacă totul e în
regulă. Repornirea este aceasta:

```bash
docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker restart worker
```

Construirea la care lucra este încercată din nou. SilexGIS îți propune și singur un token nou după ce lași un
calculator să primească mai mult ca înainte — peșteri protejate sau ce poate deschide altă persoană —, pentru
că toate acestea le primește și cine are tokenul vechi.

**Oprește** — pentru o vreme. Calculatorului nu i se mai oferă construiri; cea la care lucrează acum
continuă. **Pornește** îl repune la treabă.

**Retrage…** — definitiv. Tokenul nu mai funcționează niciodată, iar construirea la care lucra calculatorul
este încercată din nou. Ca să folosești mai târziu același calculator, emite-l din nou.

**Oprirea refolosirii rezultatelor.** SilexGIS nu compilează de două ori aceleași fișiere: ia rezultatul
dinainte, chiar dacă l-a făcut un nod. Dacă nu mai ai încredere în ce a construit un calculator, bifează la
retragere *Nu mai refolosi nici ce a construit acest calculator*. Dacă îți vine în minte abia mai târziu,
apasă **Oprește refolosirea rezultatelor…** pe rândul calculatorului retras. Construirile de după, care i-ar
fi luat rezultatele, sunt atunci compilate din nou. Versiunile de topografie făcute deja din ele nu sunt
șterse; pe acelea verifică-le tu. Nu poți reveni asupra alegerii.

**Când calculatorul ajunge la altcineva**, retrage-l aici, apoi curăță-l. Prima comandă șterge containerele
programului și orice fișier de topografie rămas pe el; a doua șterge tokenul:

```bash
docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker down -v
sudo rm deploy/worker-token
```

## Ce nu face niciodată un nod de construire

- Nu pornește nimic pe server și nu ajunge în rețeaua lui internă.
- Nu află că așteaptă o construire pe care nu are voie s-o primească.
- Nu păstrează fișierele unei construiri încheiate normal: sunt șterse când se termină. După o pană de
  curent rămân până când programul este pornit din nou.
- Nu publică nimic. Ce trimite înapoi trece prin aceleași verificări ca o compilare făcută pe server.

Topografiile mai mari ca de obicei, calculatoarele pornite doar când este de lucru, un calculator fără
Docker și toate setările sunt în [INSTALL.md](../../../INSTALL.md#build-workers-on-other-machines-optional)
(în engleză).

---

[← Administrare](README.md) · [Noduri de randare](render-nodes.md) · [Protecția locațiilor](location-protection.md)
