# Căutare de doline: depresiuni închise și posibile intrări

🇬🇧 [English](../../features/sinkhole-search.md) · 🇷🇴 **Română**

[← Referință](README.md) · Înrudite: [Relief](terrain.md) ·
[Analize carstice](karst-analyses.md) · [Potențial speologic](cave-potential.md) ·
[Protecția locațiilor](../admin/location-protection.md)

---

O **căutare de doline** citește elevația unei zone și listează locurile unde terenul se închide în
el însuși. Parcurgi apoi lista, cu harta alături, și spui despre fiecare loc dacă este o dolină.
**Nimic nu se înregistrează până nu accepți.**

Un al doilea fel de căutare caută locuri cu forma unei **intrări de peșteră**. Folosește aceeași
pagină și aceeași listă și are nevoie de o elevație mult mai fină.

Totul se află la **Statistici → Căutare de doline**.

| Vrei să | Ai nevoie de |
|---|---|
| Pornești o căutare sau să citești una | Dreptul de a citi **relieful** și de a vedea conturul exact al zonei |
| Accepți un candidat | Dreptul de a crea obiecte, pe un cont ale cărui adăugiri nu sunt verificate întâi |
| Citești căutarea altcuiva | Să fii administrator cu drepturi depline |

Instalarea trebuie să aibă și programul de analiză a terenului. Unde lipsește, formularul o spune;
[ghidul de instalare](../../../INSTALL.md#terrain-analysis-with-whiteboxtools-optional) arată cum se
configurează.

---

## Pornirea unei căutări

1. Apasă **Căutare nouă** și alege **zona**: orice obiect cu contur, de pildă o zonă carstică.
2. Formularul spune **cât de fin a fost măsurat terenul acolo**. De asta depinde ce se poate găsi.
3. Alege ce să caute, schimbă cifrele dacă vrei și apasă **Pornește**.

Căutarea rulează pe server. Poți părăsi pagina; lista arată când este **Gata**.

Un cont poate avea **3 căutări în așteptare** și poate **păstra 50**. Peste oricare dintre ele,
formularul o spune: așteaptă să se termine una sau șterge una de care nu mai ai nevoie.

| Elevație măsurată la fiecare | Depresiuni închise | Posibile intrări |
|---|---|---|
| 2 m sau mai fin | Da | Da |
| 2–5 m | Da | Nu |
| peste 5 m | Da, cu un avertisment: doar cele mai mari, iar unele nu există | Nu |
| *nespecificat de sursă* | Da | Nu |

O elevație mondială măsurată la fiecare 30 m arată doar doline mult mai largi decât cele obișnuite.
Pagina este făcută pentru elevația dintr-o scanare laser aeriană (LiDAR).

### Cifrele

| Cifra | Ce lasă deoparte |
|---|---|
| **Mărimea celulei** | Nimic de una singură. O celulă mai mică arată locuri mai mici, iar o zonă mare poate fi parcursă uneori doar cu una mai mare |
| **Adâncime minimă** | Adânciturile puțin adânci, dintre care cele mai multe sunt erori ale elevației |
| **Suprafață minimă și maximă** | Locurile prea mici sau prea mari pentru a fi de interes |
| **Rotunjime minimă** | Adânciturile lungi și înguste, ca șanțurile sau o porțiune de vale în spatele unui drum. Un cerc are 1 |
| **Adâncituri: înclinare minimă** (intrări) | Adânciturile line, care sunt doline și nu deschideri |
| **Praguri: înclinare minimă** (intrări) | Versanții |

**Cifrele de pornire sunt numere rotunde alese de această aplicație.** Nu provin dintr-un studiu.
Dacă lista este prea lungă, ridică întâi adâncimea minimă.

---

## Cum le găsește

**Depresiuni închise.** Aplicația ia o copie a elevației și umple fiecare adâncitură până la
nivelul la care apa ar curge peste marginea ei. Unde terenul umplut este mai sus decât cel real
se află o depresiune închisă. Diferența este **adâncimea** ei.

- **O adâncitură într-o altă adâncitură** este listată și ea și spune în care se află. Adâncimea ei
  se măsoară de la propria margine.
- **O adâncitură la marginea elevației** poate fi tăiată. Este marcată, iar adâncimea ei este
  arătată ca *cel puțin*.
- **Într-un teren plat conturul iese puțin prea larg**, cu mai puțin de o celulă. O dolină de 30 m
  găsită cu celule de 1 m poate avea o suprafață cu vreo 4 % prea mare.
- Căutarea citește și puțin teren din jurul zonei, așa că o dolină de pe limita zonei este găsită
  întreagă. Un loc este listat când punctul lui cel mai de jos este în zonă.

**Posibilele intrări** sunt de două feluri: **adâncituri** mici, cu pereți abrupți, și **praguri
abrupte**: pereți scurți, ca buza unui aven sau o treaptă de stâncă. Fiecare primește un **scor** din
100, făcut din trei părți arătate mereu lângă el:

| Partea | Ce spune |
|---|---|
| **adâncime** | Cât de adâncă este adâncitura sau cât de înalt pragul. Maxim la 10 m |
| **înclinare** | Cât de abrupt este terenul lui cel mai abrupt. Nimic la 30°, maxim la 80° |
| **drenaj** | Cât teren se drenează spre el. Nimic la 100 m², maxim la 10.000 m² |

Scorul este media simplă a celor trei. El ordonează lista și nu afirmă nimic mai mult. **Nu a fost verificat pe peșteri cunoscute** și nu
se uită niciodată unde sunt înregistrate peșteri.

---

## Parcurgerea listei

Lista este în stânga, harta în dreapta, iar dedesubt ce se știe despre candidatul ales. Apasă pe un
rând sau pe un contur, sau folosește tastele:

| Tasta | Ce face |
|---|---|
| **↓** sau **J**, **↑** sau **K** | Următorul, precedentul |
| **A** | Acceptă și trece la următorul de hotărât |
| **R** | Respinge și trece mai departe |
| **U** | Nesigur și trece mai departe |
| **N** | Din nou de hotărât. Pentru un candidat acceptat: anulează acceptarea |

Poți ordona lista după adâncime, suprafață sau lungime (și scor, la intrări) și poți arăta doar o
stare. **Imaginea terenului** pune sub contururi una dintre
[imaginile terenului](../admin/terrain-builds.md) ale instalării. O dolină se recunoaște cel mai ușor
pe o umbrire a reliefului.

Se păstrează cel mult 2.000 de candidați pentru o căutare. Când s-au găsit mai mulți, pagina spune
câți. Cifre foarte mici pe un teren frământat pot da prea multe adâncituri una în alta pentru a fi
separate. Căutarea eșuează atunci și o spune: ridică adâncimea minimă sau suprafața minimă ori
folosește o celulă mai mare.

### Acceptarea

Un candidat acceptat devine pe loc un obiect obișnuit:

| Căutare | Obiect | Cu |
|---|---|---|
| Depresiuni închise | O **dolină**, cu conturul găsit | Adâncimea și diametrul ei (al unui cerc de aceeași suprafață) |
| Posibile intrări | Un **punct de explorare** în punctul cel mai de jos | Doar poziția |

Primește **vizibilitatea**, **grupul** și **protecția** alese în panoul de deasupra listei.
Vizibilitatea pornește de la *privat*. De atunci este un obiect ca oricare altul: îl poți redenumi, îi
poți corecta conturul sau îl poți șterge.

**O dolină protejată este acceptată fără adâncime și diametru.** Altfel, cineva care poate citi
dolina, dar nu poate vedea unde este, ar putea face aceeași căutare și ar găsi-o după ele. Dacă le
scrii mai târziu, le vede oricine poate citi obiectul.

### Anularea

**N** pe un candidat acceptat șterge obiectul creat din el, iar candidatul este din nou de hotărât.
**Anulează toate acceptările** face asta pentru toată căutarea. **Odată cu obiectul dispar și
modificările făcute în el între timp și tot ce a fost așezat în interiorul lui.** Obiectele apar și ca un singur lot la
**Geodate → Importuri** și pot fi retrase de acolo.

Ștergerea unei **căutări** șterge lista și păstrează obiectele deja create din ea.

Când **zona însăși este ștearsă**, căutările ei apar cu **Zonă ștearsă** pentru cine le-a cerut și
pentru administratorii cu drepturi depline. Nu mai pot fi deschise, doar șterse.

---

## Ce înseamnă „Înregistrat"

Un candidat este marcat **Înregistrat** când la cel mult 10 m de el este deja înregistrată o dolină
sau o intrare de peșteră și poți vedea poziția exactă a acelui obiect.

**Un candidat fără marcaj poate avea totuși ceva înregistrat acolo.** Dacă acolo se află un obiect pe
care nu îl poți localiza, pagina nu marchează candidatul, nu îl omite și nu schimbă niciun număr. Nici
acceptarea lui nu îți spune asta. Un administrator care le vede pe amândouă va vedea cele două
obiecte alăturate.

---

## Ce nu afirmă o căutare

- **O depresiune închisă nu este mereu o dolină.** Și carierele, iazurile, gropile de fundație sau
  terenul barat de un rambleu de drum sunt închise. Un pârâu care trece pe sub un pod poate arăta la
  fel.
- **Un loc nelistat nu dovedește că terenul este plat.** Poate fi mai puțin adânc decât s-a cerut, mai
  mic decât o celulă sau ascuns sub copaci, unde scanarea nu a ajuns la sol.
- **O intrare de peșteră într-un perete** este adesea invizibilă din aer.
- **Adâncimile sunt la fel de bune ca elevația.** Unde sursa ei declară o eroare, adâncimea minimă
  pornește de la cel puțin dublul acelei erori.

## Cine ce poate vedea

O căutare, lista ei și hotărârile din ea pot fi citite de **membrul care a cerut-o** și de
**administratorii cu drepturi depline**. Doar cel care a cerut-o poate hotărî. Pentru oricine
altcineva căutarea nu există și nimic nu spune că ar exista.

Dacă pierzi dreptul de a citi relieful sau de a vedea conturul exact al zonei, nu mai vezi nici
căutările făcute acolo. Căutările nu se exportă, nu apar într-un link partajat și nu sunt arătate
nimănui fără cont.

---

Înrudite: [Relief](terrain.md) · [Analize carstice](karst-analyses.md) ·
[Potențial speologic](cave-potential.md) · [Protecția locațiilor](../admin/location-protection.md)
