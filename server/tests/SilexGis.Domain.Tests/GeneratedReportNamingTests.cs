// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Expeditions;
using SilexGis.Domain.Trips;
using Xunit;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The mark a generated write-up carries in its name — the only thing that tells it from a report
/// a club wrote and uploaded into the same slot — and, for a trip, the name a person reads.
/// </summary>
/// <remarks>
/// Two things read the mark and both delete on what it recognises: regenerating a write-up takes
/// the earlier generated one out of the slot, and deleting the record takes the generated one
/// with it. So what is pinned here is what the mark must never recognise — a hand-written report,
/// and the other kind's write-up — beside what it must.
///
/// Nothing here says two records get different marks, and nothing should: the mark carries the
/// leading characters of an identifier that is ordered by time, so records made within the same
/// minute share them. That is harmless, because the mark is only ever read among the files pinned
/// to one record, and it is the reason no test below asserts otherwise.
/// </remarks>
public class GeneratedReportNamingTests
{
    private static readonly Guid Record = Guid.Parse("01a10f36-84da-7b22-be13-52c4ba6c4301");

    private static readonly DateOnly TripDate = new(2026, 10, 6);

    private static string TripWriteUp(string? language = "en") =>
        TripReportNaming.FileName(Record, "Peștera din Dealul Mare", TripDate, language, "docx");

    [Fact]
    public void A_generated_write_up_is_recognised_by_its_own_kinds_mark()
    {
        var campWriteUp = $"{ExpeditionReportNaming.GeneratedPrefix(Record)}20261006.docx";
        campWriteUp.ShouldBe("expedition-report-01a10f36-20261006.docx");
        campWriteUp.ShouldStartWith(ExpeditionReportNaming.GeneratedPrefix(Record));

        TripReportNaming.IsGenerated(Record, TripWriteUp("en")).ShouldBeTrue();
        TripReportNaming.IsGenerated(Record, TripWriteUp("ro")).ShouldBeTrue();
        TripReportNaming.IsGenerated(Record, TripReportNaming.FileName(Record, null, TripDate, "en", "pdf"))
            .ShouldBeTrue();
    }

    /// <summary>
    /// A trip's write-up is named for the person reading it: what it is in their language, the
    /// trip's title and the trip's date — and the mark, last, which does not change with any of them.
    /// </summary>
    [Fact]
    public void A_trip_write_up_is_named_from_its_title_and_date_in_the_readers_language()
    {
        TripWriteUp("en").ShouldBe("Trip report - Peștera din Dealul Mare - 2026-10-06 - 01a10f36.docx");
        TripWriteUp("ro").ShouldBe("Raport de tură - Peștera din Dealul Mare - 2026-10-06 - 01a10f36.docx");
        TripWriteUp(null).ShouldStartWith("Trip report - ");

        // No title is no empty part.
        TripReportNaming.FileName(Record, "   ", TripDate, "ro", "pdf")
            .ShouldBe("Raport de tură - 2026-10-06 - 01a10f36.pdf");
    }

    /// <summary>
    /// A title is typed by a person and may hold what one or another system refuses in a file name,
    /// or run on for a paragraph. The name keeps what it can and stays a name every system takes.
    /// </summary>
    [Theory]
    [InlineData("A/B: C*D?", "A B C D")]
    [InlineData("  ..Tura \"mare\" <1>|2  ", "Tura mare 1 2")]
    [InlineData("Tura\tde\nnoapte.", "Tura de noapte")]
    public void A_title_that_could_not_stand_in_a_file_name_is_made_safe(string title, string kept)
    {
        TripReportNaming.FileName(Record, title, TripDate, "en", "docx")
            .ShouldBe($"Trip report - {kept} - 2026-10-06 - 01a10f36.docx");
    }

    [Fact]
    public void A_long_title_is_cut_and_the_name_still_carries_its_mark()
    {
        var title = string.Join(' ', Enumerable.Repeat("Galeria", 40));
        var name = TripReportNaming.FileName(Record, title, TripDate, "en", "docx");

        name.Length.ShouldBeLessThan(TripReportNaming.MaxTitleLength + 50);
        name.ShouldEndWith(" - 2026-10-06 - 01a10f36.docx");
        TripReportNaming.IsGenerated(Record, name).ShouldBeTrue();
    }

    /// <summary>
    /// Write-ups filed before the name changed carry the old one; they are still the generated
    /// copy, so regenerating replaces them and deleting the trip takes them along.
    /// </summary>
    [Fact]
    public void A_write_up_named_the_earlier_way_is_still_recognised()
    {
        TripReportNaming.IsGenerated(Record, "trip-report-01a10f36-20261006.docx").ShouldBeTrue();
        // The Romanian word was "Raportul turei" before it became "Raport de tură"; the mark, not
        // the word, is what recognises the copy.
        TripReportNaming.IsGenerated(Record, "Raportul turei - Peștera din Dealul Mare - 2026-10-06 - 01a10f36.docx")
            .ShouldBeTrue();
        TripReportNaming.IsGenerated(Guid.Parse("02b20f36-84da-7b22-be13-52c4ba6c4301"), "trip-report-01a10f36-20261006.docx")
            .ShouldBeFalse();
    }

    /// <summary>
    /// A camp gathers trips, and a trip belongs to a camp — the two kinds of write-up sit a pin
    /// apart. Neither mark may recognise the other's file, even for one and the same identifier.
    /// </summary>
    [Fact]
    public void Neither_kinds_mark_recognises_the_others_write_up()
    {
        var campWriteUp = $"{ExpeditionReportNaming.GeneratedPrefix(Record)}20261006.docx";

        foreach (var language in new[] { "en", "ro" })
        {
            TripWriteUp(language).StartsWith(ExpeditionReportNaming.GeneratedPrefix(Record), StringComparison.Ordinal)
                .ShouldBeFalse();
        }

        TripReportNaming.IsGenerated(Record, campWriteUp).ShouldBeFalse();
    }

    [Theory]
    [InlineData("club-report.txt")]
    [InlineData("report.docx")]
    [InlineData("Trip report 2026.docx")]
    [InlineData("expedition report.pdf")]
    [InlineData("my-trip-report-01a10f36-20261006.docx")]
    [InlineData("Trip report - Peștera din Dealul Mare - 2026-10-06.docx")]
    [InlineData("Raport 01a10f36.docx")]
    [InlineData("")]
    public void A_report_somebody_named_themselves_is_not_recognised(string uploaded)
    {
        TripReportNaming.IsGenerated(Record, uploaded).ShouldBeFalse();
        uploaded.StartsWith(ExpeditionReportNaming.GeneratedPrefix(Record), StringComparison.Ordinal).ShouldBeFalse();
    }

    /// <summary>
    /// An empty mark would recognise every file there is, and what the mark recognises is
    /// deleted. Asked of an identifier with nothing in it too, which is the value a mark would be
    /// built from if a caller ever passed a record it had not loaded.
    /// </summary>
    [Fact]
    public void A_mark_is_never_empty()
    {
        foreach (var id in new[] { Record, Guid.Empty })
        {
            ExpeditionReportNaming.GeneratedPrefix(id).ShouldNotBeNullOrWhiteSpace();
            ExpeditionReportNaming.GeneratedPrefix(id).ShouldEndWith("-");

            // The trip's rule recognises nothing that is not a trip write-up's name.
            TripReportNaming.IsGenerated(id, string.Empty).ShouldBeFalse();
            TripReportNaming.IsGenerated(id, "report.docx").ShouldBeFalse();
        }
    }
}
