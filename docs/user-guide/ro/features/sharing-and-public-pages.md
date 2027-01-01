# Partajare, coduri QR și pagini publice

🇬🇧 [English](../../features/sharing-and-public-pages.md) · 🇷🇴 **Română**

[← Referință](README.md) · Flux:
[Partajarea muncii tale](../workflows/share-your-work.md)

---

Fiecare suprafață la care poate ajunge un vizitator **fără cont**. Sunt nouă, și aceasta este
lista completă.

| Suprafață | Ce primește un vizitator |
|---|---|
| **Un link de partajare** | O înregistrare (opțional cu ce conține) |
| **O vedere partajată** | O configurație de hartă salvată |
| **Un album partajat** | Un album de fotografii, ca randări |
| **Galeria publică** | Fotografiile îngrijite ale instalării |
| **Un cod QR tipărit** | Confirmarea că acel cod este înregistrat. Nimic altceva |
| **Pagina de dezabonare** | Deschisă dintr-un client de poștă |
| **O tură publicată** | O echipă urmărită în peșteră, desenată pe topografia peșterii — și celelalte echipe ale acelei peșteri urmărite acum, și turele ei încheiate și publicate. Vezi [Urmărirea în direct și turele publicate](live-tracking.md) |
| **Linkul public al unei încărcări de topografie** | Pagina unei încărcări: progresul, rezultatele și jurnalul compilatorului. Vezi [Linkul public](topodroid-uploads.md#linkul-public) |
| **O partajare publică a unui depozit legat** | Un titlu, un text și până la douăzeci dintre desenele și modelele publicate ale depozitului, de descărcat. Vezi [Partajările publice](#partajările-publice-ale-unui-depozit-legat) |

O instalare care nu publică nimic îi arată unui vizitator **pagina de autentificare** și nimic
altceva.

---

## Linkuri de partajare

Pe o peșteră sau pe un obiect: **Partajează → Creează link**. O vedere salvată are un link
propriu — vezi [Vederi partajate](#vederi-partajate).

| Alegere | |
|---|---|
| **Acces** | *Public* sau *Necesită autentificare* |
| **Include înregistrările conținute** | Dacă vine și subarborele |

**Jetonul este afișat o singură dată.** *„Copiază-l acum — linkul este afișat o singură
dată."* Dacă îl pierzi, revocă-l și generează altul.

Linkurile existente își listează data **creării** și **starea** (*Activ* / *Revocat*).
**Revocarea** omoară unul imediat, iar etichetele deja distribuite încetează să funcționeze.

O înregistrare partajată se randează ca o **vedere doar-citire**, cu înregistrările incluse
listate. Un link care cere autentificare îi spune vizitatorului anonim să **se autentifice**, în
loc să nu-i arate nimic.

**Un link public arată doar ce poate vedea cel care l-a făcut.** Ca să faci unul îți trebuie dreptul
de a vedea înregistrarea, pe lângă dreptul de a o partaja. O înregistrare conținută pe care autorul
linkului nu o poate vedea este lăsată deoparte, iar asta se verifică la fiecare deschidere: dacă
refuzi cuiva o peșteră, linkurile lui către zona din jur nu o mai arată, iar un link făcut de el
chiar către peșteră nu mai funcționează. Linkurile făcute de alții merg mai departe.

> **O partajare nu dezvăluie niciodată o locație protejată.** Partajarea nu este o cale de
> ocolire a [protecției locațiilor](../admin/location-protection.md) și a fost proiectată ca să
> nu poată deveni una.

---

## Vederi partajate

**Link de partajare** al unei vederi salvate dă vederea cuiva fără cont: linkul ei de copiat și
același link ca cod QR. Se deosebește de un link de partajare în două privințe:

- **Nu este afișat o singură dată.** O vedere își păstrează linkul, arătat din nou de fiecare
  dată când apeși **Link de partajare**.
- **Se încheie când vederea este ștearsă.** Nu există un control separat pentru retragerea lui.

Ce vede vizitatorul este strict mărginit: doar înregistrări care sunt Public prin ele însele, doar
în zona proprie a vederii, **nimic dintr-o peșteră sau un obiect protejat** — nici măcar o
poziție aproximativă — și nicio peșteră sau obiect pentru o vedere restrânsă de un filtru. Lista
completă este la [Vederi salvate](saved-views-and-windows.md#vederi-salvate).

---

## Galeria publică și albumele partajate

**Galeria publică** (`/gallery/public`) este vitrina îngrijită a instalării. O fotografie apare
acolo pentru că cineva a bifat **Arată în galeria publică** pe ea — o decizie *separată* de cine
poate citi fotografia în interiorul aplicației.

**Un album partajat** este un singur album dat printr-un link propriu, tot afișat o singură dată.

Amândouă arată **doar randări** — niciodată fișierul original, niciodată metadatele lui de aparat.
O imagine care poate arăta o peșteră cu [localizarea protejată](../admin/location-protection.md) — de
exemplu, un plan publicat de un depozit legat — este lăsată deoparte din amândouă și de pe pagina unei ture publicate.

Dacă nu s-a publicat nimic: *„Nu s-a publicat încă nimic."*

---

## Coduri QR tipărite

Pentru cluburile care prind etichete pe pereții peșterilor.

### Publicarea

Din pagina unei peșteri: **Coduri tipărite**.

| | |
|---|---|
| **Codurile răspund oricui** | Publicat |
| **Codurile nu răspund nimănui** | Nepublicat sau retras |

**Publică** / **Oprește publicarea**, cu date înregistrate pentru fiecare. Retragerea înseamnă
*„Etichetele aflate deja pe teren nu vor mai răspunde nimic."*

O peșteră care nu poartă un cod propriu o spune — **locurile dinăuntrul ei poartă codurile lor**,
iar fiecare se rezolvă prin decizia peșterii. Deschide un loc ca să-i vezi pătratul.

### Ce arată de fapt o scanare

> *„Codul scanat este înregistrat la {instalare} și atât spune această
> pagină: nicio peșteră, niciun loc și nicio poziție. **Un cont nu schimbă nimic aici — răspunsul
> este același pentru toată lumea.**"*

Dacă codul nu este înregistrat sau peștera nu este publicată: *„Acest cod nu este înregistrat
aici sau peștera căreia îi aparține nu este publicată."*

Acesta este întregul design. Confirmă că o etichetă este autentică și cunoscută, fără să fie un
serviciu de căutare pentru locațiile peșterilor.

### Coduri care nu pot fi tipărite

Unele coduri conțin caractere pe care o adresă trebuie să le codifice, iar scanerele de telefon
citesc adresa exact cum este scrisă, fără s-o decodifice. Aplicația detectează asta și **spune că
acel cod nu poate fi tipărit ca etichetă**, în loc să te lase să prinzi unul stricat pe o stâncă.

### Adresa

**Copiază adresa** îți dă URL-ul pe care ar trebui să-l codifice eticheta. Este o rută de cale, nu
un fragment — deliberat, pentru că scanerele aruncă orice se află după un `#`.

---

## Ture publicate

O tură urmărită poate fi publicată cu un **link de urmărire** și lipită în site-ul unui club ca
vizualizare pe care o pot comanda legăturile din articol. Este singura suprafață publică ce
**numește oameni** — implicit cu numele reale, dacă instalarea nu oprește asta sau o etichetă nu
înlocuiește numele cuiva — și singura care se actualizează singură cât timp o echipă este în
peșteră. O peșteră cu coordonate protejate nu poate fi publicată deloc. Totul despre ea se află
în [Urmărirea în direct și turele publicate](live-tracking.md) — inclusiv pagina pe care un
administrator deplin vede [toate linkurile date de
instalare](live-tracking.md#tot-ce-este-publicat-pentru-administratorii-deplini), înlocuiește
unul sau le retrage.

---

## Partajările publice ale unui depozit legat

Un depozit legat de o peșteră își poate da desenele și modelele publicate — niciodată exporturile de
date — oricui are o adresă: `…/p/builds/…`, o pagină cu un titlu, un text și până la douăzeci de
fișiere, fiecare cu **Descarcă**, fie mereu cel mai nou publicat, fie o versiune care rămâne aceeași; un model 3D poate
fi privit chiar pe pagină. Există doar unde operatorul instalării a
pornit partajarea publică, iar o partajare se deschide doar după ce un administrator deplin s-a uitat
la fișierele ei. **Tot ce desenează un depozit devine public**, inclusiv orice altă peșteră pe care o
conține proiectul lui Therion — SilexGIS verifică peșterile de care este legat depozitul, nu ce arată
desenele. Fișierele unei peșteri cu poziția protejată se partajează doar când o persoană care are voie confirmă acea
peșteră pe nume. Totul este în [Partajarea publică](repository-data-and-sharing.md#partajarea-publică), iar
partea administratorilor deplini în
[Adrese externe și partajări publice](../admin/outside-addresses-and-public-shares.md#partajări-publice).

---

## Ce nu este niciodată public

- **Un raport de tură.** Nu există adresă publică pentru unul; se descarcă de cineva autentificat
  care poate citi tura.
- **O locație protejată exactă**, prin oricare dintre cele de mai sus.
- **Celelalte capete ale unei legături** pe care nu ai voie să le vezi.
- **Numele unei peșteri într-un e-mail de notificare.**

---

Flux: [Partajarea muncii tale](../workflows/share-your-work.md) ·
Înrudite: [Protecția locațiilor](../admin/location-protection.md) ·
[Permisiuni](../admin/permissions.md)
