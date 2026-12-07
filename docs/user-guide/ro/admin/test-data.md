# Date de test

🇬🇧 [English](../../admin/test-data.md) · 🇷🇴 **Română**

[← Administrare](README.md) · Instalare: [INSTALL.md — Generating test data](../../../INSTALL.md#generating-test-data)

---

**Administrare → Date de test** umple instalarea cu date inventate, dar realiste — și le șterge la
loc. Pagina e pentru încercarea aplicației, prezentarea ei și testarea ei cu volumul și varietatea
unui registru adevărat, fără peșterile, oamenii sau coordonatele reale ale cuiva. O văd doar
**administratorii deplini**, și doar cât timp instalarea o oferă și comutatorul din pagina de setări
(fila *Date de test*) e pornit.

## Ce scrie o rulare

O rulare inventează un registru întreg, în ordinea aceasta:

- **Locuri** — masive carstice reale (din România sau, pentru o rulare în engleză, din Marea
  Britanie), cu peșteri, intrări și zone carstice inventate în ele. Acolo unde instalarea are o
  construcție de teren peste un masiv, intrările stau pe terenul real și fiecare galerie rămâne sub
  el; în rest, terenul este o suprafață inventată. Câteva peșteri sunt protejate, unele sunt
  vizibile doar unui club.
- **Oameni** — cluburi și organizații, speologii din evidențele lor și conturi pentru unii dintre
  ei, câte unul din fiecare fel. Adresele de e-mail și numerele de telefon sunt rezervate și nu
  ajung la nimeni.
- **Subteran** — o topografie crescută pentru fiecare peșteră, citită exact ca o topografie
  încărcată; lungimea, adâncimea și restul măsurilor peșterii sunt ale acelei topografii.
- **Activitate** — treizeci de ani de ture, tabere de vară, ședințe și antrenamente de club,
  legături între ele, vederi de hartă și filtre salvate.
- **Documente și media** — fotografii (desenate, niciodată reale) așezate pe hartă după datele
  aparatului, note, articole, autorizații, rapoarte de tură, un dulap al clubului, albume de tabără.
- **Date geografice și dispozitive** — fișiere GPS de toate felurile, unul dintre ele așteptând
  verificarea; hărți geologice ale masivelor și planșe care așteaptă să fie așezate; planuri de
  peșteri; importuri începute și neterminate; topografii din TopoDroid și nori de puncte încărcați
  pentru procesare; ture înregistrate pe telefon; exportul datelor unui cont.

Fiecare obiect poartă eticheta **testgenerated**, iar fiecare descriere se încheie cu un rând care
spune că sunt date de test. Același profil și aceeași sămânță dau mereu aceleași date pe aceeași
instalare (terenul, când există, face parte din ce hotărăște unde stau peșterile).

**Limba.** O rulare scrie în română sau în engleză: numele peșterilor, locurilor, oamenilor și
cluburilor, fiecare text și fiecare etichetă. Rulările în engleză folosesc carstul britanic
(Yorkshire Dales, Mendip, Țara Galilor de Sud și altele), dacă profilul nu numește alte regiuni;
orice limbă poate fi așezată în orice regiune. Puținele rânduri făcute anume incomode (nume foarte
lungi, toate diacriticele) rămân în română în ambele limbi.

## Pornirea unei rulări

1. Alege un profil — **Mic** (25 de peșteri, un minut sau două), **Implicit** (500) sau **Mare**
   (5.000) — și o limbă, apoi schimbă câmpurile arătate sau tot profilul, ca text, sub ele.
2. Ca să te poți autentifica mai târziu în conturile generate, dă-le o parolă; se păstrează doar
   amprenta ei.
3. Apasă **Generează**. Dacă instalarea are deja peșteri, ture sau documente pe care nicio rulare nu
   le-a creat, ești întrebat întâi: datele generate vor sta lângă ele.

Rândul rulării arată cât a înaintat și ce face acum. Deschis, îi arată notele — ce a lăsat deoparte
și de ce, de exemplu niciun teren acolo unde instalarea nu poate construi — și, tabel cu tabel, câte
rânduri a scris și ce coloane a lăsat goale.

## Ștergerea unei rulări

**Șterge** elimină tot ce a scris rularea, fișierele ei stocate și ce a făcut din ele procesarea în
fundal. Datele pe care rularea nu le-a creat nu sunt atinse niciodată, iar un obiect generat pe care
cineva l-a folosit între timp — o peșteră cu un fișier al cuiva atașat, un cont care s-a autentificat
și a creat ceva — rămâne, cu o notă care spune câte.
