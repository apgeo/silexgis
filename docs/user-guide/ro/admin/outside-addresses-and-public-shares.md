# Adrese externe și partajări publice

🇬🇧 [English](../../admin/outside-addresses-and-public-shares.md) · 🇷🇴 **Română**

[← Administrare](README.md) · Înrudite:
[Datele topografiei, alte sisteme și partajările publice ale unui depozit legat](../features/repository-data-and-sharing.md) ·
[Protecția locațiilor](location-protection.md)

---

Un depozit legat de o peșteră poate anunța site-ul unui club când a fost construit sau publicat și își poate pune
planurile și modelele publicate pe o pagină publică. Amândouă ies în afara instalării, așa că amândouă se hotărăsc
aici, în **Administrare → Construiri și coadă**, în două file:

| Fila | Cine o deschide | Mai jos |
|---|---|---|
| **Adrese externe** | Cine poate citi setările instalației | [Adrese externe](#adrese-externe) |
| **Partajări publice** | Doar administratorii deplini | [Partajări publice](#partajări-publice) |

Pagina apare în bară pentru cine poate citi domeniul **jobs**. Cine citește setările instalației, dar nu și
joburile, o deschide la adresa ei, `/admin/pipelines?tab=webhooks`.

Ce văd și ce fac oamenii unui depozit — numirea unei adrese, facerea unei partajări — este pe
[pagina depozitului](../features/repository-data-and-sharing.md).

---

## Adrese externe

> SilexGIS trimite acestor adrese un mesaj scurt, semnat, când un depozit este construit sau publicat. Un mesaj nu
> conține nicio poziție, niciun nume de peșteră și nicio persoană, iar despre un depozit al unei peșteri cu poziția
> protejată nu se trimite nimic.

O adresă externă este **site-ul unui club sau un releu** în fața altui sistem: un receptor care reface o pagină
când se publică un plan nou sau pune un rând în chatul clubului. Doar un administrator definește una; un depozit o
numește după id, iar adresa și secretul ei nu sunt niciodată într-un depozit.

### Cine ce poate face

| Ca să… | Îți trebuie, pe **settings** |
|---|---|
| vezi lista, starea fiecărei adrese și ce i s-a trimis | **Citire** |
| vezi adresa întreagă (cine doar citește vede gazda și dacă adresa are o cale și o interogare) | **Scriere** |
| adaugi, modifici, oprești, reiei sau ștergi o adresă; faci un secret nou | **Scriere** |
| **Trimite un test** | **Rulare** |

Nimic din acestea nu cere un administrator deplin: nicio adresă nu poate afla nimic despre un depozit al unei
peșteri protejate, așa că nicio adresă nu este de mai mare încredere decât alta.

### Definirea uneia

**Adaugă…** cere:

| Câmp | |
|---|---|
| **Id** | Id-ul după care o numește fișierul unui depozit: litere mici, cifre și cratime simple, începând cu o literă, cel mult 40 de caractere — `example-club-site`. Schimbat mai târziu, depozitele care numesc vechiul id îl văd *Indisponibil pe acest server* |
| **Nume** | Ce arată pagina și setările depozitelor |
| **Adresă** | O adresă `https`, pe orice port, de cel mult 2.000 de caractere, fără nume de utilizator sau parolă și fără `#`. Calea și interogarea ei sunt afișate doar celor care o pot modifica: mulți receptori își țin acolo propriul secret |
| **Anunță despre** | *O construcție încheiată*, *O publicare* sau amândouă |
| **Pentru** | *Depozitele unui club* — doar depozitele legate de acel club o pot numi — sau *Toate depozitele acestei instalări*. Un depozit fără club este primit doar de o adresă a întregii instalări |
| **Pornită** | Oprită, nu i se trimite nimic și nu este oferită nimănui |

O adresă este refuzată când indică **în rețeaua proprie a serverului** — o plajă privată, de loopback, link-local
sau partajată, ori o formă IPv6 care poartă una — și când este **chiar adresa publică a instalării**: un mesaj
către ea însăși i-ar spune cuiva doar ce porturi ale ei răspund. Gazda este căutată când se salvează adresa și din
nou înaintea fiecărui mesaj, care este trimis apoi exact la adresele găsite atunci: un nume care începe mai târziu
să indice înăuntru este refuzat la următoarea trimitere. O redirecționare nu este urmată niciodată.

> **Un resolver poate face orice adresă să pară internă.** Unele resolvere de tip proxy răspund la orice nume cu o
> adresă din `198.18.0.0/15`, o plajă păstrată pentru testarea rețelelor, pe care SilexGIS o socotește internă. În
> spatele unui asemenea resolver, orice adresă este refuzată la salvare și orice livrare se încheie cu *Adresa
> indică în rețeaua acestui server*. Asta eșuează închis — nimic nu ajunge unde nu trebuie — iar leacul este
> resolverul serverului, nu o setare de aici.

Nu se trimite nimic deloc acolo unde operatorul a oprit livrarea (`SILEXGIS__Pipeline__WebhookPollSeconds` pe
zero, vezi [referința de configurare](../../../INSTALL.md#configuration-reference)); atunci nici nu se mai
înregistrează evenimente. Mesajele sunt cereri `https` care pleacă de la server: o instalare cu traficul spre
exterior închis nu trimite niciunul.

### Secretul

Fiecare adresă are un **secret de semnare**, făcut de server. Este afișat **o singură dată** — când se adaugă
adresa și când se face unul nou:

> Copiază secretul acum. Nu va mai fi afișat.

Începe cu `sgwh_`, ca unul găsit într-un jurnal sau într-un text lipit să fie recunoscut. Dă-l celui care ține
capătul receptor; este cheia pe care o folosește verificarea lui, exact cum a fost afișată.

**Secret nou…** face altul:

> Secretul vechi mai semnează 24 de ore, ca să îl poți schimba la celălalt capăt fără să pierzi vreun mesaj.

În acele 24 de ore fiecare mesaj poartă două semnături, câte una sub fiecare secret, iar receptorul o acceptă pe
oricare. Bifează **Oprește imediat secretul vechi (folosește asta dacă a fost divulgat)** ca să-l ștergi pe cel
vechi în același act.

**Schimbarea gazdei, portului sau schemei adresei face un secret nou** în același act, îl afișează și îl oprește
imediat pe cel vechi: un secret convenit cu un server nu este dus la altul.

Secretul este păstrat criptat cu cheile de protecție a datelor ale instalării. O restaurare fără acele chei pierde
toate secretele: adresa intră în pauză cu *Secretul nu mai poate fi citit: fă unul nou* și nu poate fi reluată
până nu se face unul. Vezi [Backups](../../../INSTALL.md#backups).

### Cererea

```
POST <adresa>
Content-Type: application/json; charset=utf-8
User-Agent: SilexGIS-Webhook/1
X-SilexGIS-Event: release.published
X-SilexGIS-Event-Id: <id-ul evenimentului>
X-SilexGIS-Delivery: <id-ul livrării>
X-SilexGIS-Signature: t=1766400000,v1=72bc70ec…[,v1=…]
```

### Verificarea unei semnături

Un receptor trebuie să verifice fiecare mesaj înainte să facă ceva cu el. Antetul semnăturii conține `t`, ora
acelei încercări în secunde Unix, și un `v1` — două cât timp un secret vechi mai semnează:

- **Ce se semnează** este textul `<t>.<corp>`: valoarea lui `t`, un punct și corpul cererii **exact cum a sosit** —
  octeții, nu JSON-ul citit și scris din nou.
- **Cheia** sunt caracterele secretului exact cum au fost afișate, cu `sgwh_` cu tot, ca UTF-8.
- `v1` este HMAC-SHA-256 al acelui text sub acea cheie, în hexazecimal cu litere mici.
- **Acceptă** mesajul când oricare `v1` se potrivește **și** `t` este la cel mult **cinci minute** de ceasul tău;
  altfel refuză-l. Compară **în timp constant** — o comparație obișnuită de șiruri îi spune unui atacator, prin cât
  durează, cât dintr-o încercare a fost corect.

În Node.js (18 sau mai nou):

```js
import { createHmac, timingSafeEqual } from 'node:crypto';

// header: the X-SilexGIS-Signature value. body: the request's body exactly as it arrived (a Buffer).
export function verify(secret, header, body, now = Date.now() / 1000) {
  const parts = header.split(',').map((part) => part.split('='));
  const stamps = parts.filter(([key]) => key === 't').map(([, value]) => value);
  if (stamps.length !== 1 || !/^\d{1,12}$/.test(stamps[0])) return false;
  if (Math.abs(now - Number(stamps[0])) > 300) return false; // five minutes either way
  const expected = createHmac('sha256', secret).update(`${stamps[0]}.`).update(body).digest();
  return parts.some(([key, value]) => key === 'v1' && /^[0-9a-f]{64}$/.test(value ?? '')
    && timingSafeEqual(Buffer.from(value, 'hex'), expected));
}
```

În Python (3.10 sau mai nou):

```python
import hashlib, hmac, re, time

def verify(secret: str, header: str, body: bytes, now: float | None = None) -> bool:
    """header: the X-SilexGIS-Signature value. body: the request's body exactly as it arrived."""
    parts = [part.split("=", 1) for part in header.split(",")]
    stamps = [p[1] for p in parts if len(p) == 2 and p[0] == "t"]
    if len(stamps) != 1 or not re.fullmatch(r"[0-9]{1,12}", stamps[0]):
        return False
    if abs((time.time() if now is None else now) - int(stamps[0])) > 300:  # five minutes either way
        return False
    expected = hmac.new(secret.encode("utf-8"), stamps[0].encode() + b"." + body, hashlib.sha256).hexdigest()
    return any(len(p) == 2 and p[0] == "v1" and re.fullmatch(r"[0-9a-f]{64}", p[1]) is not None
               and hmac.compare_digest(p[1], expected) for p in parts)
```

**Verifică-ți receptorul pe acest exemplu inventat** înainte să-i încredințezi un secret real. Cu secretul
`sgwh_invented-secret-for-the-pinned-vector`, `t` = `1766400000` și corpul

```
{"id":"0195f0aa-0000-7000-8000-000000000001","type":"ping","version":1}
```

`v1` este `72bc70ece83bead13d108c9fc0593b8aa62da50245db9329ae14ef9dda497307` — aceeași valoare pe care o fixează
testele serverului. Verificarea ta trebuie să-l accepte la acea oră și să-l refuze cu un octet al corpului
schimbat, cu alt secret sau șase minute mai târziu.

### Un mesaj poate veni de două ori sau în altă ordine

- **De două ori.** Un mesaj al cărui răspuns s-a pierdut — o depășire de timp după ce receptorul acționase deja,
  de pildă — este trimis din nou. Corpul lui este același, octet cu octet, deci și `id`-ul. **Elimină dublurile
  după `id`-ul din corp**, care este semnat; antetul `X-SilexGIS-Delivery` este și el același la fiecare încercare,
  dar este în afara textului semnat. Păstrează id-urile tratate o zi sau două.
- **În altă ordine.** Două mesaje ale aceluiași depozit pot sosi în orice ordine. Ordonează după ce poartă:
  `createdAt` al evenimentului, `number` al publicării, `number` al ediției.

Un receptor mic în Node.js care verifică, răspunde imediat și acționează o singură dată, doar pentru un depozit:

```js
import { createServer } from 'node:http';
import { verify } from './verify.mjs';

const SECRET = process.env.SILEXGIS_WEBHOOK_SECRET; // as the page showed it, sgwh_ included
const PROJECT = process.env.SILEXGIS_PROJECT_ID;    // the one repository this site follows
const seen = new Set();                             // ids already handled; keep them a day or two

createServer((req, res) => {
  const chunks = [];
  req.on('data', (chunk) => chunks.push(chunk)).on('end', () => {
    const body = Buffer.concat(chunks);
    if (!verify(SECRET, String(req.headers['x-silexgis-signature'] ?? ''), body)) return res.writeHead(401).end();
    let message;
    try { message = JSON.parse(body.toString('utf8')); } catch { return res.writeHead(400).end(); }
    res.writeHead(204).end();                       // answer at once; do the work afterwards
    if (seen.has(message.id) || message.project?.id !== PROJECT) return;
    seen.add(message.id);
    if (message.type === 'release.published') console.log('rebuild the page for release', message.release.number);
  });
}).listen(Number(process.env.PORT ?? 8080), '127.0.0.1');
```

Ascultă pe mașina însăși; pune-l în spatele serverului `https` al site-ului, cu o limită a mărimii unui corp. Un
refuz al unei semnături greșite cu un 4xx este definitiv pentru acel mesaj (vezi
[Răspunsuri și reîncercări](#răspunsuri-și-reîncercări)), ceea ce este corect: trimis din nou, nu ar deveni corect.

### Ce spune un mesaj

JSON, UTF-8, fără indentare. Fiecare mesaj are:

| Membru | |
|---|---|
| `id` | Id-ul evenimentului — același la fiecare încercare. După el elimină receptorul dublurile |
| `type` | `release.published`, `run.finished` sau `ping` |
| `version` | `1`. Membrii doar se adaugă, nu se redenumesc și nu se scot niciodată: **ignoră ce nu cunoști** |
| `createdAt` | Când s-a întâmplat, în UTC, `2026-12-20T10:15:00Z` |
| `installation` | Adresa publică a instalării |

și, după eveniment:

| Eveniment | Membri |
|---|---|
| `release.published` — după fiecare publicare, inclusiv o revenire | `project`: `id`, `name` · `publication`: `number`, `kind` (`publish` sau `rollback`), `mode` (`manual` sau `automatic`), `targets`, `publishedAt` · `release`: `number`, `previousNumber`, `sourceRef` (ramura), `commit` · `outputs`: pentru fiecare fișier publicat, `target`, `id`, `fileName`, `sizeBytes`, `sha256`, `changed` |
| `run.finished` — după fiecare construire a ramurii proprii a depozitului | `project`: `id`, `name` · `run`: `id`, `status` (`succeeded`, `failed` sau `cancelled`), `trigger` (`poll`, `manual` sau `retry`), `sourceRef`, `commit`, `startedAt`, `finishedAt`, `errorCode`, `releaseNumber`, `releaseUnchanged` |
| `ping` — **Trimite un test** | nimic în plus |

Un exemplu, inventat:

```json
{"id":"0195f0aa-0000-7000-8000-00000000000c","type":"release.published","version":1,"createdAt":"2026-12-20T10:15:00Z","installation":"https://silexgis.example.org","project":{"id":"0193f0aa-0000-7000-8000-00000000000a","name":"Peștera Exemplu survey"},"publication":{"number":7,"kind":"publish","mode":"manual","targets":["main"],"publishedAt":"2026-12-20T10:15:00Z"},"release":{"number":12,"previousNumber":11,"sourceRef":"main","commit":"4f0c2b7e9a1d3c5b8e6f0a2d4c6b8e0f1a3c5e7d"},"outputs":[{"target":"main","id":"plan-pdf","fileName":"plan.pdf","sizeBytes":812345,"sha256":"9b1c…","changed":true}]}
```

O publicare care nu a schimbat nimic este anunțată oricum: fișierele ei apar cu `changed: false`. Un fișier pe care
publicarea l-a reținut nu apare. **Nu există niciun membru pentru o peșteră, o poziție sau o persoană** și nici nu
va exista în versiunea 1.

**Ce trebuie să facă un receptor cu el:**

- **Filtrează după `project.id`.** O adresă poate fi numită de mai multe depozite — o adresă a întregii instalări,
  de orice depozit al instalării ale cărui setări o numesc. Acționează doar pentru depozitele pe care le vrei,
  după id-ul lor, care nu se schimbă niciodată; numele unui depozit se poate schimba.
- **Tratează fiecare șir dintr-un mesaj ca text în care nu ai încredere.** Numele depozitului, ramura, numele
  fișierelor și id-urile țintelor sunt scrise de oameni, unele de oricine poate face push în depozit. Nu le pune
  niciodată într-o pagină fără să le escapezi, într-o comandă de shell sau într-o cale de fișier.

### Răspunsuri și reîncercări

Se păstrează doar starea răspunsului; corpul lui nu este citit niciodată.

| Adresa răspunde | Livrarea |
|---|---|
| orice 2xx | este **livrată** |
| 408, 425, 429, un 5xx; niciun răspuns la timp; o conexiune refuzată sau întreruptă; un nume care nu poate fi rezolvat | este încercată din nou după 1 minut, 5 minute, 30 de minute, 2 ore, 6 ore și 12 ore — șapte încercări, puțin sub o zi — apoi este **abandonată** |
| un 3xx | este abandonată imediat: o redirecționare nu este urmată niciodată |
| 410 | este abandonată, iar **adresa intră în pauză** |
| orice alt 4xx | este abandonată imediat: receptorul spune că mesajul este greșit, iar aceiași octeți trimiși din nou nu l-ar face corect |
| o adresă din rețeaua serverului sau o conexiune securizată care eșuează | este abandonată imediat |

**Un `Retry-After` nu este respectat**: scara de mai sus este singurul ceas. O încercare poate dura cât permite
operatorul (zece secunde, dacă configurația nu spune altfel). **Nu există retrimitere manuală**: o livrare
abandonată rămâne așa, pentru că trimisă mai târziu ar spune un eveniment vechi cu numele de azi.

**Ce pune o adresă în pauză**: douăzeci de livrări abandonate la rând, un 410 sau un secret care nu mai poate fi
citit. O adresă în pauză arată *În pauză:* și de ce. Evenimentele ei noi sunt înregistrate ca *Reținut* — *Adresa
era în pauză* — ca după **Reia** să vezi despre ce publicări nu a aflat; livrările care așteptau deja își păstrează
rândul. Contul care a modificat ultimul adresa este anunțat o dată când ea intră în pauză.

**Livrări** arată, pentru fiecare adresă, ce i s-a trimis și cum s-a încheiat: când, evenimentul, depozitul,
starea (*În așteptare*, *Livrat*, *Abandonat*, *Reținut*), încercările și următoarea. Depozitul este numit doar
cui îl poate vedea — altfel *Un depozit pe care nu îl poți vedea* — iar motivul pentru care o livrare a fost
reținută pentru că poziția unei peșteri este protejată este dat doar acelorași oameni; ceilalți citesc *Netrimis*.

**Trimite un test** pune pe drum un `ping` (*Un mesaj de test este pe drum.*). Poate fi apăsat cel mult o dată la
câteva secunde pentru aceeași adresă.

### Un serviciu de chat are nevoie de un releu

Adresa de intrare a unui serviciu de chat — webhookul unui canal — vrea un corp de forma ei și nu va afișa acest
mesaj. Pune un releu între ele: un receptor mic, ca cel de mai sus, care verifică semnătura, filtrează după
`project.id` și apoi trimite propriul rând — *Peștera Exemplu survey: ediția 12 publicată* — la adresa serviciului
de chat. Adresa serviciului de chat stă atunci pe releu, nu în SilexGIS.

---

## Partajări publice

O **partajare publică** este o pagină cu fișierele publicate ale unui depozit pe care o poate deschide fără cont
oricine are adresa ei. Ce este, cine face una și ce o închide singur sunt pe
[pagina depozitului](../features/repository-data-and-sharing.md#partajarea-publică). Fila aceasta este partea
administratorilor deplini.

### Comutatorul operatorului

> Partajarea publică este oprită în configurația serverului. Doar operatorul serverului poate schimba asta.

**Partajarea este oprită pe orice instalare până când operatorul ei setează
`SILEXGIS__Pipeline__PublicSharing=true`**, pentru că o dezvăluire nu poate fi anulată. Nimeni din aplicație nu o
poate porni. Cât timp este oprită, adresa oricărei partajări nu duce nicăieri, nicio partajare nu poate fi făcută,
schimbată sau deschisă, iar cardurile depozitelor nu arată nimic despre partajare; retragerea merge în continuare.
Pornită din nou, ce nu a fost retras se deschide din nou.

Operatorul stabilește și cât poate lua un vizitator — cereri pe minut la o pagină și la fișierele ei, **cel mult
două fișiere publice odată de la aceeași adresă**, opt odată pentru toată instalarea și o limită de timp după care
un răspuns este întrerupt (treizeci de minute, dacă operatorul nu stabilește alta) —, cât de mare poate fi arhiva zip a unei partajări întregi și, dacă vrea, cât poate rămâne deschisă cel mult o partajare. Vezi
[referința de configurare](../../../INSTALL.md#configuration-reference).

### Înainte să deschizi o partajare

**Așteaptă să fie deschise** arată fiecare partajare care așteaptă: depozitul ei (numit doar unde îl poți vedea),
peșterile pentru care a fost confirmată, fișierele, când a fost făcută și când se încheie.

> Uită-te mai întâi la fișiere. SilexGIS verifică doar peșterile de care este legat acest depozit; nu poate vedea ce
> altceva arată desenele.

Aceasta este singura privire pe care o primește o partajare. Înainte să apeși **Deschide pentru public…**:

1. **Descarcă fiecare fișier** din listă — linkurile le descarcă așa cum ești autentificat — și deschide-l pe
   fiecare: planul, profilul, modelul.
2. **Caută orice altă peșteră.** Un proiect Therion conține adesea mai mult decât peștera de care este legat: o
   peșteră vecină, un sistem în care se unește topografia, o topografie veche ținută în același dosar. Fiecare
   galerie desenată în fișiere devine publică, pe o grilă de coordonate. O peșteră cu poziția protejată nu are voie
   să fie printre ele, decât dacă partajarea este marcată **Peșteră protejată**: atunci cineva a confirmat acea peșteră
   pe nume, iar lista spune cine, când și pentru ce peșteri. Verifică dacă asta se dorește. SilexGIS nu îți poate spune
   dacă desenele arată vreo altă peșteră.
3. **Citește numele.** Fișierele numesc persoanele care au topografiat peștera; pagina partajării și desenele le vor
   arăta oricui.
4. **Citește titlul și textul** pe care le va arăta pagina partajării, și data ei de încheiere.

### Deschiderea

**Deschide pentru public…** mai întreabă o dată și deschide partajarea. Deschiderea verifică că partajarea este tot
cea pe care ți-a arătat-o lista: **dacă s-a schimbat între timp** — titlul, textul, data de încheiere sau fișierele
ei, ori o publicare mai nouă a înlocuit unul dintre ele — lista se reîncarcă și te întreabă din nou, ca să deschizi
doar ce ai văzut. O partajare care nu s-ar deschide din alt motiv — o peșteră protejată între timp, depozitul care
publică acum singur — nu este deschisă, iar refuzul spune de ce.

### După deschidere: marcajele

O partajare deschisă care urmează cea mai nouă publicare servește în continuare **cel mai nou fișier publicat** al
fiecărui rezultat, fără ca cineva să se mai uite. O partajare care păstrează o singură versiune nu este marcată niciodată
pentru o publicare ulterioară. Ca primele să rămână vizibile:

- **Fiecare publicare care schimbă un fișier al unei partajări deschise** este înregistrată, administratorii
  deplini sunt anunțați — cei care pot fi anunțați despre depozitul acelei peșteri — iar partajarea este marcată
  **„publicat de la deschidere"**, cu data.
- **O schimbare a titlului, textului, datei de încheiere sau a numelui unui fișier pe pagina ei, după deschidere**,
  o marchează **„schimbată de la deschidere"**.

Marcajele apar pe această filă și pe panoul de partajare al depozitului, iar o partajare marcată este listată din
nou la **Așteaptă să fie deschise**, rămânând deschisă. **Un marcaj nu închide partajarea.** Cere o a doua
privire: descarcă din nou fișierele și apasă **M-am uitat din nou…** — asta înregistrează fișierele așa cum sunt
acum și șterge marcajele; ca la deschidere, dacă partajarea s-a schimbat între timp, lista se reîncarcă și te
întreabă din nou. Dacă ce găsești nu ar trebui să fie public, retrage-o.

Adăugarea unui fișier la o partajare sau confirmarea ei din nou pentru alte peșteri face mai mult decât s-o
marcheze: partajarea se întoarce la **Așteaptă să fie deschise**. La fel și confirmarea unei peșteri protejate care nu
fusese confirmată înainte.

Lângă o partajare, lista poate arăta și *Făcute și pentru:*, cu numele unei peșteri de care depozitul era legat când s-a
publicat acea versiune și de care nu mai este legat.

### Anunțurile pe care le primesc administratorii deplini

| Când | Ce |
|---|---|
| Se face o partajare sau este confirmată din nou | *Ion A. a făcut o partajare publică pentru Peștera Exemplu survey. Se deschide după ce un administrator deplin a verificat-o.* — administratorilor deplini și celor care administrează depozitul |
| O publicare schimbă un fișier al unei partajări deschise | Un anunț pentru administratorii deplini, care deschide depozitul |

Fiecare ajunge doar la cei care pot fi anunțați despre depozitul acelei peșteri și **niciun anunț nu conține
adresa unei partajări**.

### Retragerea tuturor

**Retrage tot…** retrage toate partajările publice ale instalării, după o confirmare scrisă:

> Adresa fiecărei partajări nu mai funcționează din acest moment și nu poate fi readusă. Scrie RETRAGE ca să
> confirmi.

Retragerea unei singure partajări este pe panoul depozitului, pentru cine are dreptul de publicare sau de
administrare pe el. Niciuna nu poate lua înapoi o copie deja descărcată.

### Ce ar trebui să știe operatorul

- **Adresa unei partajări este chiar o parolă, în adresă.** Cine citește jurnalul de acces al serverului web citește
  adrese care funcționează; [ghidul de instalare](../../../INSTALL.md#enabling-https) spune cum le ții afară din el.
- Copia adresei fiecărei partajări, care îi permite să fie afișată din nou, este păstrată criptat cu cheile de
  protecție a datelor ale instalării. O restaurare fără ele lasă partajările să funcționeze, dar adresele lor nu mai
  pot fi afișate: panoul spune *Adresa nu mai poate fi afișată. Fă o partajare nouă.*

---

[← Administrare](README.md) · [Datele topografiei, alte sisteme și partajările publice](../features/repository-data-and-sharing.md) ·
[Protecția locațiilor](location-protection.md) · [Permisiunile explicate](permissions.md)
