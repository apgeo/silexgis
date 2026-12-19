# Șabloane de pipeline

🇬🇧 [English](../../features/pipeline-templates.md) · 🇷🇴 **Română**

[← Referință](README.md) · Înrudite:
[Fișierul de pipeline al unui depozit legat](pipeline-file.md) ·
[O topografie construită dintr-un depozit git](topodroid-uploads.md#o-topografie-construită-dintr-un-depozit-git-experimental) ·
[Verificarea fișierului de pipeline în propriul CI](pipeline-file-ci.md)

---

Un șablon spune ce construiește un depozit legat: un mic formular de **intrări** (configurația Therion, scara,
rezultatele…) și **setările** pe care acele intrări le completează. Setările unui depozit, sau fișierul lui
`silexgis.pipeline.yaml`, numesc un șablon și dau valori intrărilor lui; tot restul vine din șablon.

Există două feluri, unul lângă altul:

- Șabloanele **livrate**, numite `silexgis/<nume>@<versiune>` — `silexgis/default@1` este cel din această
  versiune. Fac parte din SilexGIS, sunt aceleași pe orice instalare și nu se schimbă niciodată: o versiune
  nouă a aplicației adaugă în schimb o versiune nouă a șablonului.
- **Cele ale instalării tale**, numite `local/<nume>@<versiune>`. Se fac în pagina *Șabloane de pipeline* și
  există doar pe instalarea unde au fost făcute (vezi
  [Un șablon `local/…` leagă un fișier de instalarea lui](pipeline-file.md#șabloanele-instalării-tale-local)).

---

## Unde o găsești

**Setări → Șabloane de pipeline.** Orice cont autentificat poate deschide pagina și poate citi orice șablon
publicat sau retras: un șablon ține un formular și un schelet de setări, niciodată o topografie. Unde instalarea
nu construiește depozite, pagina spune asta și nu arată nimic.

> Oricine este autentificat poate citi un șablon — nu pune în el numele vreunei peșteri, numele vreunei persoane
> sau o cale privată.

Ecranul de editare repetă rândul acesta. Nimic nu verifică asta în locul tău: un titlu, o descriere, o cale
implicită sau exemplul sunt citite de orice cont exact cum au fost scrise.

## Citirea unui șablon

Tabelul arată fiecare versiune: titlul, referința (`local/survey-plan@2`), starea (**Ciornă**, **Publicat**,
**Retras**) și **Livrat** pentru cele ale SilexGIS. **Deschide** arată:

- formularul pe care îl dau intrările lui, completat cu exemplul șablonului, doar pentru citire;
- **Setările pe care le dă**, ca JSON, cu `{"$input": "nume"}` acolo unde merge valoarea unei intrări;
- **Descarcă** — șablonul ca fișier `.json`. Acesta este fișierul pe care verificatorul îl citește cu
  `--templates` (vezi [Verificarea fișierului de pipeline în propriul CI](pipeline-file-ci.md)).

## Facerea și schimbarea șabloanelor

Butoanele apar doar conturilor care au primit drepturi asupra șabloanelor (implicit, grupul Administratori; un
administrator le poate acorda și altora prin regulile unui grup de permisiuni pentru *Șabloane de pipeline*).

| Acțiune | Drept | Ce face |
|---|---|---|
| **Copiază** | Creare | Face `local/<un nume ales de tine>@1`, o ciornă, din orice versiune publicată sau livrată. Copia ține minte de unde vine. |
| **Versiune nouă** | Modificare | Face următoarea versiune a unui nume ca ciornă, copiată din cea mai nouă versiune a lui. Un nume are cel mult o ciornă odată. |
| **Editează** (o ciornă) | Modificare | Titlul, descrierea și trei casete JSON: **Intrări** (o JSON Schema din care este desenat formularul), **Setări**, **Exemplu**. Formularul se vede pe măsură ce scrii. |
| **Încearcă** | Modificare | Rezolvă setările unui depozit cu ciorna, cu intrările pe care le scrii, și arată ținta pe care ar construi-o. Nu se salvează nimic. |
| **Publică** | Modificare | Oferă ciorna depozitelor. **O versiune publicată nu se mai schimbă și nu se mai șterge niciodată.** |
| **Retrage** / **Readu** | Modificare | O versiune retrasă construiește în continuare unde este folosită și nu mai este oferită altor depozite. |
| **Șterge** | Ștergere | Doar o ciornă. |

O ciornă este verificată la fiecare salvare și este salvată doar când verificarea nu găsește nimic: intrările
sunt un formular pe care SilexGIS îl poate desena (text, număr întreg, număr, da/nu, o alegere dintre mai multe —
fiecare cu un titlu), fiecare valoare implicită se potrivește intrării ei, fiecare `$input` numește o intrare
declarată, exemplul se potrivește formularului, iar setările completate cu exemplul — și din nou doar cu
intrările lui obligatorii — sunt setări pe care o construire le acceptă. Așa că publicarea nu eșuează niciodată
din cauza a ceea ce ține ciorna; îi schimbă doar starea.

O instalare are cel mult 200 de nume de șabloane; un șablon are cel mult 64 KB și cel mult 32 de intrări.

### Folosit de

Conturile care pot schimba șabloane văd și **Folosit de**: câte depozite își iau setările din acea versiune.
Numărul socotește doar depozitele pe care **tu** le-ai putea deschide. Când îl mai folosesc și altele pe care
nu le vezi, coloana o spune — „2 și altele" — fără să spună câte sau care.

Un depozit *folosește* un șablon doar când își ia țintele din el. Un fișier care numește un șablon și își dă
propriile `targets` nu ia nimic din el și nu este socotit.

## Ce arată un depozit despre șablonul lui

Pe cardul **Depozite** al peșterii, un depozit construit dintr-un șablon poate avea o etichetă:

- **Șablon mai nou** — este publicată o versiune mai nouă a acelui nume. Nimic nu mută singur un depozit pe ea:
  deschide-i setările ca să treci la ea, cu intrările păstrate acolo unde numele lor se potrivesc.
- **Șablon retras** — construiește în continuare; nu mai este oferit altor depozite.
- **Șablon lipsă** — șablonul nu există pe această instalare; construirile eșuează până când setările numesc un
  șablon care există.

---

[← Referință](README.md) · [Fișierul de pipeline](pipeline-file.md) ·
[Verificarea fișierului de pipeline în propriul CI](pipeline-file-ci.md)
