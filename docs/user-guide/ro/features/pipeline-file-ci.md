# Verificarea fișierului de pipeline în propriul CI

🇬🇧 [English](../../features/pipeline-file-ci.md) · 🇷🇴 **Română**

[← Referință](README.md) · Înrudite:
[Fișierul de pipeline al unui depozit legat](pipeline-file.md) · [Șabloane de pipeline](pipeline-templates.md)

---

O greșeală în `silexgis.pipeline.yaml` face o construire să eșueze abia după ce SilexGIS a adus commitul. Un club
care rulează verificări proprii la fiecare push — GitHub Actions, GitLab CI, Forgejo Actions — poate găsi aceeași
greșeală înainte să fie unită, cu **`silexgis-pipeline-lint`**: un mic program de linie de comandă construit din
sursele SilexGIS, care spune despre fișier exact ce ar spune o construire, cu aceleași rânduri, coloane și
propoziții (în engleză, ca ale serverului).

Citește fișierul și nimic altceva. Nu rulează nimic din depozit — nici git, nici Therion — și nu are nevoie de
rețea sau de un cont pe vreo instalare.

---

## Cum îl obții

Verificatorul vine ca imagine de container. Până când este publicată o imagine gata făcută, un job o construiește
din depozitul public SilexGIS în două rânduri (construirea aduce două pachete și durează un minut-două):

```sh
git clone --depth 1 --recurse-submodules --shallow-submodules https://github.com/apgeo/silexgis.git silexgis-src
docker build -f silexgis-src/deploy/pipeline-lint/Dockerfile -t silexgis-pipeline-lint silexgis-src/server
```

și o rulează peste depozit, doar pentru citire și fără rețea:

```sh
docker run --rm --network none -v "$PWD:/work:ro" silexgis-pipeline-lint
```

Fixează clona pe o etichetă de versiune (`git clone --branch <eticheta> …`) ca să verifici cu regulile versiunii
pe care o rulează instalarea ta.

## Ce spune

```
silexgis-pipeline-lint [--format text|json|github] [--templates <dosar>] [--strict] [<fișier>...]
silexgis-pipeline-lint --print-schema therion-1.json|pipeline-template-1.json
silexgis-pipeline-lint --version
```

- Fără niciun fișier numit, verifică `silexgis.pipeline.yaml` din directorul de lucru.
- `--format text` (implicit) scrie `fișier:rând:coloană: cod: propoziție`, câte un rând pe problemă, și
  `fișier: ok` pentru un fișier fără nimic de spus. `--format github` scrie rândurile pe care GitHub și Forgejo le
  arată ca note pe commit, la rândul potrivit. `--format json` scrie câte un rezultat pe fișier, pentru scripturi.
- **Codul de ieșire** 0: nimic greșit; 1: cel puțin o problemă; 2: programul a fost folosit greșit sau un fișier
  nu a putut fi citit.
- `--print-schema` scrie schema fișierului (sau schema șabloanelor) exact cum o servește o instalare — o copie
  pentru un editor care verifică YAML pe măsură ce scrii.

Verifică tot ce verifică SilexGIS când citește fișierul: YAML-ul pe care îl acceptă, fiecare cheie, șablonul și
intrările lui, id-urile, căile și rezultatele — vezi [Când fișierul este refuzat](pipeline-file.md#când-fișierul-este-refuzat).
Nu poate verifica dacă proiectul se compilează: asta se află când rulează construirea.

### Șabloanele instalării tale

Verificatorul cunoaște șabloanele livrate cu SilexGIS. Un fișier care extinde un șablon al **instalării tale**
(`local/…`) este verificat față de el doar dacă verificatorul îl primește: descarcă șablonul din pagina
*Șabloane de pipeline* (**Descarcă**), pune fișierul `.json` într-un dosar al depozitului — de exemplu
`.silexgis/` — și adaugă `--templates .silexgis`. Fără el, verificatorul avertizează `lint.template_not_given`
și lasă intrările neverificate.

### `--strict`

`--strict` face dintr-un șablon `local/…` neprimit un eșec în loc de avertisment și adaugă o verificare proprie:
că fișierul de configurație Therion numit de fișier există în depozit (`lint.thconfig_missing`, calea fiind luată
față de dosarul fișierului). Verificarea aceasta este o comoditate a verificatorului; o instalare află de o
configurație lipsă când construirea compilează.

---

## Trei joburi gata făcute

Fiecare job construiește verificatorul și verifică fișierul la fiecare push și pull request. Copiază unul în
depozit.

### GitHub Actions — `.github/workflows/silexgis-pipeline.yml`

```yaml
name: SilexGIS pipeline file
on: [push, pull_request]
jobs:
  check:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - name: Build the checker
        run: |
          git clone --depth 1 --recurse-submodules --shallow-submodules https://github.com/apgeo/silexgis.git "$RUNNER_TEMP/silexgis-src"
          docker build -f "$RUNNER_TEMP/silexgis-src/deploy/pipeline-lint/Dockerfile" -t silexgis-pipeline-lint "$RUNNER_TEMP/silexgis-src/server"
      - name: Check silexgis.pipeline.yaml
        run: docker run --rm --network none -v "$PWD:/work:ro" silexgis-pipeline-lint --format github
```

### GitLab CI — `.gitlab-ci.yml`

```yaml
silexgis-pipeline:
  image: docker:27
  services: [docker:27-dind]
  variables:
    DOCKER_TLS_CERTDIR: "/certs"
  script:
    - apk add --no-cache git
    - git clone --depth 1 --recurse-submodules --shallow-submodules https://github.com/apgeo/silexgis.git /silexgis-src
    - docker build -f /silexgis-src/deploy/pipeline-lint/Dockerfile -t silexgis-pipeline-lint /silexgis-src/server
    - docker run --rm --network none -v "$CI_PROJECT_DIR:/work:ro" silexgis-pipeline-lint
```

Runnerul trebuie să permită Docker-in-Docker (un runner privilegiat, cum sunt runnerele partajate de pe
GitLab.com). GitLab arată rândurile text în jurnalul jobului.

### Forgejo Actions — `.forgejo/workflows/silexgis-pipeline.yml`

```yaml
name: SilexGIS pipeline file
on: [push, pull_request]
jobs:
  check:
    runs-on: docker
    steps:
      - uses: https://code.forgejo.org/actions/checkout@v4
      - name: Build the checker
        run: |
          git clone --depth 1 --recurse-submodules --shallow-submodules https://github.com/apgeo/silexgis.git /tmp/silexgis-src
          docker build -f /tmp/silexgis-src/deploy/pipeline-lint/Dockerfile -t silexgis-pipeline-lint /tmp/silexgis-src/server
      - name: Check silexgis.pipeline.yaml
        run: docker run --rm --network none -v "$PWD:/work:ro" silexgis-pipeline-lint --format github
```

Eticheta runnerului (`docker` aici) și dacă joburile lui pot porni containere țin de setările runnerului tău
Forgejo; runnerele găzduite de Codeberg, de exemplu, cer eticheta pe care o dau ele.

Adaugă `--templates .silexgis` la ultimul rând al oricăruia dintre ele când fișierul extinde un șablon al
instalării tale, și `--strict` ca să eșueze la ce altfel ar fi un avertisment.

---

[← Referință](README.md) · [Fișierul de pipeline](pipeline-file.md)
