// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;

namespace SilexGis.Domain.TestData;

/// <summary>
/// The prose of an invented club archive in English, as a British caving club would write it:
/// trip and expedition reports, survey notes, permits, articles, tackle inventories, committee
/// minutes, photo captions and readers' comments.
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
/// passes in; whoever issues a permit is named by role only ("the landowner's agent"), so that no
/// generated permit can be taken for one a real body signed. The only address ever written is
/// under <c>example.org</c>.
/// </para>
/// <para>
/// No month, weekday or season is ever written. The caller knows the day a trip took place and
/// hands over only its year, so anything more precise in the text would contradict the date field
/// shown beside it. The rule reaches words that only look like one: nothing "may" happen here and
/// no water rises at a "spring" — things can or might happen, and water rises at a resurgence.
/// </para>
/// <para>
/// Numbers are written out by hand — digits from the invariant culture, a decimal point put in as
/// a character — so the same seed gives the same text whatever culture the machine runs under.
/// </para>
/// <para>
/// Paragraphs and list lines are separated by a single line feed. Permits and articles keep to
/// letters, digits, plain punctuation and dashes, because they are the kinds most often rendered
/// to a PDF whose standard font has little else; the other kinds use ×, ° and − freely.
/// </para>
/// <para>
/// The caller's massif is only ever set beside a cave's name or in brackets, never after a
/// preposition: a region can be called "Mendip" or "the Yorkshire Dales", and "in" reads well
/// before only one of them.
/// </para>
/// </remarks>
public static class TestDataCorpusEn
{
    // ---------------------------------------------------------------------------------------
    // Documents
    // ---------------------------------------------------------------------------------------

    /// <summary>A title in the form such a document carries in a club's library.</summary>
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
                $"Trip report — {place}, {y}",
                $"Trip report: {activity} at {place} ({y})",
                $"{place} — {activity} trip, {y}",
                $"{UpperFirst(activity)} trip to {place}, {y}",
                $"{place} {y}: report of the {activity} trip",
                $"Logbook entry — {place} ({y})",
                $"Trip note: {place}, {y}",
                $"An account of the {activity} trip to {place} ({y})",
                $"{place}, {y} — {activity} and observations",
                $"Club meet at {place}: report ({y})",
                $"Meet report — {place}, {y}",
                $"{place}: what was done in {y}",
                $"Write-up: {place}, {activity} trip ({y})",
                $"{place} {y} — notes for the club log",
            ]),
            TestDataDocumentKind.ExpeditionReport => rng.Pick(
            [
                $"Expedition report — {place}, {y}",
                $"Exploration camp {y}: {place}",
                $"The {y} expedition — {place}. Final report",
                $"Preliminary report of the {y} expedition, {place}",
                $"{place} {y}: report of the exploration camp",
                $"Expedition log — {place} ({y})",
                $"{UpperFirst(activity)} camp at {place}, {y} — report",
                $"{place}: results of the {y} camp",
                $"Report of the {activity} team — {y} camp, {place}",
                $"Expedition to {place} ({y}): camp diary and results",
                $"{place} {y} — expedition report for the club journal",
            ]),
            TestDataDocumentKind.SurveyNotes => rng.Pick(
            [
                $"Survey notes — {place}, {y}",
                $"Survey book: {place} ({y})",
                $"Field data and survey notes, {place}, {y}",
                $"{place} — survey legs and remarks, {y}",
                $"Survey sheet no. {number} — {place} ({y})",
                $"Resurvey of {place}: field notes, {y}",
                $"Survey notes — {place}: {ChamberName(rng)} ({y})",
                $"{place} {y}: main centreline, notes and open leads",
                $"Notebook of the survey team, {place}, {y}",
                $"{place} — centreline data and sketch notes ({y})",
            ]),
            TestDataDocumentKind.Permit => rng.Pick(
            [
                $"Access permit — {place}, {y}",
                $"Access permit no. {number}/{y} — {place}",
                $"Consent for access for research: {place} ({y})",
                $"Caving permit — {place}, {y}",
                $"Landowner's consent for {place}, {y}",
                $"Permit for access and survey, {place}, {y}",
                $"{place}: access permit for the year {y}",
                $"Access consent — {place} ({y})",
            ]),
            TestDataDocumentKind.Article => rng.Pick(
            [
                $"{place}: notes on morphology and hydrology ({y})",
                $"Contributions to the karst record: {place} ({y})",
                $"{place} — the history of exploration to {y}",
                $"New discoveries at {place} ({y})",
                $"Observations on morphology and origin: {place}, {y}",
                $"{place}. Description, survey and exploration notes ({y})",
                $"Case study: air movement at {place} ({y})",
                $"Sediments and speleothems: {place}, {y}",
                $"The underground drainage at {place} — preliminary results ({y})",
                $"{place}, after {Num(rng, 2, 9)} years of exploration ({y})",
                $"A little-known cave system: {place} ({y})",
                $"{place}: a description for the club journal ({y})",
            ]),
            TestDataDocumentKind.Inventory => rng.Pick(
            [
                $"Tackle inventory — {place}, {y}",
                $"Inventory of the tackle store ({place}, {y})",
                $"Tackle list for {place}, {y}",
                $"Rigging guide and rope inventory — {place} ({y})",
                $"Record of club tackle, {y} — {place}",
                $"Kit prepared for {place} ({y})",
                $"Inventory no. {number}/{y}: ropes, hardware, survey kit — {place}",
                $"Tackle check — {place}, {y}",
            ]),
            TestDataDocumentKind.BiologyNote => rng.Pick(
            [
                $"Biological note — {place}, {y}",
                $"Observations on the fauna: {place} ({y})",
                $"Bat count, {place}, {y}",
                $"The cave fauna of {place} — field note ({y})",
                $"Bat roost monitoring: {place}, {y}",
                $"Biological records and observations, {place}, {y}",
                $"{place}: bats and invertebrates, records from {y}",
                $"Monitoring sheet no. {number} — {place} ({y})",
                $"Cave fauna recording — {place}, {y}",
            ]),
            TestDataDocumentKind.MeetingMinutes => rng.Pick(
            [
                $"Minutes of the {y} committee meeting — {place}",
                $"Minutes of the club meeting, {y} ({place})",
                $"Minutes no. {number}/{y} — planning meeting ({place})",
                $"Planning meeting for the {place} trip, {y} — minutes",
                $"Annual general meeting {y}: minutes ({place})",
                $"Club meeting, {y}: {place} and other business",
                $"Minutes — programme of work for {place}, {y}",
                $"Committee minutes, {y} — {place}",
            ]),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };

        // Libraries hold drafts and second parts too; a suffix now and then also tells two reports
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

        // Inner places are written as they read inside a sentence: "beyond the Canals".
        var first = Mid(ChamberName(rng));
        var second = Mid(ChamberName(rng));
        var third = Mid(ChamberName(rng));
        var leader = people.Count > 0 ? people[0] : "the trip leader";

        // A stretch of new survey and the legs it took, drawn together so the two agree.
        var newMetres = rng.Between(40, 380);
        var newLegs = Math.Max(4, newMetres / rng.Between(4, 9));
        var lines = new List<string>();

        // Aims.
        var intro = expedition
            ? rng.Pick(
            [
                $"The {y} exploration camp at {cave} ({massif}) had one main aim: to {goals[0]}.",
                $"This report summarises the {y} expedition to {cave}, {massif}; the plan was to {goals[0]} and to {goals[1]}.",
                $"The {y} expedition carried on the work begun in earlier years at {cave} ({massif}): to {goals[0]}.",
                $"In {y} the club ran a camp at {cave}, {massif}, to {goals[0]}.",
                $"{cave}, {massif}, {y}. The camp set out to {goals[0]} and, time allowing, to {goals[1]}.",
                $"For {y} the expedition returned to {cave} ({massif}) with a short list: to {goals[0]}, and to {goals[1]}.",
            ])
            : rng.Pick(
            [
                $"The main aim of the {y} trip to {cave} ({massif}) was to {goals[0]}.",
                $"In {y} we went back to {cave}, {massif}, to {goals[0]}.",
                $"This report describes the trip made in {y} to {cave} ({massif}); the aim was to {goals[0]}.",
                $"The aim agreed at the club meeting for {cave} was to {goals[0]}; the trip took place in {y}.",
                $"{cave}, {massif}, {y}. We set out to {goals[0]} and, time allowing, to {goals[1]}.",
                $"After a gap of {Num(rng, 2, 9)} years the club ran another trip to {cave} ({massif}) in {y}, to {goals[0]}.",
                $"This report summarises the {y} work at {cave}, {massif}; the job in hand was to {goals[0]}.",
                $"At {cave} ({massif}) the {y} trip had a single job: to {goals[0]}.",
                $"A {y} club meet at {cave} ({massif}), with the intention to {goals[0]}.",
            ]);
        var context = rng.Pick(
        [
            "The trip was planned well ahead: the tackle list and the rigging guide went round the club mailing list.",
            "The existing survey, at 1:500, leaves several question marks that we wanted to settle.",
            "The last visit in the club log had left an unfinished traverse line and two fixed ropes.",
            "We went with a minimal plan, knowing that the water level could change everything.",
            $"As a second aim we put down: to {goals[1]}.",
            "The old survey data survive only on paper, so part of the time went on checking them.",
            "The landowner was told in good time and let us park by the barn.",
            "Access was by permit, which arrived two weeks beforehand.",
            "The forecast was settled, which the streamway demands.",
            "The plan split us into two teams, one surveying and one rigging.",
            "We started from the notes of the previous trip, which stopped exactly where it became interesting.",
            "The tackle list was made from the old rigging guide, with a spare rope added.",
            "A call-out time was left with a club member at home, as always.",
            "The farmer asked us to keep to the wall side of the field and to shut the gate, which we did.",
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
                    $"The camp lasted {N(days)} days and was based {Num(rng, 300, 1500)} m from the entrance, beside a water supply.",
                    $"In all {Num(rng, 8, 34)} cavers took part, from {Num(rng, 2, 5)} clubs.",
                    $"Teams were of {Num(rng, 3, 5)} people, rotating daily between surveying, rigging and surface prospecting.",
                    "The camp kitchen never missed a meal, which is no small thing.",
                    "Each evening the day's data were downloaded and drawn up in the mess tent.",
                    $"Besides the main objective, {Num(rng, 3, 14)} shakeholes and sinks nearby were checked.",
                    "The club tackle went up in two carries, with the help of a local farmer and his trailer.",
                    "The next day's plan was fixed each evening, once the last team was out.",
                    "A call-out board at camp listed every team underground, its route and its time out.",
                    "Drinking water was carried up from the valley every other day.",
                ],
                3,
                5);
            lines.Add(string.Join(' ', camp));

            // The camp's diary: the first and the last day are what they always are, the rest varies.
            string[] dayNotes =
            [
                $"surveying beyond {first}; {N(newMetres)} m in {N(newLegs)} legs.",
                "surface prospecting on the moor; three new entrances logged and tagged.",
                "rain all day; surveys were drawn up and kit repaired.",
                $"the pushing team reached {second}, {Num(rng, 40, 280)} m below the entrance.",
                "bolting up the aven near the underground camp; it continues.",
                "digging at the sink near camp; no result so far.",
                "photography in the big chambers, and filming for the talk at the annual conference.",
                "rest day; a swim in the river and a kit wash.",
                $"connection made between {third} and the passage surveyed last year.",
                "a short self-rescue session for the newer members, on the crag beside camp.",
                $"the second team resurveyed from the entrance to {first}.",
                "flow and temperature measurements in the streamway.",
                $"rigging the pitches beyond {second}; {Num(rng, 80, 240)} m of rope installed.",
                "two teams underground, one surveying, one digging; a late exit.",
                $"divers carried to the sump and back; visibility poor, line laid for {Num(rng, 12, 60)} m.",
                "anchor testing on the entrance pitches; two old spits condemned.",
            ];
            lines.Add("Camp diary:");
            lines.Add("Day 1: camp set up, the entrance and the first pitch rigged.");
            var written = new HashSet<string>(StringComparer.Ordinal);
            for (var day = 2; day < days; day++)
            {
                // No day of a camp is told twice; there are more notes than a camp has days.
                var note = rng.Pick(dayNotes);
                while (!written.Add(note))
                {
                    note = rng.Pick(dayNotes);
                }

                lines.Add($"Day {N(day)}: {note}");
            }

            lines.Add($"Day {N(days)}: derigging, striking camp and carrying the bags down to the cars.");
        }
        else
        {
            var approach = rng.Pick(
            [
                $"We left town at {Clock(rng, 5, 8)} and reached the end of the track after {Num(rng, 2, 5)} hours' driving.",
                $"The walk from the cars to the entrance took {Num(rng, 25, 150)} minutes, with bags of {Num(rng, 12, 20)} kg each.",
                $"The track was passable as far as the last gate; from there we walked up for {Num(rng, 20, 95)} minutes.",
                $"We camped {Num(rng, 200, 900)} m from the entrance, beside the stream.",
                $"The path is getting harder to follow; we rebuilt the cairns over the last {Num(rng, 100, 600)} m.",
                $"We left the cars in the village and walked up the valley for {Num(rng, 2, 4)} hours.",
                "The entrance was found without trouble from the description in the cave record.",
                "We lost nearly an hour looking for the entrance, hidden by several years' growth of bracken.",
                "The club tackle was shared out into bags at the cars, following the rigging guide.",
                "We changed at the roadside in a cold wind and were glad to get underground.",
                "The farmer was at the gate when we arrived and waved us through.",
            ]);
            var entry = rng.Pick(
            [
                $"The first team went in at {Clock(rng, 8, 12)}, the second an hour behind.",
                $"We went underground at {Clock(rng, 8, 13)}.",
                $"Time in: {Clock(rng, 8, 12)}; we planned to be out before dark.",
                $"By {Clock(rng, 8, 12)} everyone was kitted up at the entrance.",
                $"Time in: {Clock(rng, 9, 14)}, with the call-out time left with the surface party.",
                $"Underground by {Clock(rng, 9, 13)}, call-out set for midnight.",
            ]);
            lines.Add($"{approach} {entry}");
        }

        // What was done underground.
        var underground = Several(
            rng,
            [
                $"We rigged the first pitch, {Num(rng, 8, 45)} m, from a Y-hang with {Num(rng, 2, 6)} rebelays and one deviation.",
                "The fixed ropes left on the last trip were in good order, but we replaced two corroded maillons.",
                $"As far as {first} we moved quickly along the known route.",
                $"At {first} we split: one team carried on towards {second}, the other began the survey.",
                $"The squeeze before {second} had to be eased with a lump hammer and chisel to get the bags through.",
                $"We surveyed {N(newMetres)} m of new passage beyond {second}, in {N(newLegs)} legs.",
                $"The climb above {first} took {Num(rng, 3, 9)} bolts and led to a high-level passage about {Num(rng, 15, 90)} m long.",
                $"The streamway was running {Num(rng, 10, 40)} cm above its usual level, so we left the low route alone.",
                $"The draught near {second} is unmistakable; we followed it with a smoke stick to a rift too tight to enter.",
                $"The dig advanced about {Num(rng, 2, 6)} m; we hauled out {Num(rng, 15, 60)} trays of clay and gravel.",
                $"We took photographs at {first}, with {Num(rng, 2, 4)} slave flashes.",
                $"The centreline was tied in to the old station at {first}.",
                $"We found and marked {Num(rng, 2, 5)} side leads, all of them tight.",
                $"The deep pool beyond {third} was crossed by dinghy; on the far bank the passage carries on, rising.",
                $"At the foot of the {Num(rng, 10, 60)} m pitch we found the remains of an old rig, with rusted spits.",
                $"The way on beyond {second} is very tight; only the thinnest of us got through.",
                $"We took the air temperature at three points: between {Dec(rng, 60, 79)} and {Dec(rng, 80, 105)} °C.",
                $"The limit of the previous trip was passed by {Num(rng, 20, 150)} m.",
                "We ate in the group shelter, out of the draught.",
                $"Beyond {third} the sump was clear: visibility of several metres, and no way on above water.",
                $"We descended {Num(rng, 2, 4)} more short pitches, {Num(rng, 4, 12)} m each, rigged sparingly.",
                $"Part of the team stayed at {first} to draw the cross-sections.",
                "The rock is loose over the last few metres, and the anchor placements had to be chosen with care.",
                $"Near {second} the floor is covered in fragile gours; we laid a single taped path.",
                $"We brought out {Num(rng, 2, 6)} bags of old rubbish (spent carbide, batteries, tins) from {first}.",
                $"The survey stopped at an aven that rises at least {Num(rng, 8, 30)} m.",
                $"We checked the supposed connection with the passage at {third}: voices carry, but the way is choked.",
                "The sketch was drawn straight onto the tablet, with the loop closures checked on the spot.",
                $"The traverse line above the pool was renewed with {Num(rng, 4, 9)} new anchors.",
                "On the way out we cleared old tape and needless markers from the route.",
                $"The duck before {second} had about {Num(rng, 8, 25)} cm of airspace; helmets off, and one at a time.",
                "The entrance pitch went on ladder and lifeline for the newer members, the rest on rope.",
                $"Two resin anchors were placed at the head of the {Num(rng, 8, 40)} m pitch and left to cure; the pitch was rigged from naturals meanwhile.",
                $"One of us free-dived the short sump beyond {third}; it is about {Num(rng, 2, 5)} m long and has a good line through it.",
                "The choke at the end was examined properly: boulders the size of armchairs, a strong draught, and nothing we cared to move.",
                "We shored the first two metres of the dig with scaffold tubes carried in on the last trip.",
            ],
            expedition ? 2 : 3,
            expedition ? 4 : 6);
        lines.Add(string.Join(' ', underground));

        // Results.
        var surveyed = newMetres + rng.Between(20, 520);
        var results = Several(
            rng,
            [
                $"Results: {N(surveyed)} m surveyed, of which {N(newMetres)} m is new passage.",
                $"The survey gains {N(surveyed)} m of centreline.",
                $"The vertical range measured to the limit is {Num(rng, 12, 320)} m.",
                $"The main loop closed with an error of {Dec(rng, 3, 24)}%.",
                "The data were downloaded and checked the same evening.",
                "The main aim was met; the second waits for the next trip.",
                "The aim was only partly met, because of the water level.",
                $"We left {Num(rng, 2, 5)} pitches rigged, with the ropes pulled up clear of flood level.",
                "The updated survey will go into the club library once redrawn.",
                $"We brought out {Num(rng, 3, 12)} sediment samples and two water samples.",
                $"We took {Num(rng, 40, 260)} photographs, a selection of which will go into the trip album.",
                "Every question mark in the old series has been looked at and entered on the survey.",
                "The rigging guide has been rewritten from scratch and replaces the old one.",
                "The Therion project now compiles with the new legs, and the loop closure is acceptable.",
                "The new section stands at BCRA grade 5 throughout.",
            ],
            2,
            expedition ? 4 : 3);
        lines.Add(string.Join(' ', results));

        // Observations.
        var observations = Several(
            rng,
            [
                $"Air temperature in the far reaches: {Dec(rng, 60, 105)} °C; water: {Dec(rng, 55, 95)} °C.",
                $"We counted {Num(rng, 5, 180)} bats near {first}, without stopping beneath the roost.",
                "The stream was visibly lower than on the previous trip.",
                "Foam marks from the last flood are on the walls more than two metres up.",
                "The draught blows outwards, strong at the entrance and barely felt deeper in.",
                "We noted beetles and springtails on the rotting timber in the entrance passage.",
                $"Near {second} we found old bones, perhaps of a large mammal; they were left untouched and will be reported.",
                "The formations in the main chamber are intact; we saw no recent signs of visitors.",
                "At the entrance we found fresh signs of visitors and the remains of a fire.",
                "The air was good throughout; nobody noticed any shortness of breath or other sign of bad air.",
                "Drips are heavy throughout the area beneath the shakehole.",
                "The mud in the bedding plane still holds bootprints from the early explorations.",
                "The water was cloudy below the confluence, a sign of digging or rain upstream.",
                "Niphargus were seen in two of the pools beside the streamway, and left alone.",
                "The conservation tape through the grotto is intact, and nobody has stepped over it.",
            ],
            1,
            2);
        lines.Add(string.Join(' ', observations));

        // The way out, and what went wrong.
        if (!expedition)
        {
            var exit = rng.Pick(
            [
                $"The last of us was out at {Clock(rng, 17, 23)}, after {Num(rng, 6, 14)} hours underground.",
                $"We surfaced at {Clock(rng, 16, 22)}, wet but on schedule.",
                $"We came out in ones and twos between {Clock(rng, 17, 21)} and midnight.",
                $"Derigging took {Num(rng, 2, 4)} hours; every bag was out by {Clock(rng, 18, 23)}.",
                $"By {Clock(rng, 17, 22)} everyone was back at the cars, with the tackle counted.",
                $"Out at {Clock(rng, 17, 22)}; the call-out was cancelled by phone from the first place with a signal.",
            ]);
            lines.Add($"{exit} {rng.Pick(Incidents)}");
        }
        else
        {
            lines.Add($"Camp totals: {N(surveyed + rng.Between(100, 1400))} m surveyed in all, {Num(rng, 2, 9)} new caves recorded and {Num(rng, 2, 12)} revisited. {rng.Pick(Incidents)}");
        }

        // Next steps.
        var next = Several(
            rng,
            [
                $"For the next trip: carry on the survey beyond {second}.",
                "A rope of at least 60 m is needed for the new pitch.",
                "The aven in the final chamber is still to be climbed.",
                "The dig is worth continuing: the draught is promising.",
                "We suggest a two-day trip, with an underground camp.",
                "The survey needs redrawing and comparing with the old one.",
                "The sump deserves a look by a diver.",
                "The old anchors on the entrance pitch need replacing entirely.",
                "A dye trace would be useful to confirm the link with the resurgence in the valley.",
                "The next trip should be made in low water.",
                "The extended elevation of the main passage is still to be drawn.",
                "We suggest leaving a temperature logger in the far reaches.",
                "The ropes left in the cave must be inspected within a year at the latest.",
                "For the next meeting: who takes on the final drawing of the survey.",
                $"The side leads at {third} have still not been seen by anyone.",
                "The landowner should be given a copy of the survey, as promised.",
                "Dig permission needs renewing before any more spoil is moved.",
            ],
            1,
            3);
        lines.Add(string.Join(' ', next));

        lines.Add(rng.Pick(
        [
            $"Report written by {leader}.",
            $"Recorded by {leader}.",
            $"Written up from the team's field notes ({y}).",
            "Thanks to everyone who carried a bag.",
            "Our thanks to the farm for the tea on our return.",
            $"The field notes, photographs and survey data are in the club library, under {y}.",
            $"Copied into the club logbook, {y}.",
        ]));
        return lines;
    }

    private static string Team(TestDataRng rng, IReadOnlyList<string> people, string leader)
    {
        var list = JoinNames(people, 9);

        // Two different people where there are two, so nobody both rigs and sketches in one sentence.
        var oneIndex = people.Count > 0 ? rng.Next(people.Count) : -1;
        var one = oneIndex >= 0 ? people[oneIndex] : "one of the team";
        var other = people.Count > 1 ? people[(oneIndex + 1 + rng.Next(people.Count - 1)) % people.Count] : "another member";
        var roster = people.Count switch
        {
            0 => $"The team was {Num(rng, 3, 8)} members of the club.",
            1 => $"The trip was made by {people[0]}, with surface support from other club members.",
            _ => rng.Pick(
            [
                $"Team: {list}.",
                $"Present: {list}.",
                $"There were {N(people.Count)} of us: {list}.",
                $"{list} took part; the trip was led by {leader}.",
                $"On the trip: {list}.",
                $"Party: {list}.",
            ]),
        };
        var roles = rng.Pick(
        [
            $"{UpperFirst(leader)} led the trip and kept the survey book.",
            $"{UpperFirst(one)} did the rigging and {other} the sketching.",
            $"{UpperFirst(one)} read the instruments while the rest carried tackle bags.",
            "Jobs were shared out at the entrance: rigging, surveying, photography.",
            "Two of the party were on their first vertical trip.",
            "A surface party held the call-out and had a hot meal waiting.",
            "Everyone had current insurance and a full set of personal SRT kit.",
            $"{UpperFirst(other)} looked after the photography, with two flashguns and a small tripod.",
            "Each of us had a tackle bag and a definite job, agreed the evening before.",
            $"The rigging guide was kept up to date by {one}.",
            $"{UpperFirst(one)} held the call-out details and the key.",
        ]);
        return $"{roster} {roles}";
    }

    private static List<string> SurveyNotes(TestDataRng rng, string cave, string massif, int year, IReadOnlyList<string> people)
    {
        var lines = new List<string>
        {
            $"Survey notes — {cave}, {massif}, {N(year)}.",
            rng.Pick(
            [
                "Instruments: DistoX with integral compass and clinometer, calibrated on the morning of the trip.",
                "Instruments: sighting compass and clinometer, 30 m fibreglass tape.",
                "Instruments: DistoX paired to a field tablet; sketch drawn to scale as we went.",
                "Instruments: two DistoX units, each leg read by both.",
                "Instruments: DistoX; a conventional waterproof notebook and pencil.",
                "Instruments: compass and clinometer read to the nearest degree, tape to the nearest 5 cm; no electronics on this trip.",
            ]),
            people.Count > 0
                ? $"Survey team: {JoinNames(people, 6)}."
                : "Survey team: three people (instruments, book, forward station).",
        };

        lines.Add(string.Join(' ', Several(
            rng,
            [
                "Legs on the main centreline were read forwards and back; differences over 2° were repeated.",
                "Stations were marked with a dab of red nail varnish, every fifth one.",
                "Stations were not marked permanently, except at the entrance and at junctions.",
                "Magnetic declination was not applied in the field; it is corrected in processing.",
                "Cross-sections were drawn at every third station.",
                "The calibration was checked at the entrance on a forward-and-back test leg.",
                "Left, right, up and down were measured at every station.",
                "The sketch was drawn at 1:200, with detail at 1:100 in the decorated chambers.",
                "Legs over 20 m were avoided, with two exceptions in the big chamber.",
                "The book was photographed page by page on exit, before it had a chance to get wet.",
                "The survey is intended to meet BCRA grade 5, with passage detail measured at stations.",
                "Three splay shots were taken at each station on top of the usual four.",
            ],
            2,
            4)));

        // The sections surveyed, one line each, numbered station to station so the lines add up.
        var station = rng.Between(0, 40);
        var totalLegs = 0;
        var totalLength = 0;
        var sections = rng.Between(3, 7);
        var sectionNames = new List<string>();
        for (var s = 0; s < sections; s++)
        {
            var name = ChamberName(rng);
            sectionNames.Add(name);
            var legs = rng.Between(4, 28);
            var length = legs * rng.Between(3, 9);
            lines.Add($"{name}: {N(legs)} legs, {N(length)} m, station {N(station)} to station {N(station + legs)}; {rng.Pick(SectionRemarks)}.");
            station += legs;
            totalLegs += legs;
            totalLength += length;
        }

        var samples = rng.Between(2, 5);
        var from = rng.Between(1, Math.Max(1, station - samples - 1));
        lines.Add("Check legs:");
        for (var i = 0; i < samples; i++)
        {
            var sign = rng.Chance(0.5) ? "−" : "+";
            lines.Add($"Leg {N(from + i)}–{N(from + i + 1)}: {Dec(rng, 21, 189)} m, bearing {Num(rng, 0, 359)}°, inclination {sign}{Num(rng, 0, 62)}°.");
        }

        var down = rng.Between(5, 180);
        var up = rng.Between(0, 45);
        lines.Add($"Loop closure error on the main loop: {Dec(rng, 2, 24)}%. Totals: {N(totalLegs)} legs, {N(totalLength)} m surveyed length, vertical range {N(down + up)} m (−{N(down)} / +{N(up)}).");

        lines.Add("Open leads:");
        var leads = rng.Between(2, Math.Min(4, sectionNames.Count));
        for (var i = 0; i < leads; i++)
        {
            lines.Add($"— {sectionNames[i]}: {rng.Pick(Leads)}.");
        }

        lines.Add(string.Join(' ', Several(
            rng,
            [
                "The raw data are in the attached survey file; processing follows the declination correction.",
                "Plan and extended elevation to be redrawn; the notebook sketches are legible.",
                "Station numbering continues the series from the previous trip.",
                "Note: a few stations have been renumbered against the old book; the table of equivalents is on the last page.",
                "The entrance position is taken from the cave record, not from these notes.",
                "Cross-sections in the big chamber are estimates; the roof could not be reached with the laser from every point.",
                "The wet sections were sketched from memory, straight after the exit.",
                "The centreline has been entered in Therion; the sketches are still to be scanned and fitted to it.",
                "The loop closure will be run again once the entrance series is tied to the surface survey.",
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
            $"ACCESS PERMIT no. {Num(rng, 1, 380)}/{y}",
            rng.Pick(
            [
                $"Permit for access to {cave} ({massif}), issued by {issuer} under the access agreement and the site management plan in force.",
                $"This access permit is issued by {issuer}, following application no. {Num(rng, 1, 900)} of {y}, and concerns the cave known as {cave}, {massif}.",
                $"Access permit issued by {issuer} for {cave}, {massif}, in line with the rules of the protected site and the conservation measures set for the cave.",
                $"Following consideration of the application made in {y}, this access permit for {cave} ({massif}) is issued by {issuer}.",
                $"Consent for access to {cave} ({massif}) during {y} is given by {issuer}, subject to the conditions set out in this access permit.",
            ]),
        };

        lines.Add(people.Count switch
        {
            0 => $"Access is granted to a party of no more than {Num(rng, 4, 12)} people, named in the attached application.",
            1 => $"Access is granted to the party led by {people[0]}, who is responsible for seeing that the conditions below are kept.",
            _ => rng.Pick(
            [
                $"Access is granted to the following: {JoinNames(people, 12)}.",
                $"Permit holders: {JoinNames(people, 12)}. The party leader, {people[0]}, is responsible for seeing that the conditions below are kept.",
                $"Authorised party: {JoinNames(people, 12)}. Any change to the party is to be notified in writing before entry.",
                $"Named party: {JoinNames(people, 12)}. The permit is not transferable.",
            ]),
        });

        lines.Add($"Purpose of access: {rng.Pick(PermitPurposes)}. {rng.Pick(
        [
            "Activities other than those stated are not covered by this permit.",
            "The work is to follow the proposal attached to the application.",
            "The proposal and the tackle list were submitted with the application.",
            "The areas of work are those shown on the plan attached to the application.",
            "SSSI consent for the operations listed has been obtained separately and is noted on the file.",
        ])}");

        lines.Add(rng.Pick(
        [
            $"The permit is valid for {Num(rng, 2, 30)} days of activity during {y}, for no more than {Num(rng, 4, 12)} people underground at one time.",
            $"Validity: the year {y}, with each visit notified at least {Num(rng, 2, 7)} days in advance.",
            $"The permit is valid for the year {y} and is not renewed automatically; a new application is needed for the following year.",
            $"Validity: a single visit of no more than {Num(rng, 3, 21)} days, during {y}.",
            $"Validity: {y} only. Keys are issued for one visit at a time and are to be returned within {Num(rng, 2, 7)} days.",
        ]));

        lines.Add("Conditions:");
        var conditions = Several(rng, PermitConditions, 5, 8);
        for (var i = 0; i < conditions.Count; i++)
        {
            lines.Add($"{N(i + 1)}. {conditions[i]}");
        }

        lines.Add($"Within {N(rng.Pick(ReportDays))} days of the end of the work the permit holder is to send the issuer a report of the results, the updated survey and the relevant photographs.");
        lines.Add(rng.Pick(
        [
            "Failure to keep the conditions will lead to withdrawal of the permit and refusal of future applications.",
            "The permit can be suspended at any time if the state of the cave or of its fauna requires it.",
            "This permit does not replace the consent of the landowner, where that is needed.",
            "The permit is to be shown on request to the issuer's staff on site.",
            "Nothing in this permit creates a right of way over the land crossed to reach the entrance.",
        ]));
        lines.Add($"Issued by: {issuer}. The signature is on the printed copy. Contact: {rng.Pick(ContactAddresses)}.");
        return lines;
    }

    private static List<string> Article(TestDataRng rng, string cave, string massif, int year, IReadOnlyList<string> people)
    {
        var y = N(year);
        var topics = Several(rng, ArticleTopics, 2, 3);
        var lines = new List<string>
        {
            $"Abstract. This paper describes {cave}, {massif}: {JoinNames(topics, 3)}, from observations made up to {y}. {rng.Pick(
            [
                "The prospects for further exploration are discussed briefly.",
                "The text accompanies the survey and does not replace it.",
                "The conclusions are preliminary and will be revised after the next round of fieldwork.",
                "The data come from the field notes of several teams.",
                "Grid references are deliberately left out.",
            ])}",
        };

        lines.Add($"Location. {rng.Pick(
        [
            $"The cave opens in massive limestone on the side of a valley ({massif}), in an area of shakeholes and limestone pavement.",
            $"{cave} is one of a group of caves strung along a major fault ({massif}).",
            "The entrance lies at the contact between the limestone and the impermeable beds above it, where the surface stream sinks.",
            $"The karst around the site ({massif}) is a plateau drained entirely underground.",
            $"The site lies on the high ground of the karst area ({massif}), well away from the usual paths.",
            $"The entrance is a modest shakehole on open moor ({massif}), one of dozens along the same bench of limestone.",
        ])} {rng.Pick(
        [
            "The approach is by an unmarked path, and the exact position of the entrance is not given here, for conservation reasons.",
            "The surface gives the passages away: a line of shakeholes follows the same bearing.",
            "The catchment is rough pasture and peat, which explains the brown water after rain and the fine sediment.",
            "Several small caves are known nearby, with no proven connection to this one.",
            "Access is by agreement with the landowner, and visitors are asked to call at the farm first.",
        ])}");

        var back = rng.Between(4, 35);
        lines.Add($"History of exploration. {string.Join(' ', Several(
            rng,
            [
                $"The first explorations in the club records date from {N(year - back)}; the survey of the time covered only the entrance passage.",
                $"Between {N(year - rng.Between(1, Math.Max(1, back - 1)))} and {y} the cave was resurveyed throughout with digital instruments.",
                "Exploration stopped for a long time at the first sump; passing it opened the upstream series.",
                $"Local people have known the entrance for generations, but systematic exploration began only {N(back)} years before {y}.",
                $"By {y} some {Num(rng, 4, 60)} exploration and survey trips had been made.",
                "Each visit added a little, with no spectacular finds but an ever more reliable survey.",
                "The breakthrough at the choke came after a long dig, shored with scaffolding and kept going by a handful of regulars.",
                "Divers passed the downstream sump at the second attempt and surveyed the passage beyond on a later visit.",
            ],
            2,
            3))}");

        lines.Add($"Morphology. {string.Join(' ', Several(
            rng,
            [
                $"The main passage is a phreatic tube {Num(rng, 2, 6)} m across, later cut down by free-flowing water.",
                "The keyhole cross-section shows two stages of development: one phreatic, one vadose.",
                $"The upper, fossil level lies {Num(rng, 15, 70)} m above the streamway and holds old sediments.",
                $"The pitches total {Num(rng, 40, 260)} m and follow a single fracture running north-west to south-east.",
                "The large chambers formed by collapse where two sets of fractures cross.",
                "Scallops on the walls show an old flow from the entrance inwards.",
                $"The meanders reach {Num(rng, 6, 25)} m in height, with widths that seldom exceed a metre.",
                "Erosion levels on the walls can be followed for hundreds of metres.",
                $"The section known as {Mid(ChamberName(rng))} is the widest in the cave and the only one with a flat roof, on a bedding plane.",
                "Much of the cave is developed along a single bedding plane, which gives the long low crawls their character.",
                "Avens rise from the main passage at intervals, most of them still unclimbed.",
            ],
            2,
            4))}");

        lines.Add($"Hydrology. {string.Join(' ', Several(
            rng,
            [
                $"The stream carries {Num(rng, 2, 80)} litres per second in low water and many times that in flood.",
                "Dye tracing has shown the link with the resurgence in the valley, a few days after injection.",
                "The terminal sump marks the present level of the saturated zone.",
                "The fossil series receives water only from drips, concentrated beneath the shakeholes on the surface.",
                "In flood the low passages fill completely in under an hour.",
                "The inlets on the left bring colder water than the main stream, a sign of a short underground course.",
                $"The sumps have been dived for a combined length of {Num(rng, 30, 420)} m; visibility is good only after a dry spell.",
                "The ducks near the entrance close in wet weather and are the main hazard of the cave.",
            ],
            1,
            2))}");

        lines.Add($"Deposits and speleothems. {string.Join(' ', Several(
            rng,
            [
                "The fill of clay and gravel reaches the roof in places and probably hides ways on.",
                "The speleothems are concentrated in the fossil level: columns, curtains and calcite crusts.",
                "Aragonite crystals and helictites have been noted, both uncommon elsewhere in the area.",
                "The bone deposits have not yet been studied systematically.",
                "Active gours in the middle passage form steps a few tens of centimetres high.",
                "Moonmilk covers the walls for tens of metres where the draught is weak.",
                $"The air temperature in the far reaches is stable, at about {Dec(rng, 60, 105)} degrees Celsius.",
                "The draught reverses between cold and warm weather, a sign of a second entrance.",
                "Straw stalactites over a metre long survive in the roof of the fossil level, protected by conservation tape below.",
                "Mud formations on the floor of the upper series are easily damaged and are taped off.",
            ],
            1,
            3))}");

        lines.Add($"Conclusions. {rng.Pick(
        [
            "The cave remains unfinished: at least three leads have not yet been looked at.",
            "The data gathered support the idea of a larger system, of which only part is known.",
            "The protection of the cave depends on discretion about its position and on limiting visits.",
            "We recommend that monitoring continues and that the survey is reissued after each round of work.",
            "Exploration is far from over, and the present survey should be read as a stage.",
            "Good relations with the landowner are the reason any of this work was possible, and keeping them matters more than any single trip.",
        ])}");

        var authors = people.Count > 0 ? $"Authors: {JoinNames(people, 5)}. " : string.Empty;
        lines.Add($"{authors}Sources: trip reports and survey books in the club library, up to {y}; cave survey at 1:{rng.Pick(MapScales)}, BCRA grade 5.");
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
                $"Inventory of club tackle — {place}, {y}.",
                $"List of tackle prepared for {place} ({massif}), {y}.",
                $"Record of the club tackle used at {place}, {massif}, in {y}.",
                $"Tackle store check, {y} — kit drawn for {place} ({massif}).",
            ]),
            rng.Pick(
            [
                "Checked item by item; anything retired is listed separately at the end.",
                "Quantities are those counted in the tackle store, not those of the previous inventory.",
                "The list follows the order of the shelves in the store, so it can be checked easily.",
                "Every rope carries a tag with its year of manufacture and its length measured after washing.",
                "Condition is given in a word or two after each item; anything marked worn is to be looked at before its next use.",
            ]),
            "Ropes and cord:",
        };
        lines.AddRange(Several(
            rng,
            [
                $"Static rope {diameter} mm — {Num(rng, 2, 6)} × {N(rng.Pick(RopeLengths))} m; {rng.Pick(Conditions)}",
                $"Static rope {rng.Pick(RopeDiameters)} mm — {Num(rng, 1, 4)} × {N(rng.Pick(RopeLengths))} m; {rng.Pick(Conditions)}",
                $"Static rope 9 mm (lightweight, for exploration) — {Num(rng, 1, 3)} × {N(rng.Pick(RopeLengths))} m; {rng.Pick(Conditions)}",
                $"Dynamic rope 9.8 mm (climbing and lifelining) — {Num(rng, 1, 3)} × {N(rng.Pick(DynamicLengths))} m; {rng.Pick(Conditions)}",
                $"Lifelines, 11 mm — {Num(rng, 2, 5)} × {N(rng.Pick(LifelineLengths))} m; {rng.Pick(Conditions)}",
                $"Knotted handline, 10 mm — {Num(rng, 1, 3)} × {N(rng.Pick(LifelineLengths))} m; {rng.Pick(Conditions)}",
                $"Accessory cord 6 mm — {Num(rng, 20, 80)} m",
                $"Cord 7 mm for deviations — {Num(rng, 10, 40)} m",
                $"Tubular tape 25 mm — {Num(rng, 10, 50)} m",
                $"Sewn slings, 120 cm — {Num(rng, 6, 24)}; {rng.Pick(Conditions)}",
                $"Rope protectors — {Num(rng, 6, 20)}",
            ],
            3,
            6));

        lines.Add("Rigging hardware:");
        lines.AddRange(Several(
            rng,
            [
                $"Screwgate karabiners — {Num(rng, 20, 80)}",
                $"Steel maillons, 7 mm and 10 mm — {Num(rng, 20, 90)}",
                $"Snaplink karabiners for deviations — {Num(rng, 10, 40)}",
                $"Hangers (plates and rings) — {Num(rng, 20, 90)}",
                $"Spits (self-drilling anchors), 8 mm — {Num(rng, 30, 120)}",
                $"Stainless through-bolts, M8 × 70 — {Num(rng, 20, 100)}",
                $"Stainless resin anchors — {Num(rng, 6, 24)}; resin cartridges — {Num(rng, 2, 8)}",
                $"Cordless hammer drill — {Num(rng, 1, 3)}",
                $"Spare drill batteries — {Num(rng, 2, 6)}",
                $"Drill bits, 8 mm and 10 mm — {Num(rng, 4, 12)}",
                $"Bolting hammer and spit driver — {Num(rng, 2, 5)}",
                $"13 mm spanners — {Num(rng, 3, 8)}",
                $"Wire ladders — {Num(rng, 2, 6)} × {N(rng.Pick(LadderLengths))} m; {rng.Pick(Conditions)}",
                $"Spreaders and wire belays for ladders — {Num(rng, 2, 8)}",
                $"Pulleys — {Num(rng, 2, 6)}",
            ],
            3,
            7));

        lines.Add("Personal kit and lighting:");
        lines.AddRange(Several(
            rng,
            [
                $"Helmets — {Num(rng, 6, 20)}; {rng.Pick(Conditions)}",
                $"Complete SRT kits (descender, jammers, cowstails) — {Num(rng, 4, 12)} sets",
                $"Loan oversuits for novices — {Num(rng, 4, 10)}; {rng.Pick(Conditions)}",
                $"Loan undersuits — {Num(rng, 4, 10)}",
                $"Spare headlamps — {Num(rng, 3, 10)}",
                $"Carbide lamps (museum pieces, working) — {Num(rng, 1, 4)}",
                $"Tackle bags, 25 l and 40 l — {Num(rng, 6, 20)}; {rng.Pick(Conditions)}",
                $"Wetsuits — {Num(rng, 2, 6)}; {rng.Pick(Conditions)}",
                $"Wellingtons, assorted sizes — {Num(rng, 4, 12)} pairs",
                $"Waterproof drums, 6 l — {Num(rng, 6, 20)}",
                $"Belay belts for ladder trips — {Num(rng, 4, 10)}",
            ],
            3,
            6));

        lines.Add("Survey and recording:");
        lines.AddRange(Several(
            rng,
            [
                $"DistoX (calibrated) — {Num(rng, 1, 3)}",
                "Sighting compass and clinometer — 1 set",
                $"30 m fibreglass tape — {Num(rng, 1, 3)}",
                $"Waterproof survey books — {Num(rng, 4, 15)}",
                "Field tablet in a waterproof case — 1",
                $"Slave flashguns — {Num(rng, 2, 5)}",
                $"Digital thermometer with probe — {Num(rng, 1, 3)}",
                $"Temperature loggers — {Num(rng, 2, 8)}",
                $"Fluorescein (tracer dye) — {Num(rng, 1, 4)} kg",
                $"Activated-charcoal detectors — {Num(rng, 8, 30)}",
                $"Baited traps for invertebrates — {Num(rng, 10, 30)}",
                $"Conservation tape — {Num(rng, 2, 8)} rolls",
                $"Reflective station markers — {Num(rng, 20, 120)}",
            ],
            3,
            6));

        lines.Add("Camp, digging and safety:");
        lines.AddRange(Several(
            rng,
            [
                $"First-aid kits — {Num(rng, 2, 5)}",
                $"Survival bags — {Num(rng, 10, 30)}",
                "Group shelter — 1",
                "Rescue stretcher — 1",
                $"Cave telephone, single wire — 1 set, {N(rng.Pick(CableLengths))} m of cable",
                $"Camp tents — {Num(rng, 2, 6)}",
                $"Gas stoves — {Num(rng, 2, 4)}",
                $"Gas cylinders — {Num(rng, 4, 12)}",
                $"Inflatable dinghy — 1; {rng.Pick(Conditions)}",
                $"Large tarpaulin for the camp kitchen — {Num(rng, 1, 2)}",
                $"Digging kit: drag trays — {Num(rng, 2, 5)}, buckets — {Num(rng, 4, 12)}, crowbar — 1",
                $"Scaffold tubes and clips for shoring — {Num(rng, 6, 30)} lengths",
            ],
            3,
            6));

        lines.Add(string.Join(' ', Several(
            rng,
            [
                $"Retired: {Num(rng, 2, 4)} ropes (sheath wear) and {Num(rng, 2, 9)} karabiners (play in the gate).",
                "Two hangers are missing against the previous inventory.",
                "To buy: stainless anchors, drill batteries, conservation tape.",
                "Ropes more than ten years old have been cut up and kept only for hauling bags.",
                "Kit lent to the novices' course has all come back.",
                $"The {diameter} mm rope used on the last trip needs washing and measuring again.",
                "The first-aid kits have been restocked; expiry dates are written on the lids.",
                "The ladders were checked rung by rung; one has a cracked rung and is marked not for use.",
                "Maillons showing rust have been pulled out and scrapped.",
            ],
            2,
            3)));
        lines.Add($"Checked by {Someone(rng, people, "the tackle officer")}, {y}. {rng.Pick(
        [
            "Next check: before the first vertical trip of the coming year.",
            "The inventory is redone after every camp.",
            "Anything found missing on return goes in the tackle store book.",
            "Tackle comes back washed and dry.",
            "Tackle is signed out and signed in; no exceptions.",
        ])}");
        return lines;
    }

    private static List<string> BiologyNote(TestDataRng rng, string cave, string massif, int year, IReadOnlyList<string> people)
    {
        var y = N(year);
        var lines = new List<string>
        {
            $"Biological note — {cave}, {massif}, {y}.",
            string.Join(' ', Several(
                rng,
                [
                    $"The observations were made on a single visit of {Num(rng, 3, 7)} hours, with no capture and no handling of animals.",
                    "The count was made by eye, in dim light, by two observers working independently.",
                    "The visit followed the usual monitoring route, stopping at the fixed points set on earlier visits.",
                    "Clusters of bats were photographed for counting later from the image.",
                    "We moved quietly along the wall opposite the roost, without stopping beneath it.",
                    "The count was made under the licence held by the count leader; nobody else approached the roost.",
                    "Pools were searched by torchlight for a fixed five minutes each.",
                ],
                2,
                3)),
            "Identifications are to species only where identification by eye is safe; the rest are given to genus or group.",
            people.Count > 0 ? $"Recorders: {JoinNames(people, 5)}." : "Recorders: two members of the club.",
            "Bats:",
        };

        foreach (var species in Several(rng, BatSpecies, 2, 4))
        {
            lines.Add($"— {species}: {Num(rng, 2, 240)} counted, near {Mid(ChamberName(rng))}.");
        }

        lines.Add("Invertebrates:");
        foreach (var (taxon, aquatic) in Several(rng, Invertebrates, 3, 5))
        {
            lines.Add($"— {taxon}: {rng.Pick(Abundance)}, {rng.Pick(aquatic ? WetHabitats : DryHabitats)}.");
        }

        lines.Add($"Air temperature: {Dec(rng, 60, 110)} °C; relative humidity: {Num(rng, 90, 99)}%.");
        lines.Add(string.Join(' ', Several(
            rng,
            [
                "The guano beneath the roost is fresh and a few centimetres deep.",
                "No signs of recent disturbance were seen.",
                "The remains of a fire were found at the entrance; we recommend a notice there.",
                "The roost appears stable compared with the previous count.",
                "Numbers are lower than at the previous count; the difference could come from the time of the visit.",
                "A few individuals carried rings; the numbers could not be read without handling.",
                "Three baited traps were left and will be lifted on the next visit.",
                "The guano supports a rich fauna of mites and springtails, not sampled on this occasion.",
                "Droppings on the conservation tape show that the bats also use the taped-off grotto.",
                "The records will be passed to the county recorder in the usual format.",
            ],
            2,
            3)));
        lines.Add(string.Join(' ', Several(
            rng,
            [
                "We recommend that the roost chamber is avoided during the maternity and hibernation periods.",
                "We recommend repeating the count at the same points and at the same interval.",
                "Specimens collected will be identified by a specialist; the results will be added to this note.",
                "The visitor route should be moved to the wall opposite the roost.",
                "Flash photography in the roost chamber should be ruled out in the access conditions.",
                "A logger left in the roost chamber would show how far the temperature moves through the year.",
            ],
            1,
            2)));
        lines.Add($"Note written by {Someone(rng, people, "the monitoring team")}, {y}.");
        return lines;
    }

    private static List<string> MeetingMinutes(TestDataRng rng, string place, string massif, int year, IReadOnlyList<string> people)
    {
        var y = N(year);
        var keeper = Someone(rng, people, "the club secretary");
        var apologies = rng.Between(0, 4) switch
        {
            0 => "No apologies were received.",
            1 => "One apology was received.",
            var several => $"Apologies were received from {N(several)} members.",
        };
        var lines = new List<string>
        {
            rng.Pick(
            [
                $"Minutes of the committee meeting held in {y}, concerning the work at {place} ({massif}).",
                $"Minutes of the club meeting of {y}; main business: {place}, {massif}.",
                $"Minutes taken in {y} at the meeting to plan the work at {place} ({massif}).",
                $"Minutes of a meeting of the committee, {y}. Main item: {place} ({massif}).",
            ]),
            people.Count > 0
                ? $"Present: {JoinNames(people, 8)}, and {Num(rng, 3, 14)} other members. The meeting was quorate."
                : $"Present: {Num(rng, 7, 26)} voting members; the meeting was quorate.",
            $"{apologies} The meeting opened at {Clock(rng, 19, 20)}, with the chair presiding.",
            rng.Pick(
            [
                "The minutes of the previous meeting were read and agreed as a true record.",
                "The minutes of the previous meeting were taken as read and signed by the chair.",
                "The minutes of the previous meeting were agreed, with one correction to a name.",
                "Matters arising from the previous minutes are dealt with under the items below.",
            ]),
            "Agenda:",
        };

        (string Item, string[] Notes)[] agenda =
        [
            ($"Planning the trip to {place}",
            [
                "Timing, numbers and the tackle list were discussed.",
                "A two-day trip with two teams was proposed.",
                "It is still to be confirmed whether the track is passable.",
            ]),
            ("State of the club tackle",
            [
                "Three ropes were retired after the last check.",
                "The inventory is up to date; a few karabiners out on loan are missing.",
                "The purchase of two 60 m ropes was proposed.",
            ]),
            ("Treasurer's report",
            [
                "Subscriptions have been paid by roughly two thirds of the members.",
                "Spending on the camp ran slightly over budget.",
                "The balance allows the proposed tackle to be bought.",
            ]),
            ("Novices' course",
            [
                $"So far {Num(rng, 6, 28)} people have signed up; two more instructors are needed for the practical day.",
                "The programme stays as last year's, with one more session of SRT.",
                "The loan kit is enough for ten novices at a time at most.",
            ]),
            ("Exploration camp",
            [
                $"The camp site stays where it was last year ({massif}).",
                "Names are to be in by the next meeting, with a deposit for food.",
                "A second vehicle is being sought to carry the tackle.",
            ]),
            ("Librarian's report: surveys and trip reports",
            [
                "Only half of the past year's trip reports have been uploaded.",
                "The old surveys will be scanned by the end of the year.",
                "It was asked that every report carries the list of those present and the times in and out.",
            ]),
            ("Access and permits",
            [
                "The application to the landowner's agent has gone in; an answer is expected within two weeks.",
                "The report owed under the previous permit has not yet been sent.",
                "Members were reminded that nobody goes underground without the permit, however close the camp is.",
            ]),
            ("Rescue practice",
            [
                "The practice will be held in an easy cave, with the stretcher and the cave telephone.",
                $"So far {Num(rng, 5, 22)} people have put their names down; roles will be given out a week before.",
                "The first-aid kits are to be restocked by then.",
            ]),
            ("New members",
            [
                $"The meeting considered {Num(rng, 2, 7)} applications for membership; all were accepted.",
                "New members are given a mentor for their first year.",
                "The probationary period and the conditions for joining vertical trips were discussed.",
            ]),
            ("The annual conference",
            [
                "The club will give two talks and put up a display of surveys.",
                "Abstracts are to go in by the organisers' deadline.",
                "Travel is in members' cars, with costs shared.",
            ]),
            ("Work with neighbouring clubs",
            [
                "An invitation to a joint camp has been received; an answer will be given once the meets list is settled.",
                "Survey data from the ground between the clubs' areas will be pooled.",
                "An exchange visit on digging techniques was proposed.",
            ]),
            ("Hut warden's report: the hut and the tackle store",
            [
                "The tackle store needs reorganising; the rope racks are too small.",
                "Cleaning at the hut is by rota, as on the list on the door.",
                "The store key now has two copies, held by the tackle officer and the chair.",
            ]),
            ($"Progress of the survey at {place}",
            [
                "The plan is three quarters drawn; the elevation is still missing.",
                "The data from the last trip have too large a loop closure error and need checking.",
                "The final survey could be ready for the conference, if one more trip takes place.",
            ]),
            ("The club website",
            [
                "The meets list will be kept by one person, so that conflicting entries stop appearing.",
                "Photographs are published only with the agreement of those in them.",
                "Cave locations are not published; the rule was repeated.",
            ]),
            ("The dig",
            [
                "Dig permission from the landowner has been renewed for another year.",
                "Spoil is to be stacked behind the wall, out of sight of the footpath.",
                "The scaffolding at the head of the shaft was inspected and found sound.",
            ]),
            ("Conservation",
            [
                "The tape through the decorated passage is to be renewed on the next trip.",
                "A clean-up of the entrance series was proposed, with bags provided by the club.",
                "SSSI consent for the proposed work is still awaited; nothing starts until it arrives.",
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
                0 => "no abstentions",
                1 => "one abstention",
                var several => $"{N(several)} abstentions",
            };
            var decision = rng.Pick(
            [
                $"Resolved: approved, with {N(votesFor)} votes for and {abstentions}.",
                "Resolved: deferred to the next meeting.",
                $"Action: {Someone(rng, people, "a member of the committee")}, to report at the next meeting.",
                "Carried unanimously.",
                "No decision was taken; the item stays open.",
                $"Action: {Someone(rng, people, "the tackle officer")}, who will come back with a costing.",
                "The proposal was lost; things stay as they are.",
                "Noted; no vote was needed.",
                $"Proposed by {Someone(rng, people, "the chair")} and seconded from the floor; carried.",
                "Agreed, subject to the treasurer confirming the funds.",
            ]);
            lines.Add($"Item {N(i + 1)} — {chosen[i].Item}. {notes} {decision}");
        }

        lines.Add($"Any other business. {string.Join(' ', Several(
            rng,
            [
                "Members were reminded that tackle bags are washed before they go back into the store.",
                "The secretary will circulate the details of the next meeting; members were asked to be on time.",
                "A member proposed an evening of slides from the library.",
                "Thanks were recorded to those who helped move the tackle store.",
                "Members were reminded that trip reports are due within two weeks.",
                "It was asked that borrowed kit is entered in the book, with a name beside it.",
                "A vote of thanks to the hut warden was carried with applause.",
                "The chair reminded members that call-out details are to be left for every trip, however short.",
            ],
            1,
            2))}");
        lines.Add($"The meeting closed at {Clock(rng, 21, 22)}. Minutes taken by {keeper}.");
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
                $"The entrance to {cave}",
                $"{cave} — the entrance",
                $"The entrance seen from the path — {cave}",
                $"The team at the entrance, {cave}",
                $"Rigging the entrance — {cave}",
                $"The shakehole above the entrance ({cave})",
                $"The path up to {cave}",
                $"Camp near {cave}",
                $"Washing kit after the trip — {cave}",
                $"The natural belay at the entrance, {cave}",
                $"Packing tackle bags at {cave}",
                $"{cave}: looking out towards daylight",
                $"The limestone scar above the entrance — {cave}",
                $"The survey station at the entrance, {cave}",
                $"Group photograph at {cave}",
                $"Limestone pavement on the moor above ({cave})",
                $"The approach valley, with {cave} on the right of the picture",
                $"Coming out by headlamp — {cave}",
                $"{cave}, the entrance with a figure for scale",
                $"The sink close to {cave}",
                $"Ropes drying at camp — {cave}",
                $"The farm track towards {cave}",
                $"The first rope, belayed to an ash tree — {cave}",
                $"Mist at the entrance, {cave}",
                $"Changing by the cars — {cave}",
                $"The gate and the stile on the way to {cave}",
            ]);
        }
        else
        {
            var subject = rng.Pick(CaptionSubjects);
            caption = rng.Pick(
            [
                $"{UpperFirst(subject)} at {Mid(chamber)}, {cave}",
                $"{cave}, {chamber}: {subject}",
                $"{chamber} — {subject} ({cave})",
                $"{UpperFirst(subject)} — {chamber}",
                $"{chamber}, {cave}",
                $"{cave} — {chamber}: {subject}",
                $"{UpperFirst(subject)}. {chamber}, {cave}",
                $"{UpperFirst(subject)} near {Mid(chamber)}",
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
                $"Small correction: the pitch is {N(depth)} m, not {N(depth + rng.Between(2, 15))}; I measured it with the tape.",
                "I think the day given for the trip is wrong; my logbook has a different one.",
                "My name is spelt wrongly in the list of those present; please correct it.",
                $"On leg {Num(rng, 3, 140)} the bearing looks 180° out — check the book.",
                "The chamber in the photograph isn't the one in the title; it's the one after the squeeze.",
                $"The correct length is {N(length)} m; the figure in the text is from the old survey.",
                "Careful, the sketch has north drawn the wrong way round.",
                "Two people are missing from the team; they came on the second day.",
                "The paragraph about the sump is from a different trip; the notes have been mixed up.",
                "There are two stations with the same number in the table.",
                "The entrance altitude doesn't match the one on the cave record.",
                "The title says survey, but the report is about re-rigging.",
                $"The rope on the big pitch is {N(rng.Pick(RopeLengths))} m, not what the rigging guide says.",
                "We were out an hour later than it says here, though it changes nothing important.",
                "The second pitch has a Y-hang and one rebelay, not two; the rigging guide needs changing.",
                "It was a duck, not a sump — there were a good few centimetres of airspace.",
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
        return $"I have read the document with great care and have a few remarks, which I am writing here so that they stay beside it. {firstHalf}\n\n{secondHalf} Thank you once again for the work, and for the patience to read this far.";
    }

    /// <summary>
    /// The name of a place inside a cave — a chamber, a passage, a pitch — as British explorers
    /// give them: a plain word for the kind of place and something in front of it ("Mud Hall",
    /// "The Great Chamber", "Fourth Pitch", "Surveyor's Delight"), or a plural that stands alone
    /// ("The Canals"). A name that begins with "The" is returned with the capital, as a survey
    /// prints it.
    /// </summary>
    public static string ChamberName(TestDataRng rng)
    {
        ArgumentNullException.ThrowIfNull(rng);
        var roll = rng.NextDouble();
        if (roll < 0.10)
        {
            return rng.Pick(ChamberPlurals);
        }

        if (roll < 0.23)
        {
            return $"{rng.Pick(ChamberOrdinals)} {rng.Pick(OrdinalWords)}";
        }

        if (roll < 0.36)
        {
            return $"{rng.Pick(ChamberPossessives)} {rng.Pick(PossessiveWords)}";
        }

        var word = rng.Pick(ChamberWords);
        var stem = word[..Math.Min(4, word.Length)];
        while (true)
        {
            var qualifier = roll < 0.68 ? rng.Pick(ChamberNouns) : rng.Pick(ChamberAdjectives);

            // "Upstream Streamway" and "Rift Rift" are drawn again rather than kept.
            if (qualifier.Contains(stem, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Only a described place takes the article: "The Great Chamber", but "Mud Hall".
            return roll >= 0.68 && rng.Chance(0.3) ? $"The {qualifier} {word}" : $"{qualifier} {word}";
        }
    }

    // ---------------------------------------------------------------------------------------
    // Albums, cabinets
    // ---------------------------------------------------------------------------------------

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
            $"{subject} — photographs",
            $"Photographs: {subject}",
            $"Photo album — {subject}",
            $"{subject}: pictures from underground",
            $"{subject} — a selection",
            $"{subject} (album)",
            $"{subject} — entrances, passages, people",
            $"{subject}: trip photographs",
            $"Scanned slides — {subject}",
            $"{subject} — behind the scenes",
            $"Pictures for the library: {subject}",
            $"{subject} — the best frames",
            $"{subject}: underground and surface",
            $"Photo diary — {subject}",
            $"{subject} — prints and negatives",
        ]);
    }

    /// <summary>The name of a document cabinet kept by a club or for an area.</summary>
    public static string CabinetName(TestDataRng rng, string clubOrArea)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(clubOrArea);
        return rng.Pick(
        [
            $"Archive — {clubOrArea}",
            $"{clubOrArea} — archive",
            $"{clubOrArea} — documents",
            $"Survey chest — {clubOrArea}",
            $"{clubOrArea} — reports and surveys",
            $"Filing cabinet — {clubOrArea}",
            $"{clubOrArea} — library",
            $"{clubOrArea} — records",
            $"Field archive — {clubOrArea}",
            $"{clubOrArea} — surveys, reports, photographs",
            $"Card index — {clubOrArea}",
            $"Logbooks — {clubOrArea}",
            $"{clubOrArea} — club library",
        ]);
    }

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Num(TestDataRng rng, int min, int maxInclusive) => N(rng.Between(min, maxInclusive));

    /// <summary>A number with one decimal and a decimal point, drawn in tenths: (60, 105) gives "6.0" to "10.5".</summary>
    private static string Dec(TestDataRng rng, int minTenths, int maxTenths)
    {
        var tenths = rng.Between(minTenths, maxTenths);
        return $"{N(tenths / 10)}.{N(tenths % 10)}";
    }

    /// <summary>A time of day on a round minute, as people note it afterwards: "9:30", "21:15".</summary>
    private static string Clock(TestDataRng rng, int fromHour, int toHour) =>
        $"{Num(rng, fromHour, toHour)}:{rng.Pick(ClockMinutes)}";

    /// <summary>
    /// An inner place name as it reads inside a sentence: the article of "The Canals" loses its
    /// capital after "beyond" or "at", and a name without one is left alone.
    /// </summary>
    private static string Mid(string name) =>
        name.StartsWith("The ", StringComparison.Ordinal) ? $"the {name[4..]}" : name;

    /// <summary>
    /// Names as an English enumeration ("A, B and C"); beyond <paramref name="max"/> the rest are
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
            var others = rest == 1 ? "one other" : $"{N(rest)} others";
            return $"{string.Join(", ", names.Take(max))} and {others}";
        }

        return $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";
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

    /// <summary>What a trip was for, as a word that stands before "trip", "camp" or "team".</summary>
    private static readonly string[] TripActivities =
    [
        "survey", "exploration", "rigging", "photography", "aven-climbing", "digging", "reconnaissance",
        "training", "monitoring", "resurvey", "conservation", "dye-tracing", "anchor-testing", "diving",
    ];

    private static readonly string[] TitleSuffixes =
    [
        " (part 1)", " (part 2)", " — revised", " — draft", " (with additions)", " — archive copy",
    ];

    /// <summary>What a trip set out to do, as a verb phrase that follows "to".</summary>
    private static readonly string[] Goals =
    [
        "continue the survey in the upstream passages",
        "resurvey the entrance series to BCRA grade 5",
        "replace the old spits on the pitches with resin anchors",
        "climb the aven left unexplored on the previous trip",
        "push the dig at the terminal choke",
        "check a draught reported at the far end",
        "photograph the larger chambers for the club library",
        "take water samples and record temperatures",
        "close the survey loop between the two levels",
        "explore the lead found beyond the bedding plane",
        "tick off the question marks left on the old survey",
        "give the newer members some SRT practice on real pitches",
        "inspect the anchors and replace the fixed ropes",
        "look for a connection with the neighbouring cave",
        "place permanent survey stations at the main junctions",
        "clear the entrance passage of flood debris",
        "draw the cross-sections missing from the survey",
        "measure the flow in the streamway",
        "renew the conservation tape through the decorated passages",
        "carry a diver's kit to the downstream sump for a first look",
    ];

    private static readonly string[] Incidents =
    [
        "There were no incidents.",
        "No incidents, though a spare lamp did see use.",
        "The only incident: a tackle bag dropped down the pitch, recovered undamaged.",
        "One of the team turned an ankle slightly on the scree, on the surface.",
        "A rope was found rubbing on a ledge and has been retired.",
        "The drill batteries gave out sooner than we expected.",
        "We were two hours behind the stated time, and the surface party was told in good time.",
        "A stone knocked down the entrance pitch reminded us to clear the pitch head before descending.",
        "Nobody came to harm, though the cold water made itself felt towards the end.",
        "The DistoX misbehaved after a soaking; the last legs were taken with the spare compass and clinometer.",
        "A descender was left at the foot of the pitch and will be collected next time.",
        "Nothing to report, apart from a wellington lost in the mud and found again after ten minutes.",
        "The call-out time was nearly missed; next time we allow an hour more.",
    ];

    private static readonly string[] SectionRemarks =
    [
        "canyon cross-section", "boulder floor", "low passage in mud", "streamway, knee-deep",
        "rigged pitch, measured down the rope", "heavily decorated, drawn in detail", "aven not climbed, height estimated",
        "bedding plane, short legs", "narrow meander, legs taken diagonally", "large chamber, radial legs from the centre",
        "dry fossil passage", "scree slope, stations on stable blocks", "phreatic tube, easy going",
        "tight rift, instruments passed from hand to hand",
    ];

    private static readonly string[] Leads =
    [
        "aven of about 10 m, not climbed", "window 6 m up", "draughting squeeze",
        "low wet side passage", "pitch sounded with a stone, about 15 m", "way on choked with clay",
        "sump", "meander too tight, needs enlarging", "ledge seen from below, not reached",
        "water sinking among boulders", "roof passage, needs bolting", "echoing rift, too tight for now",
        "duck with very little airspace", "inlet too low to follow without digging",
    ];

    /// <summary>Who issues a permit — a role, never a named body, so no permit can pass for a real one.</summary>
    private static readonly string[] Issuers =
    [
        "the landowner's agent",
        "the conservation officer of the protected site",
        "the access officer for the cave",
        "the estate office",
        "the warden of the nature reserve",
        "the management committee of the protected site",
        "the keyholder acting for the landowner",
    ];

    private static readonly string[] PermitPurposes =
    [
        "cave survey and updating of the plan",
        "exploration and photographic recording",
        "monitoring of the bat roosts",
        "collection of water and sediment samples, in minimal quantities",
        "replacement of the anchors on the vertical route with stainless resin anchors",
        "scientific study, as set out in the attached proposal",
        "recording of the cave fauna",
        "microclimate measurements",
        "inspection of the state of conservation of the formations",
        "dye tracing to establish the underground drainage",
        "digging at the agreed site, with spoil stacked where shown on the plan",
        "renewal of conservation tape and removal of old rubbish",
    ];

    private static readonly string[] PermitConditions =
    [
        "Access is by the taped route only; areas with fragile formations are not to be crossed.",
        "No formations, fossils or fauna are to be removed, other than as expressly stated in this permit.",
        "Lighting is to be electric only; carbide lamps are not permitted.",
        "All waste, including organic waste, is to be carried out of the cave.",
        "During the bat hibernation period there is no access to the chambers holding roosts.",
        "New anchors are to be of stainless steel only and are to be listed in the report.",
        "Survey marks are to be discreet and made with materials that do not damage the rock.",
        "Flash photography of bat roosts is not permitted.",
        "The party is to tell the contact person when it enters the cave and when it leaves.",
        "Permit holders are responsible for their own safety; the issuer provides neither equipment nor rescue cover.",
        "Digging and the enlargement of passages need the written agreement of the issuer.",
        "The entrance gate is to be locked on leaving and the key returned the same day.",
        "Underground camping is allowed only at the place agreed in advance.",
        "The size of the party cannot be increased without a new application.",
        "Any palaeontological or archaeological find is to be reported within 48 hours and left untouched.",
        "Equipment is to be cleaned and disinfected before entry, so that nothing is carried from one cave to another.",
        "The exact position of the entrance is not to be published or passed to third parties.",
        "No fires are to be lit at the entrance or in the shakehole.",
        "Vehicles are to be parked where the landowner directs, gates left as found, and dogs left at home.",
        "The fencing around the entrance is to be left stock-proof.",
        "Novices are to be accompanied, with no more than two to each experienced caver.",
    ];

    private static readonly int[] ReportDays = [30, 45, 60, 90];

    private static readonly string[] ContactAddresses =
    [
        "access@example.org", "permits@example.org", "estate@example.org", "warden@example.org", "conservation@example.org",
    ];

    private static readonly string[] ArticleTopics =
    [
        "the morphology of the passages", "the history of exploration", "the movement of water", "the sediment deposits",
        "the speleothems", "the microclimate", "the cave fauna", "the relation to the surface landforms",
        "the development of the system", "the state of conservation", "the survey and its accuracy",
    ];

    private static readonly string[] MapScales = ["200", "500", "1000"];

    private static readonly string[] RopeDiameters = ["9.5", "10", "10.5", "11"];

    private static readonly int[] RopeLengths = [15, 20, 25, 30, 40, 50, 60, 80, 100, 200];

    private static readonly int[] DynamicLengths = [40, 50, 60];

    private static readonly int[] LifelineLengths = [15, 20, 25, 30, 40];

    private static readonly int[] LadderLengths = [5, 8, 10];

    private static readonly int[] CableLengths = [300, 500, 800, 1000];

    /// <summary>The state of an item of tackle, as a tackle officer notes it; the usual answer is listed more than once.</summary>
    private static readonly string[] Conditions =
    [
        "good", "good", "good", "fair", "fair", "worn but serviceable", "worn", "new", "as new",
        "fair, some fuzzing of the sheath", "to be inspected", "serviceable",
    ];

    /// <summary>Bats, written to begin a list line.</summary>
    private static readonly string[] BatSpecies =
    [
        "Greater horseshoe bat (Rhinolophus ferrumequinum)",
        "Lesser horseshoe bat (Rhinolophus hipposideros)",
        "Daubenton's bat (Myotis daubentonii)",
        "Natterer's bat (Myotis nattereri)",
        "Brown long-eared bat (Plecotus auritus)",
        "Whiskered bat (Myotis mystacinus)",
        "Brandt's bat (Myotis brandtii)",
        "Whiskered or Brandt's bat, not separated",
        "Myotis sp., not determined",
    ];

    /// <summary>
    /// Invertebrates, written to begin a list line, each with whether it lives in water — so that
    /// no shrimp is recorded on rotting wood and no spider in a pool.
    /// </summary>
    private static readonly (string Taxon, bool Aquatic)[] Invertebrates =
    [
        ("Amphipods of the genus Niphargus", true),
        ("Niphargus fontanus", true),
        ("The cave isopod Proasellus cavaticus", true),
        ("Flatworms", true),
        ("Springtails (Collembola)", false),
        ("Millipedes", false),
        ("Cave spiders (Meta menardi)", false),
        ("Money spiders (Porrhomma sp.)", false),
        ("Woodlice (Androniscus dentiger)", false),
        ("Herald moths (Scoliopteryx libatrix)", false),
        ("Tissue moths (Triphosa dubitata)", false),
        ("Harvestmen", false),
        ("Fungus gnats (Speolepta leptogaster)", false),
        ("Mosquitoes (Culex pipiens)", false),
        ("Ground beetles", false),
        ("Mites", false),
        ("Snails with translucent shells", false),
    ];

    private static readonly string[] Abundance =
    [
        "a few", "numerous", "a single one", "frequent", "scarce", "in small groups", "abundant",
    ];

    private static readonly string[] WetHabitats =
    [
        "in the pools", "in the gravel of the streamway", "in a drip-fed pool", "in still water beside the stream",
        "under stones in the stream",
    ];

    private static readonly string[] DryHabitats =
    [
        "on rotting wood", "on guano", "on the damp walls of the entrance zone", "under stones, on mud",
        "on the roof, in the first 30 m", "on flowstone", "in the far reaches, on damp mud", "among flood debris",
        "in crevices just inside the entrance",
    ];

    /// <summary>What a picture from inside shows; lower case, so it can stand first or after a colon.</summary>
    private static readonly string[] CaptionSubjects =
    [
        "stalactites and stalagmites", "calcite column", "translucent curtains", "gours full of clear water",
        "cave pearls", "aragonite crystals", "flowstone cascade", "helictites", "moonmilk on the wall",
        "straws in the roof", "calcite canopy", "candle stalagmite", "potholes in the stream bed",
        "scallops on the wall", "old water level", "fallen blocks", "mud bank with old bootprints",
        "old bones, left where they lie", "the team surveying", "lunch stop", "abseiling the pitch",
        "prusiking out", "regrouping before the squeeze", "taking a survey leg", "sketching in the survey book",
        "crossing on the traverse line", "passing the tackle bags", "rigging the Y-hang", "rebelay above the water",
        "first one down at the foot of the pitch", "bats in the roof", "a Niphargus in a pool",
        "cave spider with its egg sac", "back-lighting with two flashes", "figure in silhouette",
        "old survey station", "conservation tape along the path", "ladder and lifeline on the short pitch",
        "the digging face, with drag tray", "through the duck, helmet off", "diver kitting up at the sump",
    ];

    private static readonly string[] CaptionSuffixes =
    [
        ", archive photograph", ", long exposure", ", scanned from a slide", ", detail", ", wide view",
        ", uncropped",
    ];

    private static readonly string[] CommentThanks =
    [
        "Thanks for the report!", "Thanks for uploading this.", "Very useful, thank you!", "Well done to the team!",
        "Cracking trip!", "Good solid work, that.", "Excellent stuff.",
        "At last we have this one in the library.", "Cheers for this!", "Brilliant, just what I was looking for.",
        "Hats off for the effort.", "Thanks to those who carried and those who wrote.", "Nice one, all.",
    ];

    private static readonly string[] CommentFollowUps =
    [
        "Looking forward to the survey.", "Are the photographs somewhere too?", "I'll put it on the reading list for the novices.",
        "See you on the next trip.", "More like this, please.",
        "It took me back to places I haven't seen for years.", "Who's coming next time?",
        "Worth showing at the next meeting.", "I've printed a copy for the paper library.",
        "I can help with the final drawing if needed.", "Good that the times were noted too.", "Read it in one sitting.",
        "The debrief in the pub was nearly as good.",
    ];

    private static readonly string[] CommentQuestions =
    [
        "Were the legs read forwards and back, or one way only?",
        "Has the declination correction been applied to the data?",
        "What loop closure error did you get on the big loop?",
        "Are the stations marked permanently? I couldn't find the one at the entrance last time.",
        "Does the length in the text include the splays, or only the centreline?",
        "Which rope did you use on the big pitch, and how many rebelays does it have now?",
        "Is it worth a look in high water, or does the duck close?",
        "Is the survey at 1:200 or 1:500?",
        "Is there an extended elevation as well, or only the plan?",
        "Can we see the raw data file too?",
        "How long was the walk-in with heavy bags?",
        "Did the aven at the end get climbed after all?",
        "Was the temperature taken with the same thermometer as last time?",
        "Does anyone know whether this year's permit is still valid?",
        "Is the entrance position the one on the record, or was it taken again?",
        "Where did the 60 m rope end up? It isn't in the inventory.",
        "Roughly how many bats were there?",
        "What number is the junction station on the new survey?",
        "Is this drawn to grade 5, or is the far end still a sketch?",
        "Who holds the key at the moment?",
        "Is the Therion file in the library, or only the drawn-up survey?",
    ];

    /// <summary>
    /// Remarks with emoji, kept as their own pool because they are here for the characters: single
    /// code points, a variation selector, a sequence joined with a zero-width joiner, a flag.
    /// </summary>
    private static readonly string[] CommentEmoji =
    [
        "Cracking trip! 👏", "Thanks! 🙏", "🔦🦇 What a lovely roost!", "Mud everywhere 😅", "👍",
        "Count me in next time! 🧗‍♀️", "The survey looks spotless 🗺️✨", "Well done all 🎉🎉🎉", "Cold, wet, perfect ❄️💧🙂",
        "🇫🇷 Greetings from last year's visitors — what a cave!", "Tea and cake afterwards, I hope ☕🍰",
    ];

    /// <summary>The bodies a comment list tends to mishandle: next to nothing, markup, a link, line breaks, capitals.</summary>
    private static readonly string[] CommentOddities =
    [
        "+1",
        "ok",
        "Testing <b>bold</b> & “curly quotes” — do they show properly?",
        "The old survey is scanned here: https://example.org/library/old-survey.pdf",
        "Two points:\n— the sketch has no scale bar;\n— is north magnetic or grid?",
        "THANK YOU!!!",
        "Testing odd characters, having been bitten before: café, naïve, Tŷ Gwyn, £5, 10 °C.",
        "?",
    ];

    /// <summary>
    /// The body of the one very long remark: an old hand's recollections, each sentence standing
    /// on its own so any ten to fifteen of them, in order, still read as one text. All of them
    /// together stay under the length a comment may have.
    /// </summary>
    private static readonly string[] LongCommentSentences =
    [
        "I first went into this cave many years ago, with wire ladders and carbide lamps, and I remember well how hard the first squeeze was.",
        "In those days the survey was drawn at home, on graph paper, from notebooks caked in mud, and a closure error of a few metres felt like a success.",
        "So I am glad that the centreline was started again from the entrance and not simply carried on from the old station, which was hard to find in any case.",
        "I would still ask the team to check the station numbering in the middle section: my old notebook has two series that overlap, and the muddle has found its way into every copy of the survey.",
        "On the big pitch, the left-hand anchor was set in a flake that rang hollow; if it has not been replaced, it deserves a place on the next trip's list.",
        "We felt the draught mentioned here too, but only on cold days, which always made me believe in a second entrance, higher up the hillside.",
        "I looked for it on the surface several times, without luck; a walk over the ground when steam is rising from the fissures might do better.",
        "As for the sump, its level varies a great deal: I once saw it almost a metre lower, when a passage with airspace opened above the water.",
        "We had no kit to pass it then, and on the next trip it was shut again.",
        "I think the level is worth noting on every visit, against a fixed mark, so that we learn when it opens.",
        "The photographs are very good, but a few with a figure for scale would help, above all in the big chambers, where the size cannot be guessed.",
        "As for the bats, the roost moves from one year to the next, so counts made only in the entrance chamber do not tell the whole story.",
        "It would be good to say plainly where people went and where they did not, because in ten years nobody will remember.",
        "The same goes for the ropes left in place: their year, length and condition, in black and white.",
        "I know it sounds pedantic, but it was exactly such details that we lacked when we tried to piece together the history of exploration.",
        "I have some slides at home and two original sketches, which I can bring in for scanning if someone is looking after the library.",
        "One of the sketches shows a side passage that is missing from the new survey; it could have been choked by floods since.",
        "If a checking trip is arranged I will gladly come, at least as far as the foot of the first pitch.",
        "Otherwise I have nothing but praise: it is far more than was done in our day, and the care taken over the data shows.",
        "I would ask the younger members not to hurry the final drawing, and to put the question marks on the survey too, not only what is certain.",
        "An honest survey, unknowns and all, is worth more than a handsome one.",
        "And do keep on good terms with the farm: we were always given tea there, and access has depended on it ever since.",
    ];

    /// <summary>
    /// Plain words for an inner place; the commonest are listed more than once, because a cave has
    /// many more passages and chambers than it has grottoes.
    /// </summary>
    private static readonly string[] ChamberWords =
    [
        "Chamber", "Chamber", "Chamber", "Passage", "Passage", "Passage", "Pitch", "Pitch", "Pitch",
        "Hall", "Crawl", "Crawl", "Rift", "Rift", "Aven", "Aven", "Series", "Series", "Inlet", "Sump",
        "Choke", "Traverse", "Duck", "Squeeze", "Cascade", "Canyon", "Tube", "Gallery", "Junction",
        "Climb", "Streamway", "Grotto", "Oxbow", "Cavern", "Way",
    ];

    /// <summary>What a place is named after: what it is made of, what was found there, what happened on the day.</summary>
    private static readonly string[] ChamberNouns =
    [
        "Mud", "Boulder", "Pillar", "Sand", "Gour", "Crystal", "Echo", "Bat", "Bone", "Straw", "Curtain",
        "Flowstone", "Cobble", "Gravel", "Shale", "Chert", "Draught", "Thunder", "Mist", "Spray", "Fault",
        "Breakdown", "Pebble", "Moonmilk", "Helictite", "Birthday", "Anniversary", "Patience", "Disappointment",
        "Midnight", "Teatime", "Bivouac", "Tackle", "Ladder", "Lifeline", "Candle", "Storm", "Confluence", "Fog",
        "Clay", "Pearl", "Column",
    ];

    private static readonly string[] ChamberAdjectives =
    [
        "Great", "Little", "White", "Black", "Narrow", "Far", "Upper", "Lower", "Dry", "Wet", "Long", "High",
        "Red", "Forgotten", "New", "Old", "Cold", "Hanging", "Muddy", "Collapsed", "Hidden", "Silent", "Main",
        "Final", "Fossil", "Upstream", "Downstream", "North", "South", "East", "West", "Windy", "Sandy", "Lost",
    ];

    /// <summary>Places that are counted on the way down or in: pitches above all, then sumps.</summary>
    private static readonly string[] ChamberOrdinals = ["First", "Second", "Third", "Fourth", "Fifth", "Sixth"];

    private static readonly string[] OrdinalWords =
    [
        "Pitch", "Pitch", "Pitch", "Sump", "Sump", "Choke", "Duck", "Inlet", "Aven", "Cascade", "Traverse",
        "Boulder Choke",
    ];

    /// <summary>
    /// Whose place it is: a trade or a club office, or a surname. The surnames are ordinary ones
    /// chosen for belonging to no well-known passage; alone, they name nobody.
    /// </summary>
    private static readonly string[] ChamberPossessives =
    [
        "Surveyor's", "Digger's", "Novices'", "Treasurer's", "Secretary's", "Diver's", "Shepherd's", "Quarryman's",
        "Poacher's", "Miner's", "Marrick's", "Ostler's", "Pedley's", "Garside's", "Fothergill's", "Dunmore's",
        "Holroyd's", "Scarth's", "Quilter's", "Appleyard's", "Tindall's", "Wragg's", "Ackroyd's",
    ];

    private static readonly string[] PossessiveWords =
    [
        "Crawl", "Crawl", "Rift", "Aven", "Pitch", "Passage", "Squeeze", "Dig", "Way", "Inlet", "Climb",
        "Traverse", "Chamber", "Extension", "Folly", "Delight", "Bypass", "Leap",
    ];

    /// <summary>Names that stand alone, most of them plurals; each carries its article.</summary>
    private static readonly string[] ChamberPlurals =
    [
        "The Canals", "The Cascades", "The Oxbows", "The Wallows", "The Ladders", "The Narrows", "The Gours",
        "The Potholes", "The Bedding Planes", "The Flats", "The Shallows", "The Catacombs", "The Tubes",
        "The Deeps", "The Cobbles", "The Attics", "The Cellars", "The Mud Banks", "The Sand Dunes",
        "The Organ Pipes", "The Rat Runs", "The Stepping Stones", "The Wet Way", "The Dry Way", "The Roof Tunnel",
        "The Upper Series", "The Far Reaches",
    ];
}
