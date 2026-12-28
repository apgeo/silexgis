# Liste de verificare și apelul de urgență

🇬🇧 [English](../../features/checklists-and-callout.md) · 🇷🇴 **Română**

[← Referință](README.md) · Înrudite: [Ture](trips.md)

---

Două mecanisme legate de siguranță care trăiesc pe o tură. Niciunul nu stă în calea nimănui;
amândouă sunt despre ca o echipă să știe unde se află.

---

# Liste de verificare

**Activitate → Liste de verificare.** Listele pe care le parcurge o echipă înainte de plecare:
autorizație, cheie luată, echipament rezervat, ce verifică efectiv clubul.

O listă, **Înainte de tură**, vine cu orice instalare: administratorul o deține și orice cont
conectat o poate citi. Copiaz-o pentru turele tale sau cere unui administrator să o adapteze
pentru toată lumea — este o listă obișnuită, iar modificările administratorului rămân.

## Scrierea uneia

**Listă nouă**: un titlu, o descriere, **Cine o poate citi** și **Linii**.

Vizibilitate: *Doar eu · Clubul meu · Oricine este autentificat · Toată lumea.*

Ca să dai o listă unei singure persoane sau unui singur grup de speologie, pe nume, și nu unei
audiențe întregi, folosește butonul **lacăt** de pe fișa ei: deschide același dialog de permisiuni pe
care îl are o tură sau o peșteră. Cine o primește o găsește între listele lui; dacă scoți permisiunea,
dispare de acolo. Butonul îl văd proprietarul listei și oricine a primit pe ea dreptul de a administra
permisiunile.

> **Lista implicită publicată de un administrator nu este nimic altceva decât o listă cu o
> audiență largă.** Nu există un concept special de „listă oficială" — o listă pe care o poate
> citi toată lumea este felul în care una este publicată pentru întreaga instalare.

## Atașarea la ture

Un **scop de tură** indică lista pe care o parcurg turele de acel fel. Așa că „fiecare tură de
cartare parcurge lista de cartare" este o singură setare pe scop, nu un pas pe fiecare tură.

La o instalare nouă, scopurile care vin odată cu SilexGIS pornesc cu lista **Înainte de tură**. O
instalare deja folosită își păstrează scopurile așa cum sunt atunci când este actualizată: un
administrator alege lista pentru fiecare scop care trebuie să aibă una.

## Folosirea pe o tură

Pagina turei arată lista ca **rânduri de bifat**, cu un discret *3 din 7* pe listele de ture.

- Bifarea înregistrează **cine a spus asta și când**.
- **Reformularea unui rând ulterior nu pierde ce fusese deja confirmat.**
- Pagina o spune limpede: *„Aceasta este o informare pentru echipă, nu o regulă. Nimic nu este
  refuzat pentru că o linie a rămas nerezolvată, iar gradul de pregătire nu schimbă niciodată cine
  poate citi tura."*

## Ce nu fac niciodată listele de verificare

- **Nimic nu este refuzat vreodată pentru că o listă este neterminată.** Ea îi spune echipei unde
  se află; nu blochează nimic.
- **Nu decide nimic despre cine poate citi planul.**
- **Listele pe care nu ai voie să le citești nu îți sunt numite**, și nu ți se arată nici un
  număr al lor. O tură a cărei listă nu o poți vedea spune *„Această tură nu parcurge nicio
  listă pe care o poți vedea."*

Ștergerea unei liste pierde confirmările făcute de ture pe rândurile ei, iar confirmarea o spune.
Dacă lista este folosită de scopuri de tură, ești întrebat a doua oară: întrebarea spune **câte** sunt
și le numește pe cele pe care le poți vedea. Dacă ești de acord, acele scopuri rămân fără listă.

---

# Apelul de urgență

O tură poate spune **când se așteaptă echipa înapoi** și poate fi anunțată când echipa nu a ieșit.

## Stabilirea unuia

Pe tură: **Stabilește o alarmă**.

- **Ieșire estimată** — când se așteaptă echipa să iasă.
- **Dă alarma la** — ora la care se dă alarma dacă nimeni nu a anunțat. Nu poate fi mai devreme
  decât întoarcerea așteptată.

## Ce se întâmplă când se declanșează

O verificare rulează după un program. Când ora trece fără să se fi spus nimic, **toți cei pe care
îi privește tura și care au voie s-o citească primesc un e-mail**.

Acel e-mail numește tura, data și ora așteptată în UTC — și **niciodată o peșteră**. Cine
declanșează o căutare citește tura, unde răspunsul este deja păstrat sub regulile care decid cine
poate să-l aibă.

Pagina turei arată **Echipa are întârziere**.

## Anularea alarmei

**Echipa a ieșit** — o singură apăsare.

**Oricine este numit pe tură sau a fost invitat poate face asta**, indiferent dacă are drept de
editare, pentru că persoana care știe că echipa a ieșit este cea de pe tură.

Anularea **dezarmează verificarea, nu o șterge**, așa că ce s-a stabilit rămâne pe tură.

## Stări

| Stare | |
|---|---|
| **Neprogramat** | |
| **În supraveghere** | Armat |
| **Întârziere** | Alarma s-a declanșat |
| **Echipa a ieșit** | Anulat |

## Când supraveghetorul însuși s-a oprit

O tură cu alarmă armată arată și **când a rulat ultima oară verificarea**.

> **Tăcerea este vestea bună într-un apel de urgență**, așa că un supraveghetor oprit și o echipă
> aflată în siguranță în subteran arată identic. Pagina înclină spre a-ți spune că nimeni nu s-a
> uitat: *„Alarma este programată, dar verificarea care ar declanșa-o nu a mai rulat de ceva
> vreme — deci nimeni nu a confirmat că echipa este în grafic."*

## Memento-uri și ce le oprește

Aceeași verificare **le amintește oamenilor de pe o tură că se apropie**, o singură dată.

O tură **anulată sau amânată oprește amândouă** — și alarma, și memento-ul — pentru că data
pentru care au fost stabilite nu mai este una pe care merge cineva.

## Ce nu este un apel de urgență

**Trimiterea este cea a cozii obișnuite de e-mail** — încearcă de câteva ori și apoi renunță.

> O alarmă este **un îndemn să te duci să vezi**, nu o garanție că cineva a fost contactat.

Nu construi o procedură de salvare care presupune că e-mailul a ajuns. Construiește una care
presupune că cineva urmărește ceasul, iar e-mailul este un ghiont util.

Notificarea de apel de urgență **nu poate fi oprită** și **nu este niciodată reținută pentru un
rezumat zilnic** — *„o echipă întârziată nu este vestea nimănui dimineața."*

Îți poate ajunge și ca **mesaj text**, dacă instalarea are o poartă SMS: confirmă-ți numărul, apoi
pornește mesajele text pentru *O tură la care particip a întârziat* în
[setările de notificări](notifications.md). Este oprit până atunci. Alarma pleacă prin mesaj text
chiar și acolo unde clubul nu a acceptat să plătească pentru anunțuri. Un titlu de tură lung este
scurtat în el, cu *...* la tăietură; ora la care era așteptată echipa și linkul sunt mereu întregi.

---

Înrudite: [Ture](trips.md) · [Notificări](notifications.md)
