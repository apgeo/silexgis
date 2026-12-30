# SilexGIS — Ghidul utilizatorului

🇬🇧 [English](../README.md) · 🇷🇴 **Română**

---

Acesta este manualul pentru oamenii care *folosesc* SilexGIS: speologi, arhivari de club,
echipe de topografie și cine se ocupă de instalare. Explică la ce servește aplicația, cum
gândește și ce face fiecare dintre ecranele ei.

Nu este un document pentru programatori. Nicăieri nu ți se cere să citești cod, iar acolo unde
apare un detaliu tehnic, apare pentru că schimbă ceea ce ar trebui să faci — nu pentru că
este interesant.

> **Ești nou aici?** Citește [Ce este SilexGIS](concept.md), apoi
> [Primii pași](first-steps.md), apoi [Noțiuni de bază](core-concepts.md). Sunt cam patruzeci
> de minute și te scutesc de multe presupuneri mai târziu.

---

## Începe de aici

| Pagina | La ce răspunde |
|---|---|
| [Ce este SilexGIS](concept.md) | De ce există aplicația, pentru cine este, ce nu este în mod deliberat |
| [Primii pași](first-steps.md) | Autentificarea, ecranul, bara de navigare, prima oră |
| [Noțiuni de bază](core-concepts.md) | Cele câteva idei pe care se sprijină tot restul |
| [Glosar](glossary.md) | Cuvintele acestei aplicații și ce înțelege exact prin ele |
| [Terminologie EN/RO](TERMINOLOGIE.md) | Corespondența dintre termenii englezești și cei din interfața românească |

## Fluxuri de lucru — o treabă întreagă, de la cap la coadă

Acestea sunt parcurgerile complete. Fiecare ia o sarcină reală și o urmărește de la început
până la sfârșit, trimițând la paginile de referință pentru detalii.

- [Cuprinsul fluxurilor](workflows/README.md)
- [Înregistrarea unei peșteri noi](workflows/record-a-cave.md)
- [Importul unui sezon de puncte GPS](workflows/import-a-gps-file.md)
- [Transformarea fotografiilor unei ture în locuri](workflows/photographs-to-places.md)
- [Planificarea, desfășurarea și redactarea unei ture](workflows/plan-and-log-a-trip.md)
- [Aducerea unei scanări laser a unei peșteri](workflows/bring-in-a-laser-scan.md)
- [Clasarea arhivei clubului](workflows/file-the-archive.md)
- [Partajarea muncii tale](workflows/share-your-work.md)

## Referință — câte o pagină pentru fiecare parte a aplicației

- [Cuprinsul referinței](features/README.md)

**Privirea asupra terenului**
[Spațiul de lucru al hărții](features/map-workspace.md) ·
[Servicii de hărți (WMS și WMTS)](features/map-services.md) ·
[Vizualizarea 3D](features/3d-view.md) ·
[Survoluri în vizualizarea 3D](features/flybys.md) ·
[Relief](features/terrain.md) ·
[Zone de lucru](features/work-areas.md) ·
[Vederi salvate, panouri și ferestre multiple](features/saved-views-and-windows.md)

**Registrul**
[Peșteri și intrări](features/caves-and-entrances.md) ·
[Fenomene de suprafață](features/surface-features.md) ·
[Topografii, drumuiri și modele 3D](features/surveys-and-models.md) ·
[Nori de puncte (scanări LiDAR)](features/point-clouds.md) ·
[Măsurători și statistici](features/measurements-and-statistics.md) ·
[Analize carstice](features/karst-analyses.md) ·
[Geologie și stereograma](features/geology.md) ·
[Potențial speologic](features/cave-potential.md) ·
[Scurgerea apei și bazinele](features/water-flow.md) ·
[Căutare de doline](features/sinkhole-search.md) ·
[Fișiere de geodate](features/geodata.md) ·
[Hărți raster georeferențiate](features/georeferenced-maps.md) ·
[Catalogul național al peșterilor](features/cave-catalogue.md) ·
[Coordonate și convertorul](features/coordinates.md)

**Biblioteca**
[Fotografii și albume](features/photographs.md) ·
[Documente și dulapuri](features/documents-and-cabinets.md) ·
[Încărcări](features/uploads.md) ·
[Legături între înregistrări](features/links.md) ·
[Graful relațiilor](features/relations-graph.md)

**Activitate**
[Ture](features/trips.md) ·
[Evenimente și calendar](features/events-and-calendar.md) ·
[Abonarea la calendar](features/calendar-feed.md) ·
[Tabere](features/camps.md) ·
[Liste de verificare și apelul de urgență](features/checklists-and-callout.md) ·
[Urmărirea în direct și turele publicate](features/live-tracking.md) ·
[Un film al unei ture urmărite](features/tracking-movie.md)

**Persoane și contul tău**
[Persoane, speologi și cluburi](features/people-and-clubs.md) ·
[Contul și setările](features/account-and-settings.md) ·
[Notificări](features/notifications.md) ·
[Căutare și filtre](features/search-and-filters.md)

**În afara instalării**
[Partajare, coduri QR și pagini publice](features/sharing-and-public-pages.md) ·
[Telefon și sincronizare offline](features/mobile-sync.md) ·
[Înregistrări de pe telefon și ture care au nevoie de o privire](features/phone-recordings.md) ·
[Încărcarea topografiilor din TopoDroid](features/topodroid-uploads.md) ·
[Fișierul de pipeline al unui depozit legat](features/pipeline-file.md) ·
[Șabloane de pipeline](features/pipeline-templates.md) ·
[Racordarea unei topografii la proiectul unui depozit](features/joining-a-survey.md) ·
[Verificarea fișierului de pipeline în propriul CI](features/pipeline-file-ci.md) ·
[Datele topografiei, alte sisteme și partajările publice ale unui depozit legat](features/repository-data-and-sharing.md)

**Păstrarea unei evidențe corecte**
[Istoric și modificări](features/history-and-audit.md) ·
[Verificarea încărcărilor](features/upload-review.md)

## Administrarea instalării

Pagini pentru cine deține drepturi de administrare. Tot documentație de utilizator —
instalarea propriu-zisă se află în [INSTALL.md](../../INSTALL.md) și
[DEPLOY-SERVER.md](../../DEPLOY-SERVER.md).

- [Cuprinsul administrării](admin/README.md)
- [Conturi](admin/accounts.md)
- [Permisiunile explicate](admin/permissions.md)
- [Protecția locațiilor](admin/location-protection.md)
- [Vocabularele care aparțin clubului](admin/vocabularies.md)
- [Setările instalației și trimiterea mesajelor](admin/messaging.md)
- [Generarea reliefului](admin/terrain-builds.md)
- [Spațiu de stocare](admin/storage.md)
- [Noduri de construire](admin/build-workers.md)
- [Operațiuni de întreținere](admin/maintenance.md)
- [Adrese externe și partajări publice](admin/outside-addresses-and-public-shares.md)

---

## Despre acest ghid

Este scris ca să fie modificat. Dacă ceva de aici este greșit, învechit sau lipsește,
schimbă — vezi [Cum se modifică acest ghid](editing-this-guide.md) pentru convenții,
structura fișierelor și felul în care se poate cere unui agent să îl extindă coerent.

**Limbi.** Ghidul există în engleză și în română, pagină cu pagină — vezi
[ghidul în engleză (English)](../README.md). Engleza este canonică; româna o urmează.

**Stadiu:** a doua iterație. Scris pe baza aplicației așa cum este acum; fiecare pagină poate
fi corectată de oamenii care o folosesc efectiv.
