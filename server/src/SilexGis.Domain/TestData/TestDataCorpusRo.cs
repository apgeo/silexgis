// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;

namespace SilexGis.Domain.TestData;

/// <summary>The kinds of written document the generator can give a title and a body.</summary>
public enum TestDataDocumentKind
{
    TripReport,
    ExpeditionReport,
    SurveyNotes,
    Permit,
    Article,
    Inventory,
    BiologyNote,
    MeetingMinutes,
}

/// <summary>
/// The prose of an invented club archive: reports, survey notes, permits, articles, inventories,
/// minutes, photo captions and readers' comments, in Romanian — and in English where a foreign
/// guest is the one writing.
/// </summary>
/// <remarks>
/// <para>
/// Texts are assembled from fragments and never stored whole. A document list, a search page and a
/// full-text index filled with thousands of copies of the same five reports test nothing: every
/// result reads alike and a query matches everything or nothing. Sentences are drawn from pools,
/// carry numbers and inner place names of their own, and are put together per kind of document.
/// </para>
/// <para>
/// Nothing here names a real person, club or authority. People and caves are whatever the caller
/// passes in; whoever issues a permit is named by role only ("custodele ariei protejate"), so that
/// no generated permit can be taken for one a real body signed. The only address ever written is
/// under <c>example.org</c>.
/// </para>
/// <para>
/// No month, weekday or season is ever written. The caller knows the day a trip took place and
/// hands over only its year, so anything more precise in the text would contradict the date field
/// shown beside it.
/// </para>
/// <para>
/// Numbers are written out by hand — digits from the invariant culture, a decimal comma put in as
/// a character — so the same seed gives the same text on a machine with no Romanian culture data.
/// </para>
/// <para>
/// Paragraphs and list lines are separated by a single line feed. Permits and articles keep to
/// letters, digits, plain punctuation and dashes, because they are the kinds most often rendered
/// to a PDF whose standard font has little else; the other kinds use ×, ° and − freely.
/// </para>
/// </remarks>
public static class TestDataCorpusRo
{
    // ---------------------------------------------------------------------------------------
    // Documents
    // ---------------------------------------------------------------------------------------

    /// <summary>A title in the form such a document carries in a club's archive.</summary>
    public static string DocumentTitle(TestDataRng rng, TestDataDocumentKind kind, string caveOrPlace, int year)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(caveOrPlace);
        var place = caveOrPlace;
        var y = N(year);
        var number = Num(rng, 1, 240);
        var activity = rng.Pick(TripActivities);
        var title = kind switch
        {
            TestDataDocumentKind.TripReport => rng.Pick(
            [
                $"Raport de tură — {place}, {y}",
                $"Raport de tură: {activity} la {place} ({y})",
                $"{place} — tură de {activity}, {y}",
                $"Tură de {activity} la {place}, {y}",
                $"{place} {y}: raportul turei de {activity}",
                $"Jurnal de tură — {place} ({y})",
                $"Notă de tură: {place}, {y}",
                $"Dare de seamă asupra turei de {activity} de la {place} ({y})",
                $"{place}, {y} — {activity} și observații",
                $"Ieșire la {place}: raport ({y})",
                $"Raport de activitate — {place}, {y}",
                $"{place}: ce s-a făcut în {y}",
            ]),
            TestDataDocumentKind.ExpeditionReport => rng.Pick(
            [
                $"Raport de expediție — {place}, {y}",
                $"Tabăra de explorare {y}: {place}",
                $"Expediția {y} — {place}. Raport final",
                $"Raport preliminar al expediției din {y}, {place}",
                $"{place} {y}: raportul taberei de explorare",
                $"Jurnalul expediției — {place} ({y})",
                $"Tabără de {activity} la {place}, {y} — raport",
                $"{place}: bilanțul taberei din {y}",
                $"Raportul echipei de {activity} — tabăra {y}, {place}",
                $"Expediție la {place} ({y}): jurnal de tabără și rezultate",
            ]),
            TestDataDocumentKind.SurveyNotes => rng.Pick(
            [
                $"Note de cartare — {place}, {y}",
                $"Carnet topografic: {place} ({y})",
                $"Date de teren și note de cartare, {place}, {y}",
                $"{place} — vize topografice și observații, {y}",
                $"Fișă de cartare nr. {number} — {place} ({y})",
                $"Recartare {place}: note de teren, {y}",
                $"Note topo — {place}, sectorul {ChamberName(rng)} ({y})",
                $"{place} {y}: poligonala principală, note și semne de întrebare",
                $"Carnetul echipei de cartare, {place}, {y}",
            ]),
            TestDataDocumentKind.Permit => rng.Pick(
            [
                $"Autorizație de acces — {place}, {y}",
                $"Autorizație de acces nr. {number}/{y} — {place}",
                $"Aviz de acces în scop de cercetare: {place} ({y})",
                $"Permis de explorare speologică — {place}, {y}",
                $"Acordul custodelui pentru {place}, {y}",
                $"Autorizație de acces și cartare, {place}, {y}",
                $"{place}: autorizație de acces pentru anul {y}",
            ]),
            TestDataDocumentKind.Article => rng.Pick(
            [
                $"{place}: considerații morfologice și hidrologice ({y})",
                $"Contribuții la cunoașterea carstului: {place} ({y})",
                $"{place} — istoricul explorărilor până în {y}",
                $"Noi descoperiri la {place} ({y})",
                $"Observații asupra morfologiei și genezei: {place}, {y}",
                $"{place}. Descriere, hartă și note de explorare ({y})",
                $"Studiu de caz: circulația aerului la {place} ({y})",
                $"Sedimente și speleoteme: {place}, {y}",
                $"Hidrologia subterană la {place} — rezultate preliminare ({y})",
                $"{place}, după {Num(rng, 2, 9)} campanii de explorare ({y})",
                $"Un sistem carstic puțin cunoscut: {place} ({y})",
            ]),
            TestDataDocumentKind.Inventory => rng.Pick(
            [
                $"Inventar de echipament — {place}, {y}",
                $"Inventarul magaziei de materiale ({place}, {y})",
                $"Lista de materiale pentru {place}, {y}",
                $"Fișă de echipare și inventar de corzi — {place} ({y})",
                $"Evidența echipamentului colectiv, {y} — {place}",
                $"Materiale pregătite pentru {place} ({y})",
                $"Inventar nr. {number}/{y}: corzi, amaraje, topografie — {place}",
            ]),
            TestDataDocumentKind.BiologyNote => rng.Pick(
            [
                $"Notă biospeologică — {place}, {y}",
                $"Observații asupra faunei: {place} ({y})",
                $"Numărătoare de lilieci, {place}, {y}",
                $"Fauna cavernicolă de la {place} — notă de teren ({y})",
                $"Monitorizarea coloniei de lilieci: {place}, {y}",
                $"Probe biologice și observații, {place}, {y}",
                $"{place}: lilieci și nevertebrate, observații din {y}",
                $"Fișă de monitorizare nr. {number} — {place} ({y})",
            ]),
            TestDataDocumentKind.MeetingMinutes => rng.Pick(
            [
                $"Proces-verbal al ședinței din {y} — {place}",
                $"Minuta ședinței de club, {y} ({place})",
                $"Proces-verbal nr. {number}/{y} — ședința de planificare ({place})",
                $"Ședința de pregătire a turei la {place}, {y} — minută",
                $"Adunarea generală {y}: proces-verbal ({place})",
                $"Ședință de club, {y}: {place} și alte puncte",
                $"Minută — planul de lucru pentru {place}, {y}",
            ]),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };

        // Archives hold drafts and second parts too; a suffix now and then also tells two reports
        // about the same cave and year apart in a list.
        return rng.Chance(0.12) ? title + rng.Pick(TitleSuffixes) : title;
    }

    /// <summary>
    /// The text of a document: paragraphs and list lines separated by a line feed, roughly 150 to
    /// 600 words. <paramref name="people"/> may be empty — a cave nobody is recorded as visiting
    /// still has papers — and the text then speaks of the team without naming it.
    /// </summary>
    public static string DocumentBody(
        TestDataRng rng,
        TestDataDocumentKind kind,
        string caveOrPlace,
        string massif,
        int year,
        IReadOnlyList<string> people)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(caveOrPlace);
        ArgumentNullException.ThrowIfNull(massif);
        ArgumentNullException.ThrowIfNull(people);
        var lines = kind switch
        {
            TestDataDocumentKind.TripReport => Report(rng, false, caveOrPlace, massif, year, people),
            TestDataDocumentKind.ExpeditionReport => Report(rng, true, caveOrPlace, massif, year, people),
            TestDataDocumentKind.SurveyNotes => SurveyNotes(rng, caveOrPlace, massif, year, people),
            TestDataDocumentKind.Permit => Permit(rng, caveOrPlace, massif, year, people),
            TestDataDocumentKind.Article => Article(rng, caveOrPlace, massif, year, people),
            TestDataDocumentKind.Inventory => Inventory(rng, caveOrPlace, massif, year, people),
            TestDataDocumentKind.BiologyNote => BiologyNote(rng, caveOrPlace, massif, year, people),
            TestDataDocumentKind.MeetingMinutes => MeetingMinutes(rng, caveOrPlace, massif, year, people),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
        return string.Join('\n', lines);
    }

    private static List<string> Report(TestDataRng rng, bool expedition, string cave, string massif, int year, IReadOnlyList<string> people)
    {
        var y = N(year);
        var goals = Several(rng, Goals, 2, 2);
        var first = ChamberName(rng);
        var second = ChamberName(rng);
        var third = ChamberName(rng);
        var leader = people.Count > 0 ? people[0] : "conducătorul turei";

        // A stretch of new survey and the legs it took, drawn together so the two agree.
        var newMetres = rng.Between(40, 380);
        var newLegs = Math.Max(4, newMetres / rng.Between(4, 9));
        var lines = new List<string>();

        // Objectives.
        var intro = expedition
            ? rng.Pick(
            [
                $"Tabăra de explorare din {y} de la {cave} ({massif}) a avut ca temă principală {goals[0]}.",
                $"Raportul rezumă expediția din {y} de la {cave}, {massif}; pe listă: {goals[0]} și {goals[1]}.",
                $"Expediția din {y} a continuat lucrul început în anii trecuți la {cave} ({massif}): {goals[0]}.",
                $"În {y} clubul a organizat o tabără la {cave}, în {massif}, pentru {goals[0]}.",
                $"{cave}, {massif}, {y}. Tabăra și-a propus {goals[0]} și, în limita timpului, {goals[1]}.",
            ])
            : rng.Pick(
            [
                $"Tura din {y} la {cave} ({massif}) a avut ca scop principal {goals[0]}.",
                $"În {y} am revenit la {cave}, în {massif}, pentru {goals[0]}.",
                $"Raportul de față descrie tura făcută în {y} la {cave} ({massif}); obiectivul a fost {goals[0]}.",
                $"Obiectivul stabilit în ședința de club pentru {cave} a fost {goals[0]}; tura a avut loc în {y}.",
                $"{cave}, {massif}, {y}. Ne-am propus {goals[0]} și, în limita timpului, {goals[1]}.",
                $"După o pauză de {Num(rng, 2, 9)} ani, clubul a organizat în {y} o nouă tură la {cave} ({massif}), având ca temă {goals[0]}.",
                $"Prezentul raport rezumă activitatea din {y} de la {cave}, {massif}: {goals[0]}.",
                $"La {cave} ({massif}) s-a lucrat în {y} la o singură temă: {goals[0]}.",
            ]);
        var context = rng.Pick(
        [
            "Tura a fost pregătită din timp: lista de materiale și planul de echipare au circulat pe lista de discuții a clubului.",
            "Harta existentă, la scara 1:500, lasă mai multe semne de întrebare pe care am vrut să le lămurim.",
            "Ultima vizită consemnată în arhiva clubului lăsase un amaraj neterminat și două corzi fixe.",
            "Am plecat cu un plan minimal, știind că nivelul apei poate schimba totul.",
            $"Ca obiectiv secundar am trecut pe listă {goals[1]}.",
            "Datele vechi de cartare s-au păstrat doar pe hârtie, așa că o parte din timp a mers pe verificarea lor.",
            "Proprietarul terenului a fost anunțat din timp și ne-a lăsat să parcăm lângă fânar.",
            "Accesul s-a făcut cu autorizația custodelui, primită cu două săptămâni înainte.",
            "Prognoza anunța vreme stabilă, condiție obligatorie pentru sectorul activ.",
            "Planul a fost împărțit pe două echipe, una de cartare și una de echipare.",
            "Am pornit de la notele turei precedente, care se opreau exact unde devenea interesant.",
            "Lista de materiale a fost făcută după fișa de echipare veche, cu o rezervă de coardă.",
        ]);
        lines.Add($"{intro} {context}");

        // Team.
        lines.Add(Team(rng, people, leader));

        if (expedition)
        {
            var days = rng.Between(4, 8);
            var camp = Several(
                rng,
                [
                    $"Tabăra a durat {De(days, "zile")} și a avut baza la {Num(rng, 300, 1500)} m de intrare, lângă o sursă de apă.",
                    $"Au participat în total {De(rng.Between(8, 34), "speologi")}, din {Num(rng, 2, 5)} cluburi.",
                    $"Echipele au fost de câte {Num(rng, 3, 5)} oameni, cu rotație zilnică între cartare, echipare și prospecțiune de suprafață.",
                    "Bucătăria de tabără a funcționat fără întreruperi, lucru deloc mărunt.",
                    "Seara, datele zilei erau descărcate și desenate la cortul comun.",
                    $"Pe lângă obiectivul principal au fost verificate {Num(rng, 3, 14)} doline și ponoare din jur.",
                    "Materialul colectiv a fost urcat în două transporturi, cu ajutorul unui localnic cu căruța.",
                    "Programul zilei se stabilea seara, după ce se întorcea ultima echipă.",
                ],
                3,
                5);
            lines.Add(string.Join(' ', camp));

            // The camp's diary: the first and the last day are what they always are, the rest varies.
            string[] dayNotes =
            [
                $"cartare în {first}; {N(newMetres)} m, {De(newLegs, "vize")}.",
                "prospecțiune de suprafață pe platou; trei intrări noi notate și marcate.",
                "zi de ploaie; s-au desenat hărți și s-a reparat echipament.",
                $"echipa de vârf a atins {second}, la cota de −{Num(rng, 40, 280)} m.",
                "escaladă în hornul de lângă bivuac; continuă.",
                "decolmatare la ponorul de lângă tabără; deocamdată fără rezultat.",
                "fotografie în sălile mari și filmare pentru prezentarea de la simpozion.",
                "zi de odihnă; baie la râu și spălat echipament.",
                $"joncțiune între {third} și galeria cartată anul trecut.",
                "curs scurt de autosalvare pentru cei noi, la peretele de lângă tabără.",
                $"echipa a doua a recartat sectorul de la intrare până în {first}.",
                "măsurători de debit și de temperatură în sectorul activ.",
                $"echiparea verticalelor de după {second}; {Num(rng, 80, 240)} m de coardă instalați.",
                "două echipe în subteran, una la cartare, una la decolmatare; ieșire târzie.",
            ];
            lines.Add("Jurnalul taberei:");
            lines.Add("Ziua 1: instalarea taberei, echiparea intrării și a primei verticale.");
            var written = new HashSet<string>(StringComparer.Ordinal);
            for (var day = 2; day < days; day++)
            {
                // No day of a camp is told twice; there are more notes than a camp has days.
                var note = rng.Pick(dayNotes);
                while (!written.Add(note))
                {
                    note = rng.Pick(dayNotes);
                }

                lines.Add($"Ziua {N(day)}: {note}");
            }

            lines.Add($"Ziua {N(days)}: dezechipare, strângerea taberei și transportul sacilor la mașini.");
        }
        else
        {
            var approach = rng.Pick(
            [
                $"Am plecat din oraș la {Clock(rng, 5, 8)} și am ajuns la capătul drumului forestier după {Num(rng, 2, 5)} ore de condus.",
                $"Apropierea de la mașini până la intrare a durat {De(rng.Between(25, 150), "minute")}, cu saci de câte {Num(rng, 12, 20)} kg.",
                $"Drumul forestier era practicabil până la ultima barieră; de acolo am urcat pe jos {De(rng.Between(20, 95), "minute")}.",
                $"Am campat la {Num(rng, 200, 900)} m de intrare, lângă izvor.",
                $"Poteca de acces este tot mai greu de găsit; am refăcut momâile pe ultimii {Num(rng, 100, 600)} m.",
                $"Am lăsat mașinile în sat și am urcat pe vale {Num(rng, 2, 4)} ore.",
                "Intrarea a fost găsită fără probleme, după descrierea din fișa cavității.",
                "Am pierdut aproape o oră căutând intrarea, ascunsă de vegetația crescută în ultimii ani.",
                "Echipamentul colectiv a fost împărțit pe saci la mașini, după fișa de echipare.",
            ]);
            var entry = rng.Pick(
            [
                $"Prima echipă a intrat la {Clock(rng, 8, 12)}, a doua la o oră distanță.",
                $"Am intrat în subteran la {Clock(rng, 8, 13)}.",
                $"Intrarea în cavitate: ora {Clock(rng, 8, 12)}; ieșirea era planificată înainte de lăsarea întunericului.",
                $"La {Clock(rng, 8, 12)} eram toți echipați la gura cavității.",
                $"Ora de intrare: {Clock(rng, 9, 14)}, cu ora-limită de ieșire anunțată echipei de suprafață.",
            ]);
            lines.Add($"{approach} {entry}");
        }

        // What was done underground.
        var underground = Several(
            rng,
            [
                $"Am echipat prima verticală, de {Num(rng, 8, 45)} m, cu {Num(rng, 2, 6)} amaraje și un deviator.",
                "Corzile fixe lăsate la tura trecută erau în stare bună, dar am înlocuit două carabiniere corodate.",
                $"Până în {first} am mers repede, pe traseul cunoscut.",
                $"În {first} ne-am despărțit: o echipă a continuat spre {second}, cealaltă a început cartarea.",
                $"Trecerea de dinainte de {second} a trebuit lărgită cu dalta ca să treacă sacii.",
                $"Am cartat {N(newMetres)} m de galerie nouă dincolo de {second}, în {De(newLegs, "vize")}.",
                $"Escalada din {first} a cerut {Num(rng, 3, 9)} ancore și a dus într-o galerie suspendată, lungă de circa {Num(rng, 15, 90)} m.",
                $"Apa din sectorul activ era cu {Num(rng, 10, 40)} cm peste nivelul obișnuit, așa că am renunțat la pasajul jos.",
                $"Curentul de aer din {second} se simte clar; l-am urmărit cu bețișoare fumigene până la o fisură impenetrabilă.",
                $"Decolmatarea a înaintat cu aproximativ {Num(rng, 2, 6)} m; am scos {De(rng.Between(15, 60), "găleți")} cu argilă și pietriș.",
                $"Am făcut fotografii în {first}, cu {Num(rng, 2, 4)} blițuri sincronizate.",
                $"Poligonala principală a fost legată de reperul vechi din {first}.",
                $"Am găsit și marcat {Num(rng, 2, 5)} continuări laterale, toate înguste.",
                $"Bazinul adânc de dincolo de {third} a fost traversat cu barca; malul opus continuă cu o galerie ascendentă.",
                $"La baza puțului de {Num(rng, 10, 60)} m am găsit resturile unei echipări vechi, cu spituri ruginite.",
                $"Continuarea de după {second} este foarte îngustă; au trecut doar cei mai subțiri dintre noi.",
                $"Am măsurat temperatura aerului în trei puncte: între {Dec(rng, 60, 79)} și {Dec(rng, 80, 105)} °C.",
                $"Punctul terminal de la tura precedentă a fost depășit cu {Num(rng, 20, 150)} m.",
                "Am luat masa în punctul cald, la adăpost de curent.",
                $"Dincolo de {third}, sifonul era limpede: vizibilitate de câțiva metri, fără continuare deasupra apei.",
                $"Am coborât încă {Num(rng, 2, 4)} puțuri mici, de {Num(rng, 4, 12)} m fiecare, echipate la economie.",
                $"O parte din echipă a rămas în {first} să deseneze secțiunile transversale.",
                "Roca este friabilă pe ultimii metri, iar locul amarajelor a trebuit ales cu grijă.",
                $"În {second} podeaua este acoperită de gururi fragile; am marcat un traseu unic cu bandă.",
                $"Am recuperat {Num(rng, 2, 6)} saci de deșeuri vechi (carbid consumat, baterii, conserve) din {first}.",
                $"Cartarea s-a oprit la un horn care urcă cel puțin {Num(rng, 8, 30)} m.",
                $"Am verificat joncțiunea presupusă cu galeria din {third}: vocea se aude, dar trecerea este colmatată.",
                "Desenul s-a făcut direct pe tabletă, cu verificarea închiderilor la fața locului.",
                $"Mâna curentă de deasupra lacului a fost refăcută cu {Num(rng, 4, 9)} ancore noi.",
                "La întoarcere am curățat traseul de bandă veche și de marcaje inutile.",
            ],
            expedition ? 2 : 3,
            expedition ? 4 : 6);
        lines.Add(string.Join(' ', underground));

        // Results.
        var surveyed = newMetres + rng.Between(20, 520);
        var results = Several(
            rng,
            [
                $"Rezultate: {N(surveyed)} m cartați, dintre care {N(newMetres)} m de galerie nouă.",
                $"Dezvoltarea cartată a cavității crește astfel cu {N(surveyed)} m.",
                $"Denivelarea măsurată până la punctul terminal este de {Num(rng, 12, 320)} m.",
                $"Eroarea de închidere a buclei principale a fost de {Dec(rng, 3, 24)} %.",
                "Datele au fost descărcate și verificate în aceeași seară.",
                "Obiectivul principal a fost atins; cel secundar rămâne pentru tura următoare.",
                "Obiectivul nu a fost atins în întregime, din cauza nivelului apei.",
                $"Au rămas echipate {Num(rng, 2, 5)} verticale, cu corzile ridicate deasupra nivelului de viitură.",
                "Harta la zi va fi încărcată în arhiva clubului după redesenare.",
                $"Am adus la suprafață {Num(rng, 3, 12)} probe de sediment și două probe de apă.",
                $"Au fost făcute {De(rng.Between(40, 260), "fotografii")}, din care o selecție va intra în albumul turei.",
                "Toate semnele de întrebare din sectorul vechi au fost verificate și trecute pe hartă.",
                "Fișa de echipare a fost refăcută de la zero și înlocuiește varianta veche.",
            ],
            2,
            expedition ? 4 : 3);
        lines.Add(string.Join(' ', results));

        // Observations.
        var observations = Several(
            rng,
            [
                $"Temperatura aerului în zona profundă: {Dec(rng, 60, 105)} °C; a apei: {Dec(rng, 55, 95)} °C.",
                $"Am numărat {De(rng.Between(5, 180), "lilieci")} în {first}, fără să ne oprim sub colonie.",
                "Debitul pârâului subteran era vizibil mai mic decât la tura precedentă.",
                "Pe pereți se văd niveluri de spumă lăsate de ultima viitură, la peste doi metri.",
                "Curentul de aer iese din cavitate, puternic la intrare și abia simțit în profunzime.",
                "Am observat coleoptere și colembole pe resturile de lemn din galeria de intrare.",
                $"În {second} am găsit oase, probabil de urs de cavernă; nu au fost atinse.",
                "Formațiunile din sala mare sunt intacte; nu am văzut urme recente de vizitare.",
                "La intrare am găsit urme proaspete de vizitare și resturi de foc.",
                "Aerul a fost bun peste tot; nimeni nu a simțit lipsă de oxigen sau dioxid de carbon în exces.",
                "Picurările sunt abundente în toată zona de sub dolină.",
                "Argila din laminor păstrează amprentele cizmelor de la explorările vechi.",
                "Apa era tulbure în aval de confluență, semn că în amonte se lucrează sau a plouat.",
            ],
            1,
            2);
        lines.Add(string.Join(' ', observations));

        // The way out, and what went wrong.
        if (!expedition)
        {
            var exit = rng.Pick(
            [
                $"Ultimul om a ieșit la {Clock(rng, 17, 23)}, după {De(rng.Between(6, 14), "ore")} petrecute în subteran.",
                $"Am ieșit la suprafață la {Clock(rng, 16, 22)}, uzi, dar în grafic.",
                $"Ieșirea s-a făcut eșalonat, între {Clock(rng, 17, 21)} și miezul nopții.",
                $"Dezechiparea a durat {Num(rng, 2, 4)} ore; toți sacii erau afară la {Clock(rng, 18, 23)}.",
                $"La {Clock(rng, 17, 22)} toată lumea era la mașini, cu echipamentul numărat.",
            ]);
            lines.Add($"{exit} {rng.Pick(Incidents)}");
        }
        else
        {
            lines.Add($"Bilanțul taberei: {N(surveyed + rng.Between(100, 1400))} m cartați în total, {Num(rng, 2, 9)} cavități noi înregistrate și {Num(rng, 2, 12)} revizitate. {rng.Pick(Incidents)}");
        }

        // Next steps.
        var next = Several(
            rng,
            [
                $"Pentru tura următoare: continuarea cartării dincolo de {second}.",
                "Trebuie adusă o coardă de cel puțin 60 m pentru puțul nou.",
                "Rămâne de escaladat hornul din sala terminală.",
                "Decolmatarea merită continuată: curentul de aer este promițător.",
                "Propunem o tură de două zile, cu bivuac subteran.",
                "Harta trebuie redesenată și comparată cu varianta veche.",
                "Sifonul ar merita o scufundare de recunoaștere.",
                "Amarajele vechi din puțul de intrare trebuie înlocuite complet.",
                "Ar fi utilă o trasare cu fluoresceină pentru a confirma legătura cu izbucul din vale.",
                "Următoarea tură ar trebui făcută la ape mici.",
                "Rămâne de făcut profilul longitudinal al galeriei principale.",
                "Propunem montarea unui termometru cu înregistrare în zona profundă.",
                "Corzile lăsate în cavitate trebuie verificate cel târziu peste un an.",
                "De discutat în ședință: cine preia desenul final al hărții.",
                $"Continuările laterale din {third} sunt încă nevăzute de nimeni.",
            ],
            1,
            3);
        lines.Add(string.Join(' ', next));

        lines.Add(rng.Pick(
        [
            $"Raport întocmit de {leader}.",
            $"A consemnat: {leader}.",
            $"Întocmit pe baza notelor de teren ale echipei ({y}).",
            "Mulțumim tuturor celor care au cărat saci.",
            "Mulțumim gazdelor din sat pentru ceaiul cald de la întoarcere.",
            $"Notele de teren, fotografiile și datele de cartare se găsesc în arhiva clubului, la anul {y}.",
        ]));
        return lines;
    }

    private static string Team(TestDataRng rng, IReadOnlyList<string> people, string leader)
    {
        var list = JoinNames(people, 9);

        // Two different people where there are two, so nobody both rigs and draws in one sentence.
        var oneIndex = people.Count > 0 ? rng.Next(people.Count) : -1;
        var one = oneIndex >= 0 ? people[oneIndex] : "unul dintre colegi";
        var other = people.Count > 1 ? people[(oneIndex + 1 + rng.Next(people.Count - 1)) % people.Count] : "un coleg";
        var roster = people.Count switch
        {
            0 => $"Echipa a fost formată din {Num(rng, 3, 8)} membri ai clubului.",
            1 => $"Tura a fost făcută de {people[0]}, cu sprijin de la suprafață din partea colegilor de club.",
            _ => rng.Pick(
            [
                $"Echipa: {list}.",
                $"Au participat {list}.",
                $"Am fost {N(people.Count)}: {list}.",
                $"La tură au luat parte {list}; conducător de tură a fost {leader}.",
                $"Componența echipei: {list}.",
            ]),
        };
        var roles = rng.Pick(
        [
            $"{UpperFirst(leader)} a condus tura și a ținut carnetul topo.",
            $"De echipare s-a ocupat {one}, iar de desen {other}.",
            $"{UpperFirst(one)} a citit instrumentele, iar restul echipei a cărat sacii.",
            "Rolurile s-au împărțit la intrare: echipare, cartare, fotografie.",
            "Doi dintre participanți au fost pentru prima dată într-o cavitate verticală.",
            "Echipa de suprafață a asigurat legătura și a pregătit masa caldă.",
            "Toți participanții au avut asigurarea la zi și echipament individual complet.",
            $"{UpperFirst(other)} a răspuns de fotografie, cu două blițuri și un trepied mic.",
            "Fiecare a avut un sac de transport și o sarcină precisă, stabilită din ajun.",
            $"Fișa de echipare a fost ținută la zi de {one}.",
        ]);
        return $"{roster} {roles}";
    }

    private static List<string> SurveyNotes(TestDataRng rng, string cave, string massif, int year, IReadOnlyList<string> people)
    {
        var lines = new List<string>
        {
            $"Note de cartare — {cave}, {massif}, {N(year)}.",
            rng.Pick(
            [
                "Instrumente: telemetru laser cu busolă și clinometru electronic, calibrat în dimineața turei.",
                "Instrumente: busolă și clinometru optic, ruletă de 30 m.",
                "Instrumente: telemetru laser și tabletă de teren; desen direct la scară.",
                "Instrumente: două telemetre laser, cu citiri duble pentru fiecare viză.",
                "Instrumente: telemetru laser cu busolă integrată; carnet clasic, cu creion.",
            ]),
            people.Count > 0
                ? $"Echipa de cartare: {JoinNames(people, 6)}."
                : "Echipa de cartare: trei persoane (instrumente, carnet, vârf de viză).",
        };

        lines.Add(string.Join(' ', Several(
            rng,
            [
                "Vizele s-au luat dus-întors pe poligonala principală; diferențele de peste 2° au fost repetate.",
                "Stațiile au fost marcate cu ojă roșie, din cinci în cinci.",
                "Stațiile nu au fost marcate permanent, cu excepția reperelor de la intrare și de la joncțiuni.",
                "Declinația magnetică nu a fost aplicată în teren; se corectează la prelucrare.",
                "Secțiunile transversale s-au desenat la fiecare a treia stație.",
                "Calibrarea a fost verificată la intrare, pe o viză de control dus-întors.",
                "Lateralele (stânga, dreapta, sus, jos) s-au măsurat la fiecare stație.",
                "Desenul s-a făcut la scara 1:200, cu detalii la 1:100 pentru sălile cu formațiuni.",
                "Vizele mai lungi de 20 m au fost evitate, cu două excepții în sala mare.",
                "Carnetul a fost fotografiat pagină cu pagină la ieșire, înainte de a apuca să se ude.",
            ],
            2,
            4)));

        // The sectors surveyed, one line each, numbered station to station so the lines add up.
        var station = rng.Between(0, 40);
        var totalShots = 0;
        var totalLength = 0;
        var sectors = rng.Between(3, 7);
        var sectorNames = new List<string>();
        for (var s = 0; s < sectors; s++)
        {
            var name = ChamberName(rng);
            sectorNames.Add(name);
            var shots = rng.Between(4, 28);
            var length = shots * rng.Between(3, 9);
            lines.Add($"Sectorul {name}: {De(shots, "vize")}, {N(length)} m, de la stația {N(station)} la stația {N(station + shots)}; {rng.Pick(SectorRemarks)}.");
            station += shots;
            totalShots += shots;
            totalLength += length;
        }

        var samples = rng.Between(2, 5);
        var from = rng.Between(1, Math.Max(1, station - samples - 1));
        lines.Add("Vize de control:");
        for (var i = 0; i < samples; i++)
        {
            var sign = rng.Chance(0.5) ? "−" : "+";
            lines.Add($"Viza {N(from + i)}–{N(from + i + 1)}: {Dec(rng, 21, 189)} m, azimut {Num(rng, 0, 359)}°, înclinație {sign}{Num(rng, 0, 62)}°.");
        }

        var down = rng.Between(5, 180);
        var up = rng.Between(0, 45);
        lines.Add($"Eroare de închidere pe bucla principală: {Dec(rng, 2, 24)} %. Total: {De(totalShots, "vize")}, {N(totalLength)} m dezvoltare cartată, denivelare {N(down + up)} m (−{N(down)} / +{N(up)}).");

        lines.Add("Semne de întrebare:");
        var leads = rng.Between(2, Math.Min(4, sectorNames.Count));
        for (var i = 0; i < leads; i++)
        {
            lines.Add($"— {sectorNames[i]}: {rng.Pick(Leads)}.");
        }

        lines.Add(string.Join(' ', Several(
            rng,
            [
                "Datele brute sunt în fișierul de cartare atașat; prelucrarea se face după corecția de declinație.",
                "De redesenat planul și profilul desfășurat; schițele din carnet sunt lizibile.",
                "Numerotarea stațiilor continuă seria de la tura precedentă.",
                "Atenție: câteva stații au fost renumerotate față de carnetul vechi; tabelul de corespondență este pe ultima pagină.",
                "Poziția intrării se ia din fișa cavității, nu din aceste note.",
                "Secțiunile din sala mare sunt estimate; tavanul nu a putut fi atins cu telemetrul din toate punctele.",
                "Sectoarele ude au fost desenate din memorie, imediat după ieșire.",
            ],
            1,
            3)));
        return lines;
    }

    private static List<string> Permit(TestDataRng rng, string cave, string massif, int year, IReadOnlyList<string> people)
    {
        var y = N(year);
        var issuer = rng.Pick(Issuers);
        var lines = new List<string>
        {
            $"AUTORIZAȚIE DE ACCES nr. {Num(rng, 1, 380)}/{y}",
            rng.Pick(
            [
                $"Autorizație de acces în {cave} ({massif}), emisă de {issuer} în temeiul regulamentului de vizitare și al planului de management în vigoare.",
                $"Prezenta autorizație de acces este emisă de {issuer}, ca urmare a cererii înregistrate cu nr. {Num(rng, 1, 900)} din {y}, și privește cavitatea {cave} din {massif}.",
                $"Autorizație de acces emisă de {issuer} pentru {cave}, {massif}, potrivit regulamentului ariei protejate și măsurilor de conservare stabilite pentru cavitate.",
                $"În urma analizei cererii depuse în {y}, se eliberează prezenta autorizație de acces pentru {cave} ({massif}), emisă de {issuer}.",
            ]),
        };

        lines.Add(people.Count switch
        {
            0 => $"Se autorizează accesul unei echipe de cel mult {Num(rng, 4, 12)} persoane, nominalizate în cererea anexată.",
            1 => $"Se autorizează accesul echipei conduse de {people[0]}, care răspunde de respectarea condițiilor de mai jos.",
            _ => rng.Pick(
            [
                $"Se autorizează accesul următoarelor persoane: {JoinNames(people, 12)}.",
                $"Titulari: {JoinNames(people, 12)}. Conducătorul echipei, {people[0]}, răspunde de respectarea condițiilor de mai jos.",
                $"Echipa autorizată: {JoinNames(people, 12)}. Orice schimbare în componență se anunță în scris înainte de intrare.",
            ]),
        });

        lines.Add($"Scopul accesului: {rng.Pick(PermitPurposes)}. {rng.Pick(
        [
            "Alte activități decât cele menționate nu fac obiectul prezentei autorizații.",
            "Activitatea se desfășoară potrivit temei de lucru anexate la cerere.",
            "Tema de lucru și lista de echipament au fost depuse odată cu cererea.",
            "Zonele de lucru sunt cele indicate pe harta anexată la cerere.",
        ])}");

        lines.Add(rng.Pick(
        [
            $"Autorizația este valabilă pentru {De(rng.Between(2, 30), "zile")} de activitate în cursul anului {y}, pentru cel mult {Num(rng, 4, 12)} persoane aflate simultan în subteran.",
            $"Valabilitate: anul {y}, cu anunțarea fiecărei intrări cu cel puțin {Num(rng, 2, 7)} zile înainte.",
            $"Autorizația este valabilă pe durata anului {y} și nu se prelungește automat; pentru anul următor se depune o cerere nouă.",
            $"Valabilitate: o singură campanie de cel mult {De(rng.Between(3, 21), "zile")}, în cursul anului {y}.",
        ]));

        lines.Add("Condiții:");
        var conditions = Several(rng, PermitConditions, 5, 8);
        for (var i = 0; i < conditions.Count; i++)
        {
            lines.Add($"{N(i + 1)}. {conditions[i]}");
        }

        lines.Add($"În termen de {De(rng.Pick(ReportDays), "zile")} de la încheierea activității, titularul transmite emitentului un raport cu rezultatele obținute, harta actualizată și fotografiile relevante.");
        lines.Add(rng.Pick(
        [
            "Nerespectarea condițiilor atrage retragerea autorizației și refuzul cererilor viitoare.",
            "Autorizația poate fi suspendată oricând, dacă starea cavității sau a faunei o cere.",
            "Prezenta autorizație nu ține locul acordului proprietarului terenului, acolo unde acesta este necesar.",
            "Autorizația se prezintă la cerere personalului de teren al emitentului.",
        ]));
        lines.Add($"Emitent: {issuer}. Semnătura și ștampila se află pe exemplarul tipărit. Contact: {rng.Pick(ContactAddresses)}.");
        return lines;
    }

    private static List<string> Article(TestDataRng rng, string cave, string massif, int year, IReadOnlyList<string> people)
    {
        var y = N(year);
        var topics = Several(rng, ArticleTopics, 2, 3);
        var lines = new List<string>
        {
            $"Rezumat. Lucrarea prezintă obiectivul {cave} din {massif}: {JoinNames(topics, 3)}, pe baza observațiilor făcute până în {y}. {rng.Pick(
            [
                "Sunt discutate pe scurt și perspectivele de explorare.",
                "Textul însoțește harta cavității și nu o înlocuiește.",
                "Concluziile sunt preliminare și vor fi revăzute după campania următoare.",
                "Datele provin din notele de teren ale mai multor echipe.",
            ])}",
        };

        lines.Add($"Localizare. {rng.Pick(
        [
            $"Cavitatea se deschide în calcare masive, pe versantul unei văi din {massif}, într-o zonă cu doline și lapiezuri.",
            $"{cave} face parte dintr-un grup de cavități aliniate de-a lungul unei fracturi majore din {massif}.",
            "Intrarea se află la contactul dintre calcare și rocile impermeabile, acolo unde pârâul de suprafață se pierde în subteran.",
            $"Zona carstică din jurul obiectivului ({massif}) este un platou cu drenaj în întregime subteran.",
            $"Obiectivul se află în partea înaltă a zonei carstice din {massif}, departe de drumurile umblate.",
        ])} {rng.Pick(
        [
            "Accesul se face pe o potecă nemarcată, iar poziția exactă a intrării nu este dată aici, din motive de protecție.",
            "Relieful de suprafață trădează traseul galeriilor: un șir de doline urmează aceeași direcție.",
            "Pădurea acoperă întregul bazin de recepție, ceea ce explică apa limpede și sedimentele fine.",
            "În apropiere sunt cunoscute mai multe cavități mici, fără legătură dovedită cu aceasta.",
        ])}");

        var back = rng.Between(4, 35);
        lines.Add($"Istoricul explorărilor. {string.Join(' ', Several(
            rng,
            [
                $"Primele explorări consemnate în arhiva clubului sunt din {N(year - back)}; harta de atunci acoperea doar galeria de intrare.",
                $"Între {N(year - rng.Between(1, Math.Max(1, back - 1)))} și {y} cavitatea a fost recartată integral, cu instrumente digitale.",
                "Explorările s-au oprit multă vreme la primul sifon; depășirea lui a deschis sectorul din amonte.",
                $"Localnicii cunosc intrarea de generații, însă explorarea sistematică a început abia cu {De(back, "ani")} înainte de {y}.",
                $"Până în {y} au fost organizate {De(rng.Between(4, 60), "ture")} de explorare și de cartare.",
                "Fiecare campanie a adăugat câte puțin, fără descoperiri spectaculoase, dar cu o hartă tot mai sigură.",
            ],
            2,
            3))}");

        lines.Add($"Morfologie. {string.Join(' ', Several(
            rng,
            [
                $"Galeria principală are secțiune de conductă forțată, cu diametrul de {Num(rng, 2, 6)} m, retușată ulterior de curgerea liberă.",
                "Profilul în gaură de cheie arată două faze de evoluție: una freatică și una vadoasă.",
                $"Etajul superior, fosil, se află la {Num(rng, 15, 70)} m deasupra activului și păstrează sedimente vechi.",
                $"Verticalele însumează {Num(rng, 40, 260)} m și urmează o singură fractură, orientată nord-vest – sud-est.",
                "Sălile mari s-au format prin prăbușiri la intersecția a două sisteme de fracturi.",
                "Lingurițele de coroziune de pe pereți indică o curgere veche dinspre intrare spre interior.",
                $"Meandrele au înălțimi de până la {Num(rng, 6, 25)} m și lățimi care rareori depășesc un metru.",
                "Nivelurile de eroziune de pe pereți pot fi urmărite pe sute de metri.",
                $"Sectorul numit {ChamberName(rng)} este cel mai larg din cavitate și singurul cu tavan plan, pe față de strat.",
            ],
            2,
            4))}");

        lines.Add($"Hidrologie. {string.Join(' ', Several(
            rng,
            [
                $"Pârâul subteran are un debit de {Num(rng, 2, 80)} l/s la ape mici și crește de zeci de ori la viituri.",
                "Trasările cu fluoresceină au arătat legătura cu izbucul din vale, la câteva zile de la injectare.",
                "Sifonul terminal marchează nivelul actual al zonei saturate.",
                "Sectorul fosil primește apă doar din picurări, concentrate sub dolinele de la suprafață.",
                "La viituri, pasajele joase se închid complet în mai puțin de o oră.",
                "Afluenții din stânga aduc apă mai rece decât cursul principal, semn al unui traseu subteran scurt.",
            ],
            1,
            2))}");

        lines.Add($"Depozite și speleoteme. {string.Join(' ', Several(
            rng,
            [
                "Umplutura de argilă și pietriș ajunge pe alocuri până la tavan și ascunde probabil continuări.",
                "Speleotemele sunt concentrate în etajul fosil: coloane, draperii și cruste de calcit.",
                "Au fost observate cristale de aragonit și excentrite, rare în restul masivului.",
                "Depozitele cu oase de urs de cavernă nu au fost încă studiate sistematic.",
                "Gururile active din galeria mediană formează trepte de câțiva decimetri.",
                "Montmilchul acoperă pereții pe zeci de metri în zona cu curent slab de aer.",
                $"Temperatura aerului în zona profundă este stabilă, în jur de {Dec(rng, 60, 105)} grade Celsius.",
                "Curentul de aer își schimbă sensul între sezonul rece și cel cald, semn al unei a doua intrări.",
            ],
            1,
            3))}");

        lines.Add($"Concluzii. {rng.Pick(
        [
            "Cavitatea rămâne un obiectiv deschis: cel puțin trei continuări nu au fost încă verificate.",
            "Datele adunate susțin ipoteza unui sistem mai mare, din care se cunoaște doar o parte.",
            "Protecția cavității depinde de păstrarea discreției asupra localizării și de limitarea vizitelor.",
            "Recomandăm continuarea monitorizării și republicarea hărții după fiecare campanie.",
            "Explorarea este departe de a fi încheiată, iar harta actuală trebuie citită ca o etapă.",
        ])}");

        var authors = people.Count > 0 ? $"Autori: {JoinNames(people, 5)}. " : string.Empty;
        lines.Add($"{authors}Surse: rapoartele de tură și carnetele topografice din arhiva clubului, până în {y}; harta cavității, scara 1:{rng.Pick(MapScales)}.");
        return lines;
    }

    private static List<string> Inventory(TestDataRng rng, string place, string massif, int year, IReadOnlyList<string> people)
    {
        var y = N(year);
        var diameter = rng.Pick(RopeDiameters);
        var lines = new List<string>
        {
            rng.Pick(
            [
                $"Inventar de echipament colectiv — {place}, {y}.",
                $"Lista materialelor pregătite pentru {place} ({massif}), {y}.",
                $"Evidența echipamentului colectiv folosit la {place}, {massif}, în {y}.",
            ]),
            rng.Pick(
            [
                "Verificat bucată cu bucată; materialele scoase din uz sunt trecute separat, la sfârșit.",
                "Cantitățile sunt cele numărate la magazie, nu cele din inventarul precedent.",
                "Lista urmează ordinea rafturilor din magazie, ca să poată fi verificată ușor.",
                "Fiecare coardă are etichetă cu anul fabricației și lungimea măsurată după spălare.",
            ]),
            "Corzi și cordeline:",
        };
        lines.AddRange(Several(
            rng,
            [
                $"Coardă statică {diameter} mm — {Num(rng, 2, 6)} × {N(rng.Pick(RopeLengths))} m",
                $"Coardă statică {rng.Pick(RopeDiameters)} mm — {Num(rng, 1, 4)} × {N(rng.Pick(RopeLengths))} m",
                $"Coardă statică 9 mm (ușoară, pentru explorare) — {Num(rng, 1, 3)} × {N(rng.Pick(RopeLengths))} m",
                $"Coardă dinamică 9,8 mm — {Num(rng, 1, 3)} × {N(rng.Pick(DynamicLengths))} m",
                $"Cordelină 6 mm — {Num(rng, 20, 80)} m",
                $"Cordelină 7 mm pentru deviatoare — {Num(rng, 10, 40)} m",
                $"Chingă tubulară 26 mm — {Num(rng, 10, 50)} m",
                $"Bucle de chingă cusute, 120 cm — {Num(rng, 6, 24)} buc.",
                $"Protecții de coardă — {Num(rng, 6, 20)} buc.",
            ],
            3,
            6));

        lines.Add("Amaraje și metal:");
        lines.AddRange(Several(
            rng,
            [
                $"Carabiniere cu siguranță — {Num(rng, 20, 80)} buc.",
                $"Carabiniere simple din oțel — {Num(rng, 10, 40)} buc.",
                $"Plachete cu ureche — {Num(rng, 20, 90)} buc.",
                $"Spituri (ancore autoforante) M8 — {Num(rng, 30, 120)} buc.",
                $"Ancore expandabile inox M8 × 70 — {Num(rng, 20, 100)} buc.",
                $"Ancore chimice (fiole) — {Num(rng, 6, 24)} buc.",
                $"Mașină de găurit cu acumulator — {Num(rng, 1, 3)} buc.",
                $"Acumulatori de rezervă — {Num(rng, 2, 6)} buc.",
                $"Burghie de 8 mm și de 10 mm — {Num(rng, 4, 12)} buc.",
                $"Ciocan de pitonat — {Num(rng, 2, 5)} buc.",
                $"Cheie fixă de 13 mm — {Num(rng, 3, 8)} buc.",
                $"Scăriță speo din cablu — {Num(rng, 1, 3)} × 10 m",
            ],
            3,
            7));

        lines.Add("Echipament individual și iluminat:");
        lines.AddRange(Several(
            rng,
            [
                $"Căști — {Num(rng, 6, 20)} buc.",
                $"Hamuri speo complete (coborâtor, blocatoare, lonje) — {Num(rng, 4, 12)} seturi",
                $"Combinezoane de împrumut pentru începători — {Num(rng, 4, 10)} buc.",
                $"Lămpi frontale de rezervă — {Num(rng, 3, 10)} buc.",
                $"Lămpi cu carbid (de colecție, funcționale) — {Num(rng, 1, 4)} buc.",
                $"Saci de transport de 25 l și de 40 l — {Num(rng, 6, 20)} buc.",
                $"Costume de neopren — {Num(rng, 2, 6)} buc.",
                $"Cizme de cauciuc, mărimi diferite — {Num(rng, 4, 12)} perechi",
                $"Bidoane etanșe de 6 l — {Num(rng, 6, 20)} buc.",
            ],
            3,
            6));

        lines.Add("Topografie și documentare:");
        lines.AddRange(Several(
            rng,
            [
                $"Telemetru laser cu busolă și clinometru (calibrat) — {Num(rng, 1, 3)} buc.",
                "Busolă și clinometru optic — 1 set",
                $"Ruletă de 30 m — {Num(rng, 1, 3)} buc.",
                $"Carnete topo rezistente la apă — {Num(rng, 4, 15)} buc.",
                "Tabletă de teren în carcasă etanșă — 1 buc.",
                $"Blițuri cu declanșare la distanță — {Num(rng, 2, 5)} buc.",
                $"Termometru digital cu sondă — {Num(rng, 1, 3)} buc.",
                $"Fluoresceină (trasor) — {Num(rng, 1, 4)} kg",
                $"Fluocaptori cu cărbune activ — {Num(rng, 8, 30)} buc.",
                $"Capcane cu momeală pentru nevertebrate — {Num(rng, 10, 30)} buc.",
                $"Bandă de marcaj — {Num(rng, 2, 8)} role",
            ],
            3,
            6));

        lines.Add("Tabără și siguranță:");
        lines.AddRange(Several(
            rng,
            [
                $"Truse de prim ajutor — {Num(rng, 2, 5)} buc.",
                $"Folii de supraviețuire — {Num(rng, 10, 30)} buc.",
                "Punct cald (cort de supraviețuire) — 1 buc.",
                "Targă de salvare speo — 1 buc.",
                $"Telefon speo cu fir — 1 set, {N(rng.Pick(CableLengths))} m de cablu",
                $"Corturi de tabără — {Num(rng, 2, 6)} buc.",
                $"Arzătoare cu gaz — {Num(rng, 2, 4)} buc.",
                $"Butelii de gaz — {Num(rng, 4, 12)} buc.",
                "Barcă pneumatică — 1 buc.",
                $"Prelată mare pentru bucătăria de tabără — {Num(rng, 1, 2)} buc.",
            ],
            3,
            6));

        lines.Add(string.Join(' ', Several(
            rng,
            [
                $"Scoase din uz: {Num(rng, 2, 4)} corzi (uzură la manta) și {Num(rng, 2, 9)} carabiniere (joc la închizătoare).",
                "Lipsesc două plachete față de inventarul precedent.",
                "De cumpărat: ancore inox, acumulatori, bandă de marcaj.",
                "Corzile mai vechi de zece ani au fost tăiate și păstrate doar pentru transport de saci.",
                "Echipamentul împrumutat cursanților a fost returnat integral.",
                $"Coarda de {diameter} mm folosită la ultima tură trebuie spălată și măsurată din nou.",
                "Trusele de prim ajutor au fost completate; termenele de valabilitate sunt notate pe capac.",
            ],
            2,
            3)));
        lines.Add($"Verificat de {Someone(rng, people, "responsabilul cu materialele")}, {y}. {rng.Pick(
        [
            "Următoarea verificare: înainte de prima tură verticală a anului viitor.",
            "Inventarul se reface după fiecare tabără.",
            "Orice lipsă constatată la predare se trece în caietul magaziei.",
            "Materialele se predau spălate și uscate.",
        ])}");
        return lines;
    }

    private static List<string> BiologyNote(TestDataRng rng, string cave, string massif, int year, IReadOnlyList<string> people)
    {
        var y = N(year);
        var lines = new List<string>
        {
            $"Notă biospeologică — {cave}, {massif}, {y}.",
            string.Join(' ', Several(
                rng,
                [
                    $"Observațiile au fost făcute în cursul unei singure vizite, de {Num(rng, 3, 7)} ore, fără capturare și fără atingerea animalelor.",
                    "Numărătoarea s-a făcut vizual, cu lumină slabă, de către doi observatori, independent.",
                    "Vizita a urmat traseul obișnuit de monitorizare, cu opriri în punctele fixe stabilite anterior.",
                    "Ciorchinii de lilieci au fost fotografiați, pentru numărare ulterioară pe imagine.",
                    "S-a mers în liniște, pe lângă peretele opus coloniei, fără oprire sub ea.",
                ],
                2,
                3)),
            "Determinările s-au făcut la nivel de specie numai acolo unde identificarea vizuală este sigură; restul sunt date la nivel de gen sau de grup.",
            people.Count > 0 ? $"Observatori: {JoinNames(people, 5)}." : "Observatori: doi membri ai clubului.",
            "Lilieci:",
        };

        foreach (var species in Several(rng, BatSpecies, 2, 4))
        {
            lines.Add($"— {species}: {De(rng.Between(2, 420), "exemplare")}, în {ChamberName(rng)}.");
        }

        lines.Add("Nevertebrate:");
        foreach (var taxon in Several(rng, Invertebrates, 3, 5))
        {
            lines.Add($"— {taxon}: {rng.Pick(Abundance)}, {rng.Pick(Habitats)}.");
        }

        lines.Add($"Temperatura aerului: {Dec(rng, 60, 110)} °C; umiditate relativă: {Num(rng, 90, 99)} %.");
        lines.Add(string.Join(' ', Several(
            rng,
            [
                "Depozitul de guano din sala coloniei este activ și are o grosime de câțiva decimetri.",
                "Nu au fost observate semne de deranj recent.",
                "La intrare au fost găsite urme de foc; recomandăm montarea unui panou informativ.",
                "Colonia pare stabilă față de numărătoarea precedentă.",
                "Efectivul este mai mic decât la numărătoarea precedentă; diferența poate veni din ora vizitei.",
                "Câțiva indivizi purtau inele; codurile nu au putut fi citite fără manipulare.",
                "Au fost lăsate trei capcane cu momeală, care vor fi ridicate la vizita următoare.",
                "Pe guano trăiește o faună bogată de acarieni și colembole, neprelevată de data aceasta.",
            ],
            2,
            3)));
        lines.Add(string.Join(' ', Several(
            rng,
            [
                "Recomandăm evitarea vizitelor în sala coloniei în perioada de maternitate și în cea de hibernare.",
                "Recomandăm repetarea numărătorii în aceleași puncte, la același interval.",
                "Probele colectate vor fi determinate de un specialist; rezultatele se adaugă la această notă.",
                "Traseul de vizitare ar trebui deviat pe lângă peretele opus coloniei.",
                "Fotografierea cu bliț în sala coloniei ar trebui interzisă prin regulamentul de vizitare.",
            ],
            1,
            2)));
        lines.Add($"Notă întocmită de {Someone(rng, people, "echipa de monitorizare")}, {y}.");
        return lines;
    }

    private static List<string> MeetingMinutes(TestDataRng rng, string place, string massif, int year, IReadOnlyList<string> people)
    {
        var y = N(year);
        var keeper = Someone(rng, people, "secretarul clubului");
        var lines = new List<string>
        {
            rng.Pick(
            [
                $"Proces-verbal al ședinței de club din {y}, privind activitatea de la {place} ({massif}).",
                $"Minuta ședinței de club din {y}; tema principală: {place}, {massif}.",
                $"Proces-verbal încheiat în {y}, la ședința de planificare a lucrului de la {place} ({massif}).",
            ]),
            people.Count > 0
                ? $"Prezenți: {JoinNames(people, 8)}, alături de alți {Num(rng, 3, 14)} membri. Cvorumul a fost întrunit."
                : $"Prezenți: {De(rng.Between(7, 26), "membri")} cu drept de vot; cvorumul a fost întrunit.",
            $"Ședința a început la ora {Clock(rng, 18, 19)}.",
            "Ordinea de zi:",
        };

        (string Item, string[] Notes)[] agenda =
        [
            ($"Planificarea turei la {place}",
            [
                "S-au discutat perioada, numărul de participanți și lista de materiale.",
                "S-a propus o tură de două zile, cu două echipe.",
                "Rămâne de confirmat dacă drumul forestier este practicabil.",
            ]),
            ("Starea echipamentului colectiv",
            [
                "Trei corzi au fost scoase din uz după ultima verificare.",
                "Inventarul este la zi; lipsesc câteva carabiniere împrumutate.",
                "S-a propus cumpărarea a două corzi de 60 m.",
            ]),
            ("Raportul financiar",
            [
                "Cotizațiile sunt plătite de aproximativ două treimi dintre membri.",
                "Cheltuielile cu tabăra au depășit ușor bugetul.",
                "Soldul permite cumpărarea echipamentului propus.",
            ]),
            ("Cursul de inițiere",
            [
                $"S-au înscris {De(rng.Between(6, 28), "cursanți")}; mai este nevoie de doi instructori la ieșirea practică.",
                "Programa rămâne cea de anul trecut, cu o ședință în plus de tehnică verticală.",
                "Echipamentul de împrumut ajunge pentru cel mult zece cursanți odată.",
            ]),
            ("Tabăra de explorare",
            [
                $"Locul taberei rămâne cel de anul trecut, în {massif}.",
                "Înscrierile se fac până la ședința următoare, cu avans pentru mâncare.",
                "Se caută un al doilea vehicul pentru transportul materialelor.",
            ]),
            ("Arhiva de hărți și rapoarte",
            [
                "Rapoartele de tură din ultimul an sunt încărcate doar pe jumătate.",
                "Hărțile vechi vor fi scanate până la sfârșitul anului.",
                "S-a cerut ca fiecare raport să aibă lista participanților și orele de intrare și de ieșire.",
            ]),
            ("Autorizații de acces",
            [
                "Cererea către custode a fost depusă; răspunsul este așteptat în două săptămâni.",
                "Raportul datorat pentru autorizația precedentă nu a fost încă trimis.",
                "S-a reamintit că fără autorizație nu se intră, oricât de aproape ar fi tabăra.",
            ]),
            ("Exercițiul de salvare",
            [
                "Exercițiul se va face într-o cavitate ușoară, cu targa și cu telefonul speo.",
                $"S-au anunțat {De(rng.Between(5, 22), "participanți")}; rolurile se împart cu o săptămână înainte.",
                "Trusele de prim ajutor trebuie completate până atunci.",
            ]),
            ("Primirea de membri noi",
            [
                $"Au fost prezentate {Num(rng, 2, 7)} cereri de înscriere; toate au fost aprobate.",
                "Membrii noi primesc un îndrumător pentru primul an.",
                "S-a discutat perioada de probă și condițiile de participare la turele verticale.",
            ]),
            ("Participarea la simpozionul anual",
            [
                "Clubul va prezenta două comunicări și o expoziție de hărți.",
                "Rezumatele se trimit până la termenul anunțat de organizatori.",
                "Transportul se face cu mașinile membrilor, cu împărțirea cheltuielilor.",
            ]),
            ("Colaborarea cu cluburile vecine",
            [
                "S-a primit o invitație la o tabără comună; răspunsul se dă după stabilirea calendarului.",
                "Datele de cartare din zona de graniță dintre cluburi vor fi puse în comun.",
                "S-a propus un schimb de experiență pe tehnici de decolmatare.",
            ]),
            ("Magazia și cabana",
            [
                "Magazia trebuie reorganizată; rafturile de corzi sunt neîncăpătoare.",
                "Curățenia la cabană se face prin rotație, după lista afișată.",
                "Cheia magaziei are acum două copii, la responsabilul de materiale și la președinte.",
            ]),
            ($"Stadiul cartării la {place}",
            [
                "Planul este desenat pe trei sferturi; profilul lipsește încă.",
                "Datele ultimei ture au o eroare de închidere prea mare și trebuie verificate.",
                "Harta finală ar putea fi gata până la simpozion, dacă mai are loc o tură.",
            ]),
            ("Pagina clubului",
            [
                "Calendarul turelor va fi ținut la zi de un singur om, ca să nu mai apară date diferite.",
                "Fotografiile se publică numai cu acordul celor care apar în ele.",
                "Localizarea cavităților nu se publică; s-a reamintit regula.",
            ]),
        ];

        var chosen = Several(rng, agenda, 4, 6);
        for (var i = 0; i < chosen.Count; i++)
        {
            lines.Add($"{N(i + 1)}. {chosen[i].Item}");
        }

        for (var i = 0; i < chosen.Count; i++)
        {
            var notes = string.Join(' ', Several(rng, chosen[i].Notes, 1, 2));
            var votesFor = rng.Between(6, 22);
            var abstentions = rng.Between(0, 4) switch
            {
                0 => "fără abțineri",
                1 => "o abținere",
                var several => $"{N(several)} abțineri",
            };
            var decision = rng.Pick(
            [
                $"Hotărâre: se aprobă, cu {De(votesFor, "voturi")} pentru, {abstentions}.",
                "Hotărâre: se amână pentru ședința următoare.",
                $"Responsabil: {Someone(rng, people, "un membru al comitetului")}; termen: ședința următoare.",
                "S-a aprobat în unanimitate.",
                "Nu s-a luat o hotărâre; subiectul rămâne deschis.",
                $"Se ocupă {Someone(rng, people, "responsabilul cu materialele")}, care va reveni cu un deviz.",
                "Propunerea a fost respinsă; se păstrează varianta actuală.",
                "S-a luat act; nu este nevoie de vot.",
            ]);
            lines.Add($"Punctul {N(i + 1)} — {chosen[i].Item}. {notes} {decision}");
        }

        lines.Add($"Diverse. {string.Join(' ', Several(
            rng,
            [
                "S-a amintit că sacii de transport se spală înainte de a fi predați la magazie.",
                "S-a anunțat data următoarei ședințe și s-a cerut punctualitate.",
                "Un membru a propus o seară de proiecții cu fotografii din arhivă.",
                "S-a mulțumit celor care au ajutat la mutarea magaziei.",
                "S-a reamintit că rapoartele de tură se predau în cel mult două săptămâni.",
                "S-a cerut ca echipamentul împrumutat să fie trecut în caiet, cu nume și dată.",
            ],
            1,
            2))}");
        lines.Add($"Ședința s-a încheiat la ora {Clock(rng, 20, 22)}. A consemnat: {keeper}.");
        return lines;
    }

    // ---------------------------------------------------------------------------------------
    // Captions, comments, inner place names
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// A photograph's caption. With a <paramref name="chamber"/> it is a picture from inside, of a
    /// formation or of people at work; without one it is the entrance or the surface around it.
    /// </summary>
    public static string PhotoCaption(TestDataRng rng, string cave, string? chamber)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(cave);
        string caption;
        if (chamber is null)
        {
            caption = rng.Pick(
            [
                $"Intrarea în {cave}",
                $"{cave} — intrarea",
                $"Intrarea, văzută din potecă — {cave}",
                $"Echipa la intrare, {cave}",
                $"Echiparea intrării — {cave}",
                $"Dolina de deasupra intrării ({cave})",
                $"Poteca de acces spre {cave}",
                $"Tabăra de lângă {cave}",
                $"Spălarea echipamentului după tură — {cave}",
                $"Amarajul natural de la intrare, {cave}",
                $"Pregătirea sacilor la {cave}",
                $"{cave}: privire dinspre interior spre lumină",
                $"Peretele de calcar de deasupra intrării — {cave}",
                $"Reperul topografic de la intrare, {cave}",
                $"Fotografie de grup la {cave}",
                $"Lapiezuri pe platoul de deasupra ({cave})",
                $"Valea de acces, cu {cave} în dreapta imaginii",
                $"Ieșirea din subteran, la lumina frontalelor — {cave}",
                $"{cave}, intrarea cu om pentru scară",
                $"Ponorul din apropiere de {cave}",
                $"Uscarea corzilor la tabără — {cave}",
                $"Drumul forestier spre {cave}",
                $"Prima coardă, legată de un fag — {cave}",
                $"Ceață la intrare, {cave}",
            ]);
        }
        else
        {
            var subject = rng.Pick(CaptionSubjects);
            caption = rng.Pick(
            [
                $"{UpperFirst(subject)} în {chamber}, {cave}",
                $"{cave}, {chamber}: {subject}",
                $"{chamber} — {subject} ({cave})",
                $"{UpperFirst(subject)} — {chamber}",
                $"{chamber}, {cave}",
                $"{cave} — {chamber}: {subject}",
                $"{UpperFirst(subject)}. {chamber}, {cave}",
            ]);
        }

        return rng.Chance(0.18) ? caption + rng.Pick(CaptionSuffixes) : caption;
    }

    /// <summary>
    /// A reader's remark under a document or a trip. Mostly thanks, questions about the survey and
    /// small corrections — and, on purpose, the bodies a comment list has to survive: emoji
    /// (including joined and flag sequences), a bare "+1", markup-looking text, a link, line
    /// breaks, and now and then one very long remark, kept well under the comment length cap.
    /// </summary>
    public static string Comment(TestDataRng rng)
    {
        ArgumentNullException.ThrowIfNull(rng);
        var roll = rng.NextDouble();
        if (roll < 0.03)
        {
            return LongComment(rng);
        }

        if (roll < 0.36)
        {
            var thanks = rng.Pick(CommentThanks);
            return rng.Chance(0.6) ? $"{thanks} {rng.Pick(CommentFollowUps)}" : thanks;
        }

        if (roll < 0.60)
        {
            var question = rng.Pick(CommentQuestions);
            return rng.Chance(0.25) ? $"{rng.Pick(CommentThanks)} {question}" : question;
        }

        if (roll < 0.78)
        {
            var depth = rng.Between(8, 70);
            var length = rng.Between(120, 2400);
            return rng.Pick(
            [
                $"Mică corecție: puțul are {N(depth)} m, nu {N(depth + rng.Between(2, 15))}; l-am măsurat cu ruleta.",
                "Cred că e o greșeală la data turei, eu am în carnet altă zi.",
                "Numele meu e scris greșit în lista de participanți, vă rog să corectați.",
                $"La viza {Num(rng, 3, 140)} azimutul pare inversat cu 180° — verificați carnetul.",
                "Sala din fotografie nu e cea din titlu, e cea de după strâmtoare.",
                $"Dezvoltarea corectă e {N(length)} m; cifra din text e de la cartarea veche.",
                "Atenție, schița are nordul desenat invers.",
                "Lipsesc două persoane din echipă; au venit a doua zi.",
                "Paragraful despre sifon e de la altă tură, s-au amestecat notele.",
                "În tabel sunt două stații cu același număr.",
                "Altitudinea intrării nu se potrivește cu cea din fișa cavității.",
                "Titlul spune cartare, dar raportul e despre reechipare.",
                $"Coarda din puțul mare are {N(rng.Pick(RopeLengths))} m, nu cât scrie în fișa de echipare.",
                "Am ieșit cu o oră mai târziu decât scrie aici, dar nu schimbă nimic important.",
            ]);
        }

        return roll < 0.90 ? rng.Pick(CommentEmoji) : rng.Pick(CommentOddities);
    }

    private static string LongComment(TestDataRng rng)
    {
        var middle = Several(rng, LongCommentSentences, 10, 15);

        // Two paragraphs, because a long remark with a break in it is what a comment box really gets.
        var split = rng.Between(3, middle.Count - 3);
        var firstHalf = string.Join(' ', middle.Take(split));
        var secondHalf = string.Join(' ', middle.Skip(split));
        return $"Am citit documentul cu mare atenție și am câteva observații, pe care le scriu aici ca să rămână lângă el. {firstHalf}\n\n{secondHalf} Mulțumesc încă o dată pentru muncă și pentru răbdarea de a citi până aici.";
    }

    /// <summary>
    /// The name of a place inside a cave — a chamber, a gallery, a pitch — as explorers give
    /// them: a generic word and a qualifier that agrees with its gender.
    /// </summary>
    public static string ChamberName(TestDataRng rng)
    {
        ArgumentNullException.ThrowIfNull(rng);
        var (word, feminine) = rng.Pick(ChamberWords);
        while (true)
        {
            var roll = rng.NextDouble();
            string qualifier;
            if (roll < 0.40)
            {
                var (masculineForm, feminineForm) = rng.Pick(ChamberAdjectives);
                qualifier = feminine ? feminineForm : masculineForm;
            }
            else
            {
                qualifier = roll < 0.85 ? rng.Pick(ChamberGenitives) : rng.Pick(ChamberPhrases);
            }

            // "Lacul Lacului" and "Cascada de la Cascadă" are drawn again rather than kept.
            if (!qualifier.Contains(word[..4], StringComparison.Ordinal))
            {
                return $"{word} {qualifier}";
            }
        }
    }

    // ---------------------------------------------------------------------------------------
    // A foreign guest, albums, cabinets
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// A short note in English by a visiting caver: guests from abroad write their reports in
    /// their own working language, so an archive always holds a few that are not Romanian.
    /// </summary>
    public static string EnglishGuestReport(TestDataRng rng, string cave, int year)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(cave);
        var y = N(year);
        var lines = new List<string>
        {
            rng.Pick(
            [
                $"Notes from our {y} visit to {cave}.",
                $"I joined the local club for a trip to {cave} in {y} and promised to write a few lines.",
                $"A short report on the {y} trip to {cave}, written by a visiting caver.",
                $"{cave}, {y} — a guest's account.",
                $"Thanks to our Romanian hosts we spent {rng.Pick(EnglishSmallNumbers)} days around {cave} in {y}.",
                $"This is a brief English summary of the {y} work in {cave}, for the friends back home and for the club archive.",
            ]),
            string.Join(' ', Several(
                rng,
                [
                    $"We rigged the entrance series with {rng.Pick(EnglishSmallNumbers)} ropes and reached the bottom of the main pitch after about {rng.Pick(EnglishSmallNumbers)} hours.",
                    $"The survey team added roughly {Num(rng, 40, 400)} metres of new passage beyond the previous limit.",
                    "My job was mostly carrying tackle bags and holding the far end of the survey leg, which I did with great dedication.",
                    "The stream passage was sporting but safe at this water level; the low airspace section needs dry weather.",
                    "We photographed the big chamber with three flashes; the formations are in superb condition.",
                    $"A draughting dig at the far end took most of the second day and gained {Num(rng, 2, 9)} metres.",
                    "The climb above the final chamber was bolted to a ledge; it continues, and the draught is strong.",
                    "Rigging is done in the alpine style, with rebelays and deviations kept well clear of the water.",
                    "We resurveyed the upper level with a laser instrument and a tablet, closing the loop within one percent.",
                    "The sump at the end looks diveable, clear and roomy, but nobody had brought the gear.",
                    "The approach walk through the beech forest was a pleasure, even with heavy packs.",
                    "Bats were roosting in the first chamber, so we passed quickly and quietly along the far wall.",
                    $"The water temperature was {Num(rng, 6, 9)} degrees, which I can confirm personally.",
                ],
                3,
                5)),
            string.Join(' ', Several(
                rng,
                [
                    "The cave is cold, clean and surprisingly big for such a modest entrance.",
                    "What impressed me most was how carefully the club records everything: every rope, every station, every hour.",
                    "The limestone here is beautifully sculpted, with scallops as big as a hand.",
                    "Camp life was excellent: soup, stories and survey data every evening.",
                    "I have rarely seen a cave so well looked after — no rubbish, no broken formations, discreet survey marks.",
                    "The mud, I am told, is a local speciality.",
                    "Several leads remain open, and I hope to come back for them.",
                    "The club plans to return next year; I would gladly join again.",
                    "The main question mark is the draughting passage above the last pitch.",
                    "There is clearly more cave to find here.",
                ],
                2,
                3)),
            rng.Pick(
            [
                "Many thanks to everyone for the hospitality, the patience with my Romanian, and the loan of a dry oversuit.",
                "Thank you to the whole team for making a foreigner feel at home underground.",
                "Mulțumesc, as they say — and see you next year.",
                "My thanks to the club for the invitation and for the excellent food at camp.",
                "Thank you all; the survey data and my photographs will follow by e-mail.",
            ]),
        };
        if (rng.Chance(0.7))
        {
            lines.Add(rng.Pick(
            [
                "— a visiting caver",
                "— written at camp, the evening after the trip",
                "— guest of the club",
                "— with apologies for the handwriting in the original",
            ]));
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// A photo album's title. <paramref name="cave"/> may be a cave or a camp; a camp is usually
    /// named with its year already, and the year is then not said a second time.
    /// </summary>
    public static string AlbumTitle(TestDataRng rng, string cave, int year)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(cave);
        var y = N(year);
        var subject = cave.Contains(y, StringComparison.Ordinal) ? cave : $"{cave} {y}";
        return rng.Pick(
        [
            $"{subject} — fotografii",
            $"Fotografii: {subject}",
            $"Album foto — {subject}",
            $"{subject}: imagini din subteran",
            $"{subject} — selecție foto",
            $"{subject} (album)",
            $"{subject} — intrări, galerii, oameni",
            $"{subject}: fotografii de tură",
            $"Diapozitive scanate — {subject}",
            $"{subject} — culise și echipă",
            $"Imagini pentru arhivă: {subject}",
            $"{subject} — cele mai bune cadre",
            $"{subject}: subteran și suprafață",
            $"Jurnal foto — {subject}",
        ]);
    }

    /// <summary>The name of a document cabinet kept by a club or for an area.</summary>
    public static string CabinetName(TestDataRng rng, string clubOrArea)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(clubOrArea);
        return rng.Pick(
        [
            $"Arhivă — {clubOrArea}",
            $"{clubOrArea} — arhivă",
            $"{clubOrArea} — documente",
            $"Dulapul cu hărți — {clubOrArea}",
            $"{clubOrArea} — rapoarte și hărți",
            $"Fișet — {clubOrArea}",
            $"{clubOrArea} — bibliotecă",
            $"{clubOrArea} — fond documentar",
            $"Arhiva de teren — {clubOrArea}",
            $"{clubOrArea} — hărți, rapoarte, fotografii",
            $"Cartotecă — {clubOrArea}",
            $"Documentar — {clubOrArea}",
        ]);
    }

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Num(TestDataRng rng, int min, int maxInclusive) => N(rng.Between(min, maxInclusive));

    /// <summary>A number with one decimal and a decimal comma, drawn in tenths: (60, 105) gives "6,0" to "10,5".</summary>
    private static string Dec(TestDataRng rng, int minTenths, int maxTenths)
    {
        var tenths = rng.Between(minTenths, maxTenths);
        return $"{N(tenths / 10)},{N(tenths % 10)}";
    }

    /// <summary>A time of day on a round minute, as people note it afterwards: "9:30", "21:15".</summary>
    private static string Clock(TestDataRng rng, int fromHour, int toHour) =>
        $"{Num(rng, fromHour, toHour)}:{rng.Pick(ClockMinutes)}";

    /// <summary>
    /// A count with its noun and the "de" Romanian asks for from twenty on, by the last two
    /// digits: "12 vize", "20 de vize", "105 vize", "120 de vize".
    /// </summary>
    private static string De(int count, string noun)
    {
        var tail = count % 100;
        return count >= 20 && (tail == 0 || tail >= 20) ? $"{N(count)} de {noun}" : $"{N(count)} {noun}";
    }

    /// <summary>
    /// Names as a Romanian enumeration ("A, B și C"); beyond <paramref name="max"/> the rest are
    /// counted rather than listed, since a camp's whole roster does not belong in a sentence.
    /// </summary>
    private static string JoinNames(IReadOnlyList<string> names, int max)
    {
        if (names.Count == 0)
        {
            return string.Empty;
        }

        if (names.Count == 1)
        {
            return names[0];
        }

        if (names.Count > max)
        {
            var rest = names.Count - max;
            var others = rest == 1 ? "încă un coleg" : $"alți {De(rest, "colegi")}";
            return $"{string.Join(", ", names.Take(max))} și {others}";
        }

        return $"{string.Join(", ", names.Take(names.Count - 1))} și {names[^1]}";
    }

    private static string Someone(TestDataRng rng, IReadOnlyList<string> people, string otherwise) =>
        people.Count > 0 ? rng.Pick(people) : otherwise;

    private static string UpperFirst(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>
    /// Between <paramref name="min"/> and <paramref name="max"/> different items of a pool, kept
    /// in the pool's own order — pools are written roughly in the order things happen, so a text
    /// built from a few of them still reads from beginning to end.
    /// </summary>
    private static List<T> Several<T>(TestDataRng rng, IReadOnlyList<T> pool, int min, int max)
    {
        var count = Math.Min(pool.Count, rng.Between(min, max));
        var indices = Enumerable.Range(0, pool.Count).ToArray();
        for (var i = 0; i < count; i++)
        {
            var j = i + rng.Next(indices.Length - i);
            (indices[i], indices[j]) = (indices[j], indices[i]);
        }

        return [.. indices.Take(count).Order().Select(i => pool[i])];
    }

    // ---------------------------------------------------------------------------------------
    // Pools
    // ---------------------------------------------------------------------------------------

    private static readonly string[] ClockMinutes = ["00", "10", "15", "20", "30", "40", "45", "50"];

    private static readonly string[] TripActivities =
    [
        "cartare", "explorare", "reechipare", "fotografie", "escaladă", "decolmatare", "recunoaștere",
        "prospecțiune", "antrenament", "monitorizare", "recartare", "documentare",
    ];

    private static readonly string[] TitleSuffixes =
    [
        " (partea I)", " (partea a II-a)", " — variantă revizuită", " — ciornă", " (completat)", " — copie de arhivă",
    ];

    /// <summary>What a trip set out to do, as a noun phrase that follows "pentru" or a colon.</summary>
    private static readonly string[] Goals =
    [
        "continuarea cartării în galeriile din amonte",
        "recartarea sectorului de la intrare cu instrumente digitale",
        "reechiparea verticalelor cu ancore din inox",
        "escaladarea hornului rămas neexplorat la tura precedentă",
        "decolmatarea strâmtorii terminale",
        "verificarea unui curent de aer semnalat în zona finală",
        "fotografierea sălilor mari pentru arhiva clubului",
        "prelevarea de probe de apă și măsurarea temperaturilor",
        "închiderea poligonalei dintre cele două etaje",
        "explorarea continuării găsite dincolo de laminor",
        "inventarierea semnelor de întrebare rămase pe harta veche",
        "antrenamentul pe coardă al membrilor noi",
        "verificarea stării amarajelor și înlocuirea corzilor fixe",
        "căutarea unei joncțiuni cu cavitatea vecină",
        "montarea unor repere topografice permanente",
        "curățarea galeriei de intrare de deșeurile aduse de viituri",
        "desenarea secțiunilor transversale care lipsesc de pe hartă",
        "măsurarea debitului în sectorul activ",
    ];

    private static readonly string[] Incidents =
    [
        "Nu au fost incidente.",
        "Fără incidente; o lampă de rezervă a fost totuși folosită.",
        "Singurul incident: un sac scăpat în puț, recuperat fără pagube.",
        "Un coleg și-a răsucit ușor glezna la coborârea pe grohotiș, la suprafață.",
        "O coardă a fost găsită roasă pe un prag și a fost scoasă din uz.",
        "Acumulatorii mașinii de găurit au cedat mai devreme decât ne așteptam.",
        "Am avut o întârziere de două ore față de ora anunțată, comunicată din timp echipei de suprafață.",
        "O cădere de pietre în puțul de intrare ne-a amintit să curățăm marginea înainte de coborâre.",
        "Nimeni nu a avut probleme, deși apa rece și-a spus cuvântul spre final.",
        "Telemetrul a dat erori după ce s-a udat; ultimele vize au fost luate cu busola de rezervă.",
        "Un coborâtor a rămas la baza puțului și va fi recuperat la tura următoare.",
        "Fără evenimente, în afară de o cizmă pierdută în noroi și regăsită după zece minute.",
    ];

    private static readonly string[] SectorRemarks =
    [
        "secțiune de canion", "podea cu blocuri", "galerie joasă, cu argilă", "activ, cu apă până la genunchi",
        "puț echipat, măsurat pe coardă", "formațiuni dese, desen de detaliu", "horn neurcat, estimat",
        "laminor, vize scurte", "meandru îngust, vize pe diagonală", "sală mare, vize radiale din centru",
        "galerie fosilă, uscată", "pantă de grohotiș, stații pe blocuri stabile",
    ];

    private static readonly string[] Leads =
    [
        "horn de circa 10 m, neurcat", "fereastră la 6 m înălțime", "strâmtoare cu curent de aer",
        "galerie laterală joasă, cu apă", "puț sondat cu piatra, circa 15 m", "continuare colmatată cu argilă",
        "sifon", "meandru prea îngust, de lărgit", "balcon vizibil de jos, neatins",
        "pierdere de apă printre blocuri", "galerie în tavan, de escaladat", "fisură cu ecou, impenetrabilă deocamdată",
    ];

    /// <summary>Who issues a permit — a role, never a named body, so no permit can pass for a real one.</summary>
    private static readonly string[] Issuers =
    [
        "custodele ariei protejate",
        "administrația ariei naturale protejate",
        "administratorul cavității",
        "consiliul științific al ariei protejate",
        "custodele peșterii",
        "structura de administrare a sitului",
    ];

    private static readonly string[] PermitPurposes =
    [
        "cartare speologică și actualizarea hărții",
        "explorare și documentare fotografică",
        "monitorizarea coloniilor de lilieci",
        "prelevarea de probe de apă și de sediment, în cantități minime",
        "reechiparea traseului vertical cu ancore inoxidabile",
        "cercetare științifică, potrivit temei anexate",
        "inventarierea faunei cavernicole",
        "măsurători de microclimat",
        "verificarea stării de conservare a formațiunilor",
        "trasări cu coloranți pentru stabilirea drenajului subteran",
    ];

    private static readonly string[] PermitConditions =
    [
        "Accesul se face numai pe traseul marcat; zonele cu formațiuni fragile nu se traversează.",
        "Este interzisă prelevarea de formațiuni, fosile sau faună, în afara celor menționate expres în prezenta autorizație.",
        "Iluminatul se face exclusiv electric; folosirea lămpilor cu carbid este interzisă.",
        "Toate deșeurile, inclusiv cele organice, se scot din cavitate.",
        "În perioada de hibernare a liliecilor accesul în sălile cu colonii este interzis.",
        "Amarajele noi se montează numai din oțel inoxidabil și se trec în raportul de activitate.",
        "Marcajele topografice se fac discret, cu materiale care nu deteriorează roca.",
        "Fotografierea cu bliț a coloniilor de lilieci este interzisă.",
        "Echipa are obligația de a anunța persoanei de contact intrarea în cavitate și ieșirea din ea.",
        "Titularii răspund de propria securitate; emitentul nu asigură echipament și nici intervenție.",
        "Săpăturile și lărgirea pasajelor se fac numai cu acordul scris al emitentului.",
        "Poarta de la intrare se încuie la plecare, iar cheia se predă în aceeași zi.",
        "Bivuacul subteran este permis doar în punctul stabilit de comun acord.",
        "Numărul participanților nu poate fi mărit fără o nouă cerere.",
        "Orice descoperire paleontologică sau arheologică se anunță în cel mult 48 de ore și se lasă neatinsă.",
        "Echipamentul se curăță și se dezinfectează înainte de intrare, pentru a nu purta agenți patogeni dintr-o cavitate în alta.",
        "Localizarea exactă a intrării nu se publică și nu se comunică terților.",
        "Focul este interzis la intrare și în dolina de acces.",
    ];

    private static readonly int[] ReportDays = [30, 45, 60, 90];

    private static readonly string[] ContactAddresses =
    [
        "custode@example.org", "acces@example.org", "administratie@example.org", "autorizatii@example.org",
    ];

    private static readonly string[] ArticleTopics =
    [
        "morfologia galeriilor", "istoricul explorărilor", "circulația apei", "depozitele de sedimente",
        "speleotemele", "microclimatul", "fauna cavernicolă", "relația cu relieful de suprafață",
        "evoluția rețelei subterane", "starea de conservare",
    ];

    private static readonly string[] MapScales = ["200", "500", "1000"];

    private static readonly string[] RopeDiameters = ["9,5", "10", "10,5", "11"];

    private static readonly int[] RopeLengths = [20, 30, 40, 50, 60, 80, 100, 200];

    private static readonly int[] DynamicLengths = [40, 50, 60];

    private static readonly int[] CableLengths = [300, 500, 800, 1000];

    private static readonly string[] BatSpecies =
    [
        "liliacul mare cu potcoavă (Rhinolophus ferrumequinum)",
        "liliacul mic cu potcoavă (Rhinolophus hipposideros)",
        "liliacul comun (Myotis myotis)",
        "liliacul cu aripi lungi (Miniopterus schreibersii)",
        "liliacul de apă (Myotis daubentonii)",
        "liliacul urecheat brun (Plecotus auritus)",
        "liliacul cărămiziu (Myotis emarginatus)",
        "Myotis sp., nedeterminat",
    ];

    private static readonly string[] Invertebrates =
    [
        "amfipozi din genul Niphargus", "coleoptere troglobionte", "colembole", "diplopode",
        "păianjeni (Meta menardi)", "izopode terestre", "fluturi (Scoliopteryx libatrix)", "opilionide",
        "diptere pe pereții de la intrare", "melci cu cochilie translucidă", "pseudoscorpioni", "acarieni pe guano",
    ];

    private static readonly string[] Abundance =
    [
        "câteva exemplare", "numeroase exemplare", "un singur exemplar", "frecvente", "rare", "în grupuri mici",
    ];

    private static readonly string[] Habitats =
    [
        "pe lemn putrezit", "pe guano", "în bazinele cu apă", "pe pereții umezi din zona de intrare",
        "sub pietre, în argilă", "pe tavan, în primii 30 m", "pe scurgerile de calcit", "în zona profundă, pe argilă umedă",
    ];

    /// <summary>What a picture from inside shows; lower case, so it can stand first or after a colon.</summary>
    private static readonly string[] CaptionSubjects =
    [
        "stalactite și stalagmite", "coloană de calcit", "draperii translucide", "gururi cu apă limpede",
        "perle de cavernă", "cristale de aragonit", "scurgere parietală", "excentrite", "montmilch pe perete",
        "macaroane pe tavan", "baldachin de calcit", "stalagmită-lumânare", "marmite de eroziune",
        "lingurițe de coroziune pe perete", "nivel vechi de apă", "blocuri prăbușite",
        "depozit de argilă cu amprente vechi", "oase de urs de cavernă, lăsate pe loc", "echipa la cartare",
        "pauză de masă", "coborâre pe coardă", "urcare pe blocatoare", "regrupare înainte de strâmtoare",
        "viză topografică", "desen în carnetul topo", "traversare pe mâna curentă", "trecerea sacilor",
        "echipare la amaraj", "fracționare deasupra apei", "primul om la baza verticalei", "lilieci pe tavan",
        "amfipod într-un bazin", "păianjen de peșteră cu cocon", "lumină de contur cu două blițuri",
        "siluetă în contralumină", "reper topografic vechi",
    ];

    private static readonly string[] CaptionSuffixes =
    [
        " (foto de arhivă)", " — expunere lungă", " (scanare după diapozitiv)", ", detaliu", " — cadru larg",
    ];

    private static readonly string[] CommentThanks =
    [
        "Mulțumim pentru raport!", "Mulțumesc pentru încărcare.", "Foarte util, mulțumim!", "Felicitări echipei!",
        "Frumoasă tură!", "Bravo, treabă serioasă.", "Excelent material.",
        "În sfârșit avem și documentul acesta în arhivă.", "Mulțam fain!", "Super, exact ce căutam.",
        "Respect pentru muncă.", "Mulțumiri celor care au cărat și au scris.",
    ];

    private static readonly string[] CommentFollowUps =
    [
        "Aștept și harta.", "Fotografiile sunt și ele pe undeva?", "Îl trec pe lista de citit pentru cursanți.",
        "Ne vedem la tura următoare.", "Să fie cât mai multe ca acesta.",
        "Am regăsit locuri pe care nu le-am mai văzut de ani buni.", "Cine merge și data viitoare?",
        "Merită prezentat la ședință.", "Am descărcat o copie pentru arhiva de hârtie.",
        "Pot ajuta la desenul final, dacă e nevoie.", "Bine că s-au notat și orele.", "L-am citit dintr-o suflare.",
    ];

    private static readonly string[] CommentQuestions =
    [
        "Vizele s-au luat dus-întors sau într-un singur sens?",
        "S-a aplicat corecția de declinație la date?",
        "Ce eroare de închidere a ieșit pe bucla mare?",
        "Stațiile sunt marcate permanent? N-am găsit reperul de la intrare data trecută.",
        "Lungimea din text include și lateralele sau doar poligonala principală?",
        "Cu ce coardă ați echipat puțul mare și câte amaraje are acum?",
        "E ceva de văzut și la ape mari, sau se închide pasajul?",
        "Harta e la scara 1:200 sau 1:500?",
        "Aveți și profilul desfășurat, nu doar planul?",
        "Se poate vedea și fișierul cu datele brute?",
        "Cât a durat apropierea cu sacii grei?",
        "Hornul din capăt a fost urcat până la urmă?",
        "Temperatura a fost măsurată cu același termometru ca data trecută?",
        "Știe cineva dacă mai e valabilă autorizația de anul acesta?",
        "Poziția intrării e cea din fișă sau a fost luată din nou?",
        "Unde a rămas coarda de 60 m? Nu apare în inventar.",
        "Câți lilieci erau, cu aproximație?",
        "Ce număr are stația de la joncțiune pe harta nouă?",
    ];

    /// <summary>
    /// Remarks with emoji, kept as their own pool because they are here for the characters: single
    /// code points, a variation selector, a sequence joined with a zero-width joiner, a flag.
    /// </summary>
    private static readonly string[] CommentEmoji =
    [
        "Super tură! 👏", "Mulțumim! 🙏", "🔦🦇 Ce colonie frumoasă!", "Noroi cât cuprinde 😅", "👍",
        "Vreau și eu data viitoare! 🧗‍♀️", "Harta arată impecabil 🗺️✨", "Bravo vouă 🎉🎉🎉", "Frig, ud, perfect ❄️💧🙂",
        "🇷🇴 Felicitări din partea colegilor!",
    ];

    /// <summary>The bodies a comment list tends to mishandle: next to nothing, markup, a link, line breaks, capitals.</summary>
    private static readonly string[] CommentOddities =
    [
        "+1",
        "ok",
        "Am testat <b>bold</b> & ghilimele „așa” — se văd corect?",
        "Harta veche e scanată aici: https://example.org/arhiva/harta-veche.pdf",
        "Două observații:\n— lipsește scara de pe schiță;\n— nordul e magnetic sau geografic?",
        "MULȚUMIM!!!",
        "Test de diacritice, că tot am pățit-o: ȘȚĂÂÎ șțăâî.",
        "?",
    ];

    /// <summary>
    /// The body of the one very long remark: an old hand's recollections, each sentence standing
    /// on its own so any ten to fifteen of them, in order, still read as one text. All of them
    /// together stay under the length a comment may have.
    /// </summary>
    private static readonly string[] LongCommentSentences =
    [
        "Prima dată am fost în cavitatea aceasta cu mulți ani în urmă, cu scăriță de cablu și lămpi cu carbid, și îmi amintesc bine cât de greu se trecea de prima strâmtoare.",
        "Pe atunci harta se desena acasă, pe hârtie milimetrică, din carnete pline de noroi, iar o eroare de închidere de câțiva metri ni se părea un succes.",
        "De aceea mă bucur că poligonala a fost reluată de la intrare și nu doar continuată din punctul vechi, unde reperul era oricum greu de găsit.",
        "Aș ruga totuși echipa să verifice numerotarea stațiilor din sectorul median: în carnetul meu vechi sunt două serii care se suprapun, iar confuzia a ajuns în toate copiile hărții.",
        "La puțul mare, amarajul din stânga era bătut într-o lamă care suna a gol; dacă nu a fost înlocuit, merită trecut pe lista turei următoare.",
        "Curentul de aer despre care se scrie l-am simțit și noi, dar numai în zilele reci, ceea ce m-a făcut mereu să cred într-o a doua intrare, mai sus pe versant.",
        "Am căutat-o de câteva ori la suprafață, fără noroc; poate o prospecțiune făcută când iese abur din fisuri ar da rezultate.",
        "Cât despre sifon, nivelul lui variază mult: l-am văzut o dată cu aproape un metru mai jos, când se deschidea un pasaj cu aer deasupra apei.",
        "Nu am avut atunci echipament ca să trecem, iar la tura următoare era din nou închis.",
        "Cred că merită notat nivelul la fiecare vizită, față de un reper fix, ca să înțelegem când se deschide.",
        "Fotografiile sunt foarte bune, dar ar fi utile și câteva cu un om pentru scară, mai ales în sălile mari, unde dimensiunile nu se ghicesc.",
        "În privința liliecilor, colonia își schimbă locul de la un an la altul, așa că numărătorile făcute doar în sala de la intrare nu spun totul.",
        "Ar fi bine să se spună limpede pe unde s-a mers și pe unde nu, pentru că peste zece ani nimeni nu-și va mai aminti.",
        "Același lucru pentru corzile lăsate pe loc: anul, lungimea și starea lor, scrise negru pe alb.",
        "Știu că sună a pedanterie, dar exact astfel de amănunte ne-au lipsit când am încercat să refacem istoria explorărilor.",
        "Am acasă câteva diapozitive și două schițe originale, pe care le pot aduce la scanat, dacă se ocupă cineva de arhivă.",
        "Pe una dintre schițe apare o galerie laterală care lipsește de pe harta nouă; se poate să fi fost colmatată între timp de viituri.",
        "Dacă se organizează o tură de verificare, vin cu drag, măcar până la baza primei verticale.",
        "În rest, numai cuvinte de laudă: e mult mai mult decât se făcea pe vremea noastră și se vede că datele sunt luate cu grijă.",
        "Îi rog pe cei tineri să nu se grăbească la desenul final și să treacă pe hartă și semnele de întrebare, nu doar ce este sigur.",
        "O hartă cinstită, cu necunoscutele ei cu tot, face mai mult decât una frumoasă.",
    ];

    /// <summary>
    /// Generic words for an inner place, with their gender; the commonest are listed more than
    /// once, because a cave has many more galleries and chambers than it has labyrinths.
    /// </summary>
    private static readonly (string Word, bool Feminine)[] ChamberWords =
    [
        ("Sala", true), ("Sala", true), ("Sala", true), ("Galeria", true), ("Galeria", true), ("Galeria", true),
        ("Diaclaza", true), ("Strâmtoarea", true), ("Săritoarea", true), ("Cascada", true), ("Rotonda", true),
        ("Rețeaua", true), ("Puțul", false), ("Puțul", false), ("Puțul", false), ("Meandrul", false),
        ("Meandrul", false), ("Sifonul", false), ("Hornul", false), ("Hornul", false), ("Culoarul", false),
        ("Laminorul", false), ("Pasajul", false), ("Balconul", false), ("Lacul", false), ("Labirintul", false),
        ("Canionul", false), ("Tunelul", false), ("Etajul", false),
    ];

    // Masculine form, feminine form.
    private static readonly (string M, string F)[] ChamberAdjectives =
    [
        ("Mare", "Mare"), ("Mic", "Mică"), ("Alb", "Albă"), ("Negru", "Neagră"), ("Strâmt", "Strâmtă"),
        ("Terminal", "Terminală"), ("Superior", "Superioară"), ("Inferior", "Inferioară"), ("Fosil", "Fosilă"),
        ("Activ", "Activă"), ("Ud", "Udă"), ("Uscat", "Uscată"), ("Lung", "Lungă"), ("Înalt", "Înaltă"),
        ("Roșu", "Roșie"), ("Uitat", "Uitată"), ("Nou", "Nouă"), ("Vechi", "Veche"), ("Rece", "Rece"),
        ("Suspendat", "Suspendată"), ("Noroios", "Noroioasă"), ("Prăbușit", "Prăbușită"), ("Ascuns", "Ascunsă"),
        ("Tăcut", "Tăcută"),
    ];

    private static readonly string[] ChamberGenitives =
    [
        "Cascadei", "Liliecilor", "Perlelor", "Speranței", "Vântului", "Coloanelor", "Gururilor", "Blocurilor",
        "Ecoului", "Ursului", "Oaselor", "Cristalelor", "Nisipului", "Lacului", "Draperiilor", "Ploii", "Tăcerii",
        "Răbdării", "Marmitelor", "Confluenței", "Ceții", "Argilei", "Aniversării", "Dezamăgirii", "Topografilor",
        "Începătorilor", "Bivuacului", "Noroiului", "Lumânărilor", "Furtunii",
    ];

    private static readonly string[] ChamberPhrases =
    [
        "cu Perle", "cu Gururi", "de Nord", "de Sud", "de Est", "de Vest", "fără Nume", "cu Ecou", "de Sus",
        "de Jos", "celor Trei Coloane", "de la Joncțiune", "cu Lilieci", "de Argilă", "cu Nisip", "de după Sifon",
        "de la Cascadă", "din Amonte", "din Aval",
    ];

    private static readonly string[] EnglishSmallNumbers = ["two", "three", "four", "five"];
}
