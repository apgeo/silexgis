# Scurgerea apei și bazinele de suprafață

🇬🇧 [English](../../features/water-flow.md) · 🇷🇴 **Română**

[← Referință](README.md) · Înrudite: [Relief](terrain.md) ·
[Fenomene de suprafață](surface-features.md) · [Analize carstice](karst-analyses.md) ·
[Protecția locațiilor](../admin/location-protection.md)

---

Pe unde ar curge apa de ploaie rămasă la suprafață? Aplicația poate calcula asta pentru o zonă doar
din forma reliefului și apoi poate desena, deasupra oricărui punct al ei, terenul a cărui apă
ajunge acolo: **bazinul lui de suprafață**.

> **Doar apa de suprafață.** În carst, apa care se pierde trece adesea pe sub o culme și iese în
> altă vale. Bazinul unei peșteri sau al unui izvor poate fi cu totul altul decât cel desenat aici
> și numai trasarea îl arată. Aplicația nu știe nimic nici despre sol, rocă, vegetație sau câtă
> ploaie cade.

Tot ce este pe această pagină cere dreptul de a **citi relieful**. Instalarea are nevoie și de date
de altitudine pregătite și de programul de analiză a reliefului WhiteboxTools; dacă lipsește unul
dintre ele, pagina spune care. Configurarea lor este treaba unui administrator: vezi
[Generarea reliefului](../admin/terrain-builds.md) și ghidul de instalare.

---

## Cum se cere o rulare

**Statistici → Scurgerea apei → Rulare nouă.**

| Câmp | |
|---|---|
| **Zonă** | Un contur pe care îl poți localiza exact, de exemplu o zonă carstică sau o zonă de lucru. Scrie o parte din nume |
| **Mărimea celulei** | Latura unui pătrat al grilei, între 1 și 1.000 m |
| **Teren în jurul zonei** | Cât de departe dincolo de contur se calculează, cel mult 20 km; 1 km dacă nu schimbi |
| **Depresiuni închise** | Se păstrează sau se umplu. Vezi mai jos |
| **Umple depresiunile nu mai adânci de** | Doar când se păstrează depresiunile. 0 le păstrează pe toate |

Rularea își așteaptă rândul după celelalte lucrări de relief și apare în listă cu starea ei. O
rulare acoperă cel mult 4 milioane de celule, cu tot cu terenul din jur, și cel mult un grad de la
sud la nord. Una mai mare este refuzată imediat.

Un cont poate avea **3 rulări în așteptare** și poate **păstra 50**. Peste oricare dintre ele,
formularul o spune: așteaptă să se termine una sau șterge una de care nu mai ai nevoie.

**Alegerea celulei.** O celulă mai fină decât datele de altitudine nu adaugă nimic: forma dintre
două altitudini măsurate este doar ghicită. Lista avertizează când este așa.

**Alegerea terenului din jur.** Apa intră și din afara conturului. Dacă zona nu ajunge la cumpăna
apelor, un râu care intră în ea este desenat prea mic. Lista spune ce parte din zonă primește apă
de dincolo de terenul calculat: pentru acea parte, orice cifră este **cea mai mică posibilă**.
Rulează din nou cu mai mult teren în jur ca să o micșorezi.

### Depresiuni închise: păstrate sau umplute

Programele care urmăresc apa umplu de obicei mai întâi toate depresiunile închise, ca toată apa să
ajungă la marginea hărții. În carst, asta șterge tocmai ce contează: o dolină *este* un loc pe unde
apa coboară. De aceea aplicația **păstrează** depresiunile dacă nu ceri altceva, iar apa care intră
într-una se oprește acolo.

- **Umple depresiunile nu mai adânci de … m** este calea de mijloc. Modelele de altitudine sunt
  pline de gropi false, puțin adânci; un metru sau doi le elimină și lasă dolinele.
- **Se umplu** dă drenajul ca și cum fiecare depresiune s-ar revărsa. Folosește-l pe teren fără
  carst sau ca să vezi pe unde s-ar revărsa o dolină inundată.

Fiecare rulare și fiecare bazin spun cu care dintre cele trei au fost făcute.

---

## Cele patru imagini

În panoul de straturi al hărții, la **Scurgerea apei**, fiecare rulare încheiată oferă câte o
imagine o dată. Imaginile sunt desenate doar în interiorul conturului zonei. **Arată pe hartă**,
din lista de rulări, te duce acolo cu terenul drenat activat.

| Imagine | Ce arată | Cum se citește |
|---|---|---|
| **Teren drenat** | Cât teren se drenează prin fiecare celulă | Liniile închise la culoare sunt cele pe unde se adună apa. Scara este logaritmică: fiecare treaptă de culoare este de câteva ori mai mare decât cea dinainte |
| **Indice de umezeală** | ln(*a* / tan *β*): terenul drenat, față de cât de înclinată este celula | Mare acolo unde vine multă apă și pleacă puțină. Terenul orizontal nu are valoare, pentru că panta lui este zero |
| **Curbură în plan** | Cum se curbează liniile de nivel, pe metru | **Sub zero** se curbează spre interior și apa se adună (văi). **Peste zero** se curbează spre exterior și apa se împrăștie (culmi) |
| **Curbură în profil** | Cum se schimbă panta coborând pe ea, pe metru | **Sub zero** se domolește (concavă). **Peste zero** se accentuează (convexă) |

Unele programe folosesc semnele invers pentru curbură. Legenda de sub fiecare imagine spune cum
sunt ele aici.

Culorile se opresc la valorile scrise în legendă. O celulă aflată dincolo de ele ia ultima culoare,
pentru ca vreo câteva celule extreme să nu decoloreze restul.

Apa pleacă din fiecare celulă spre singurul vecin aflat pe panta cea mai mare. Pe o pantă uniformă
asta desenează linii paralele, iar pe un fund larg și plat liniile nu înseamnă nimic în sine.

---

## Bazinul de deasupra unui loc

După ce o rulare acoperă un loc, îl poți întreba în două feluri:

- **Clic dreapta pe hartă** (apăsare lungă pe telefon), apoi **Bazinul de deasupra acestui punct**.
- În pagina unei **doline** sau a unui punct de circulație a apei marcat ca **ponor**, apasă
  **Arată bazinul**.

Se folosește cea mai nouă rulare pe care o poți citi și care acoperă locul. Conturul este desenat pe
hartă, iar un card spune:

- **cât de mare este**;
- **de unde a fost luat.** Un clic nimerește rar exact pe linia pe care curge apa, așa că locul este
  mutat în celula cu cel mai mult teren drenat aflată la cel mult două celule, iar cardul spune cât
  de departe. Pentru o dolină desenată ca un contur, este celula din interior spre care se drenează
  cel mai mult teren;
- **dacă apa se oprește acolo**, într-o depresiune închisă, sau curge mai departe. Unde
  terenul calculat se termină chiar în acel loc, cardul spune asta, pentru că nu se știe încotro merge
  apa mai departe;
- **dacă ajunge la marginea terenului calculat.** Mărimea este dată atunci ca *cel puțin*, pentru că
  dincolo poate mai fi teren;
- din ce rulare provine și ce a făcut acea rulare cu depresiunile.

Dacă nicio rulare nu acoperă locul, cardul o spune și trimite la pagina Scurgerea apei.

**Păstrarea lui.** Nu se salvează nimic dacă nu apeși **Salvează ca obiect**, care deschide
formularul obișnuit pentru un obiect nou, cu conturul deja în el. Cere dreptul obișnuit de a crea
obiecte, iar obiectul este al tău: îl numești, îl descrii și îl partajezi cum vrei.

---

## Cine ce vede

- O rulare este citită de conturile care pot **citi relieful** și pot **localiza exact zona** ei.
  Pentru oricine altcineva nu există. O rulare în așteptare sau eșuată este arătată doar celui care
  a cerut-o și administratorilor deplini.
- Programului de analiză i se dau doar altitudini: nicio peșteră, niciun obiect, nicio poziție.
- **Conturul unui bazin duce la locul pentru care a fost desenat.** De aceea, pentru un obiect pe
  care nu îl poți localiza exact, răspunsul este același ca pentru unul care nu există. Când poziția
  obiectului este protejată și tu îl poți localiza, cardul te avertizează, iar un contur salvat
  pornește cu propria poziție protejată și cu o descriere fără mărimea lui, care ar arăta spre acel loc.
  Lasă-l așa.
- Rulările, imaginile și bazinele sunt pentru conturi autentificate. Nu sunt exportate niciodată și
  nu apar niciodată pe un link partajat. Un bazin salvat ca obiect este un obiect ca oricare altul
  și urmează regulile lui.
- Cine a cerut o rulare o poate șterge; la fel și un administrator deplin.

---

## Când ceva nu este în regulă

| Ce vezi | De ce | Ce faci |
|---|---|---|
| **Relief mai vechi** | Datele de altitudine au fost înlocuite de la rulare încoace | Rulează din nou |
| **Zonă ștearsă** | Zona a fost ștearsă. Rularea o mai văd doar cine a cerut-o și administratorii deplini | Șterge rularea |
| **Fișiere lipsă** | Instalarea a fost restaurată dintr-o copie de siguranță, care nu cuprinde aceste imagini | Șterge rularea și cere-o din nou |
| *Instalarea nu are date de altitudine pentru acea zonă* | Datele pregătite nu ajung până acolo | Un administrator le poate genera |
| *A durat mai mult decât permite această instalare* | Prea multe celule pentru acest server | Folosește o celulă mai mare |
| Linii lungi, drepte și paralele | O pantă uniformă sau un fund plat | Nu este nimic greșit; nu le citi ca pâraie |
| Un râu se oprește la un drum sau la un pod | În datele de altitudine drumul este un baraj | Umple depresiunile mici sau pe toate |

Înrudite: [Relief](terrain.md) · [Fenomene de suprafață](surface-features.md) ·
[Potențial speologic](cave-potential.md) · [Analize carstice](karst-analyses.md)
