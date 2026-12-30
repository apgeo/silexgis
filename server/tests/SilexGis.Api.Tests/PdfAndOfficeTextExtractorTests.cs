// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using NPOI.HSSF.UserModel;
using Shouldly;
using SilexGis.Infrastructure.Documents.Extraction;
using Drawing = DocumentFormat.OpenXml.Drawing;
using Presentation = DocumentFormat.OpenXml.Presentation;
using Word = DocumentFormat.OpenXml.Wordprocessing;
using static SilexGis.Api.Tests.Support.CompoundFileSamples;

namespace SilexGis.Api.Tests;

/// <summary>
/// The readers that stand on a library — the portable document format, the packaged Office
/// formats, and the compound files that predate them.
/// <para>
/// Every sample is written here by the same libraries that read it back, so each is a real file
/// of its format rather than a fixture whose provenance a checkout could change. The one
/// exception is the portable document, assembled byte by byte below because no writer for it is
/// present and because a page that carries a picture and no text — the ordinary condition of a
/// scanned archive — has to be constructed deliberately to be tested at all.
/// </para>
/// </summary>
public class PdfAndOfficeTextExtractorTests
{
    private static readonly TextExtractorSelector Selector = new(
        [
            new PlainTextExtractor(), new OpenDocumentTextExtractor(), new RichTextExtractor(),
            new PdfTextExtractor(), new OfficeOpenXmlTextExtractor(),
            new LegacyOfficeTextExtractor(),
        ]);

    [Theory]
    [InlineData("application/pdf", "pdf")]
    [InlineData("application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "office-open-xml")]
    [InlineData("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "office-open-xml")]
    [InlineData("application/vnd.openxmlformats-officedocument.presentationml.presentation",
        "office-open-xml")]
    [InlineData("application/vnd.ms-excel", "legacy-office")]
    [InlineData("application/msword", "legacy-office")]
    [InlineData("application/vnd.ms-powerpoint", "legacy-office")]
    [InlineData("application/x-ole-storage", "legacy-office")]
    public void A_format_is_dispatched_to_the_reader_that_understands_it(
        string mimeType, string extractor)
    {
        Selector.For(mimeType)?.Name.ShouldBe(extractor);
        Selector.CanExtract(mimeType).ShouldBeTrue();
    }

    /// <summary>
    /// A format nothing reads must report itself as such rather than as a file with no text.
    /// A photograph is the case: it is never queued, because it carries no text layer to read.
    /// It is asserted here beside a format that <em>is</em> handled, because "nothing reads this"
    /// only means anything against a selector that does hand readers back.
    /// </summary>
    [Fact]
    public void A_format_no_reader_handles_is_reported_rather_than_silently_empty()
    {
        Selector.For("image/jpeg").ShouldBeNull();
        Selector.CanExtract("image/jpeg").ShouldBeFalse();

        Selector.For("application/msword").ShouldNotBeNull();
        Selector.CanExtract("application/msword").ShouldBeTrue();
    }

    [Fact]
    public async Task A_portable_document_yields_one_result_page_per_page_of_the_file()
    {
        var pdf = Pdf([TextPage("Pestera Sura Mare"), TextPage("Sala Mare")]);
        using var content = new MemoryStream(pdf);

        var result = await Selector.For("application/pdf")!
            .ExtractAsync(content, CancellationToken.None);

        result.Extractor.ShouldBe("pdf");
        result.Version.ShouldBe(1);
        result.Pages.Count.ShouldBe(2);
        result.Pages[0].PageNumber.ShouldBe(1);
        result.Pages[0].Text.ShouldNotBeNull().ShouldContain("Pestera Sura Mare");
        result.Pages[1].PageNumber.ShouldBe(2);
        result.Pages[1].Text.ShouldNotBeNull().ShouldContain("Sala Mare");
    }

    /// <summary>
    /// A page holding a picture of writing rather than writing is the ordinary condition of a
    /// scanned archive. It has to come back as a numbered page with nothing on it: a failure
    /// would be retried forever, and a missing page would make the file's own numbering wrong
    /// for every page after it.
    /// </summary>
    [Fact]
    public async Task A_page_that_is_only_a_picture_reports_no_text_rather_than_failing()
    {
        var pdf = Pdf([TextPage("Pestera Sura Mare"), PicturePage()]);
        using var content = new MemoryStream(pdf);

        var result = await Selector.For("application/pdf")!
            .ExtractAsync(content, CancellationToken.None);

        // The readable page proves the reading itself worked, so the empty one is a fact about
        // that page rather than about the reader.
        result.Pages.Count.ShouldBe(2);
        result.Pages[0].Text.ShouldNotBeNull().ShouldContain("Pestera Sura Mare");
        result.Pages[1].PageNumber.ShouldBe(2);
        result.Pages[1].Text.ShouldBeNull();
    }

    /// <summary>
    /// Bytes that are not the format they were filed under are unreadable, which is a different
    /// answer from "has no text" — one is worth reading again once the file is replaced, the
    /// other never is.
    /// </summary>
    [Fact]
    public async Task Bytes_that_are_not_a_portable_document_are_reported_as_damaged()
    {
        using var content = new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.4 and then nothing"));

        await Should.ThrowAsync<Exception>(
            () => Selector.For("application/pdf")!.ExtractAsync(content, CancellationToken.None));
    }

    [Fact]
    public async Task A_word_processing_document_yields_its_paragraphs_as_one_page()
    {
        using var content = new MemoryStream(WordDocument());

        var result = await Selector
            .For("application/vnd.openxmlformats-officedocument.wordprocessingml.document")!
            .ExtractAsync(content, CancellationToken.None);

        result.Extractor.ShouldBe("office-open-xml");
        result.Pages.Count.ShouldBe(1);
        result.Pages[0].PageNumber.ShouldBe(1);
        result.Pages[0].Text.ShouldBe("Peștera Șura Mare\nPrima vizită");
    }

    /// <summary>
    /// A cell holding a string keeps an index into the workbook's shared table rather than the
    /// characters, so a reader that took the cell at face value would return numbers.
    /// </summary>
    [Fact]
    public async Task A_workbook_yields_one_page_per_sheet_with_its_shared_strings_resolved()
    {
        using var content = new MemoryStream(SpreadsheetDocumentBytes());

        var result = await Selector
            .For("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")!
            .ExtractAsync(content, CancellationToken.None);

        result.Pages.Count.ShouldBe(2);
        result.Pages[0].PageNumber.ShouldBe(1);
        result.Pages[0].Text.ShouldNotBeNull().ShouldContain("Galerii");
        result.Pages[0].Text.ShouldNotBeNull().ShouldContain("Peștera");
        result.Pages[0].Text.ShouldNotBeNull().ShouldContain("1450");
        result.Pages[1].PageNumber.ShouldBe(2);
        result.Pages[1].Text.ShouldNotBeNull().ShouldContain("Note");
    }

    [Fact]
    public async Task A_presentation_yields_one_page_per_slide_in_presentation_order()
    {
        using var content = new MemoryStream(PresentationBytes());

        var result = await Selector
            .For("application/vnd.openxmlformats-officedocument.presentationml.presentation")!
            .ExtractAsync(content, CancellationToken.None);

        result.Pages.Count.ShouldBe(2);
        result.Pages[0].Text.ShouldBe("Peștera Șura Mare");
        result.Pages[1].Text.ShouldBe("Sala Mare");
    }

    [Fact]
    public async Task A_legacy_workbook_yields_its_cells()
    {
        using var content = new MemoryStream(LegacyWorkbook());

        var result = await Selector.For("application/vnd.ms-excel")!
            .ExtractAsync(content, CancellationToken.None);

        result.Extractor.ShouldBe("legacy-office");
        result.Version.ShouldBe(1);
        result.Pages.Count.ShouldBe(1);
        result.Pages[0].PageNumber.ShouldBe(1);
        result.Pages[0].Text.ShouldNotBeNull().ShouldContain("Galerii");
        result.Pages[0].Text.ShouldNotBeNull().ShouldContain("Peștera Șura Mare");
    }

    /// <summary>
    /// A compound file whose name settled nothing is opened and asked what it is. A workbook is
    /// read; a container holding none of the bodies this reader knows is refused, because
    /// reporting it as a document with no text would hide a file that becomes readable the day
    /// something can read it.
    /// </summary>
    [Fact]
    public async Task A_compound_file_holding_no_readable_body_is_refused_rather_than_read_as_empty()
    {
        using var workbook = new MemoryStream(LegacyWorkbook());
        var readable = await Selector.For("application/x-ole-storage")!
            .ExtractAsync(workbook, CancellationToken.None);
        readable.Pages[0].Text.ShouldNotBeNull().ShouldContain("Galerii");

        using var other = new MemoryStream(
            CompoundFile(("Contents", Encoding.ASCII.GetBytes("no Office body here"))));

        await Should.ThrowAsync<NotSupportedException>(
            () => Selector.For("application/x-ole-storage")!
                .ExtractAsync(other, CancellationToken.None));
    }

    /// <summary>
    /// A word-processor document written by a version too old for the converter behind this
    /// reader is not a damaged file, and the two are recorded against the file differently: one
    /// becomes readable the day a better converter arrives, the other only if the file itself is
    /// replaced. Both answers are asserted here, because the distinction means nothing unless
    /// both are reachable from the same reader.
    /// </summary>
    [Fact]
    public async Task A_word_processor_version_nothing_converts_is_refused_as_unsupported()
    {
        using var tooOld = new MemoryStream(
            CompoundFile(("WordDocument", WordDocumentStream(Word6Version, encrypted: false))));

        await Should.ThrowAsync<NotSupportedException>(
            () => Selector.For("application/msword")!
                .ExtractAsync(tooOld, CancellationToken.None));

        using var damaged = new MemoryStream(
            CompoundFile(("WordDocument", WordDocumentStream(Word97Version, encrypted: false))));

        var failure = await Should.ThrowAsync<Exception>(
            () => Selector.For("application/msword")!
                .ExtractAsync(damaged, CancellationToken.None));
        failure.ShouldNotBeOfType<NotSupportedException>();
    }

    /// <summary>
    /// A locked document is refused before anything tries to parse it. It has to be: the
    /// converter reads the flag and carries on regardless, so what an encrypted body yields is
    /// text-shaped rubbish rather than an error — and rubbish quietly entering a search index is
    /// the one outcome this pipeline exists to prevent. The unlocked file beside it fails for its
    /// own reasons and, the point of the pairing, not for this one.
    /// </summary>
    [Fact]
    public async Task A_password_protected_document_is_refused_rather_than_read_as_nonsense()
    {
        using var locked = new MemoryStream(
            CompoundFile(("WordDocument", WordDocumentStream(Word97Version, encrypted: true))));

        await Should.ThrowAsync<ProtectedContentException>(
            () => Selector.For("application/msword")!
                .ExtractAsync(locked, CancellationToken.None));

        using var unlocked = new MemoryStream(
            CompoundFile(("WordDocument", WordDocumentStream(Word97Version, encrypted: false))));

        var failure = await Should.ThrowAsync<Exception>(
            () => Selector.For("application/msword")!
                .ExtractAsync(unlocked, CancellationToken.None));
        failure.ShouldNotBeOfType<ProtectedContentException>();
    }

    /// <summary>
    /// The same refusal for a presentation, on the evidence the format itself provides: the
    /// record naming the current revision carries one of two documented values, and one of them
    /// says the rest of the file is encrypted.
    /// </summary>
    [Fact]
    public async Task A_password_protected_presentation_is_refused_rather_than_read_as_nonsense()
    {
        using var locked = new MemoryStream(CompoundFile(
            ("PowerPoint Document", new byte[64]),
            ("Current User", CurrentUser(encrypted: true))));

        await Should.ThrowAsync<ProtectedContentException>(
            () => Selector.For("application/vnd.ms-powerpoint")!
                .ExtractAsync(locked, CancellationToken.None));

        using var unlocked = new MemoryStream(CompoundFile(
            ("PowerPoint Document", new byte[64]),
            ("Current User", CurrentUser(encrypted: false))));

        var failure = await Should.ThrowAsync<Exception>(
            () => Selector.For("application/vnd.ms-powerpoint")!
                .ExtractAsync(unlocked, CancellationToken.None));
        failure.ShouldNotBeOfType<ProtectedContentException>();
    }

    /// <summary>
    /// A scanned archive's documents are large — a hundred megabytes of photographed pages is
    /// ordinary, and the installation's own upload limit accepts far more than that. Both of
    /// these formats keep the part that says where everything is at the <em>end</em> of the
    /// file, so a reader handed only the beginning of one finds no pages at all and reports an
    /// intact document as damaged. Nothing here may cut a stored file short.
    /// </summary>
    [Fact]
    public async Task A_portable_document_larger_than_a_reader_may_hold_is_still_read()
    {
        using var content = LargePdf();
        content.Length.ShouldBeGreaterThan(InMemoryBoundBytes);

        var result = await Selector.For("application/pdf")!
            .ExtractAsync(content, CancellationToken.None);

        result.Pages.Count.ShouldBe(1);
        result.Pages[0].Text.ShouldNotBeNull().ShouldContain("Pestera Sura Mare");
    }

    [Fact]
    public async Task A_page_whose_stream_is_compressed_twice_is_read()
    {
        // The positive case beside the one below: a chain of two decoders is ordinary PDF, and a
        // chain that stays within the ceiling reads as any other page does.
        using var content = PdfStream(
            [DeflateTwice(TextPage("Pestera Sura Mare"))], padding: 0, DoubleFlate);

        var result = await Selector.For("application/pdf")!.ExtractAsync(content, CancellationToken.None);

        result.Pages[0].Text.ShouldNotBeNull().ShouldContain("Pestera Sura Mare");
    }

    [Fact]
    public async Task A_page_whose_stream_decodes_past_the_ceiling_is_refused_without_being_decoded()
    {
        // Sixty-five megabytes of blank page content, compressed twice: a couple of kilobytes on
        // disk. Each further compression multiplies what the same upload decodes to by about a
        // thousand, so what is tested here is the ceiling, not the size of the worst file.
        var page = new byte[(int)InMemoryBoundBytes + (1024 * 1024)];
        Array.Fill(page, (byte)' ');
        TextPage("Pestera Sura Mare").CopyTo(page, 0);
        var encoded = DeflateTwice(page);
        encoded.Length.ShouldBeLessThan(64 * 1024);

        using var content = PdfStream([encoded], padding: 0, DoubleFlate);

        await Should.ThrowAsync<ContentTooLargeException>(() => Selector
            .For("application/pdf")!.ExtractAsync(content, CancellationToken.None));
    }

    [Fact]
    public async Task A_document_whose_streams_together_decode_past_its_ceiling_is_refused()
    {
        // Each page well inside the stream ceiling, all of them together past the document's.
        var pages = Enumerable.Range(0, 4).Select(i =>
        {
            var page = new byte[400 * 1024];
            Array.Fill(page, (byte)' ');
            TextPage($"Pagina {i}").CopyTo(page, 0);
            return DeflateTwice(page);
        }).ToList();

        using (var within = PdfStream(pages, padding: 0, DoubleFlate))
        {
            var read = await new PdfTextExtractor(maxStreamBytes: 1024 * 1024, maxDocumentBytes: 8L * 1024 * 1024)
                .ExtractAsync(within, CancellationToken.None);
            read.Pages.Count.ShouldBe(4);
        }

        using var past = PdfStream(pages, padding: 0, DoubleFlate);
        await Should.ThrowAsync<ContentTooLargeException>(() =>
            new PdfTextExtractor(maxStreamBytes: 1024 * 1024, maxDocumentBytes: 1024 * 1024)
                .ExtractAsync(past, CancellationToken.None));
    }

    [Fact]
    public async Task A_package_larger_than_a_reader_may_hold_is_still_read()
    {
        using var content = LargeWordDocument();
        content.Length.ShouldBeGreaterThan(InMemoryBoundBytes);

        var result = await Selector
            .For("application/vnd.openxmlformats-officedocument.wordprocessingml.document")!
            .ExtractAsync(content, CancellationToken.None);

        result.Pages.Count.ShouldBe(1);
        result.Pages[0].Text.ShouldBe("Peștera Șura Mare\nPrima vizită");
    }

    [Fact]
    public async Task A_document_whose_text_expands_a_thousandfold_is_refused_before_it_is_parsed()
    {
        // Sixteen megabytes of one repeated letter store in a few tens of kilobytes. Scaled to
        // gigabytes the same file is a few megabytes of upload that the document library would
        // build into an object tree before anything could stop it; the ratio alone gives it away.
        using var content = WordDocumentWithMarkup(
            16L * 1024 * 1024, _ => $"<w:p><w:r><w:t>{MostCompressibleText}</w:t></w:r></w:p>");
        content.Length.ShouldBeLessThan(CompressedBeyondOrdinaryText);

        await Should.ThrowAsync<ContentTooLargeException>(() => Selector
            .For("application/vnd.openxmlformats-officedocument.wordprocessingml.document")!
            .ExtractAsync(content, CancellationToken.None));
    }

    [Fact]
    public async Task A_document_whose_text_part_is_larger_than_a_reader_may_hold_is_refused()
    {
        // Text that does not compress, so only the declared size can be what refuses it.
        var line = new byte[3 * 1024];
        using var content = WordDocumentWithMarkup(InMemoryBoundBytes + (1024 * 1024), _ =>
        {
            Random.Shared.NextBytes(line);
            return $"<w:p><w:r><w:t>{Convert.ToBase64String(line)}</w:t></w:r></w:p>";
        });

        await Should.ThrowAsync<ContentTooLargeException>(() => Selector
            .For("application/vnd.openxmlformats-officedocument.wordprocessingml.document")!
            .ExtractAsync(content, CancellationToken.None));
    }

    /// <summary>
    /// A package's parts may be called anything: what a part is comes from the relationship that
    /// names it and the content type the package declares for it, not from its extension. A
    /// worksheet stored under a name that does not end in ".xml" is read as a worksheet — which
    /// is what makes it a way past any rule that judged parts by their names.
    /// </summary>
    [Fact]
    public async Task A_worksheet_stored_under_any_name_is_still_read()
    {
        using var content = WorkbookWithSheetPart("xl/worksheets/s1.dat", WorksheetContentType, 1, _ =>
            "<row><c t=\"inlineStr\"><is><t>Galeria Mare</t></is></c></row>");

        var result = await Selector.For(ExcelMimeType)!.ExtractAsync(content, CancellationToken.None);

        result.Pages.Count.ShouldBe(1);
        result.Pages[0].Text.ShouldNotBeNull().ShouldContain("Galeria Mare");
    }

    [Fact]
    public async Task A_worksheet_stored_under_any_name_that_expands_a_thousandfold_is_refused()
    {
        using var content = WorkbookWithSheetPart(
            "xl/worksheets/s1.dat", WorksheetContentType, 16L * 1024 * 1024, _ =>
                $"<row><c t=\"inlineStr\"><is><t>{MostCompressibleText}</t></is></c></row>");
        content.Length.ShouldBeLessThan(CompressedBeyondOrdinaryText);

        await Should.ThrowAsync<ContentTooLargeException>(() => Selector
            .For(ExcelMimeType)!.ExtractAsync(content, CancellationToken.None));
    }

    /// <summary>
    /// A part the package declares as a picture is never parsed, so it is not held to the markup
    /// ceilings; declaring a worksheet as a picture therefore must not get it parsed either —
    /// otherwise the exemption pictures need would be the way past the ceilings.
    /// </summary>
    [Fact]
    public async Task A_worksheet_declared_as_a_picture_is_not_read_as_a_worksheet()
    {
        using var content = WorkbookWithSheetPart("xl/media/s1.png", "image/png", 1, _ =>
            "<row><c t=\"inlineStr\"><is><t>Galeria Mare</t></is></c></row>");

        try
        {
            var result = await Selector.For(ExcelMimeType)!.ExtractAsync(content, CancellationToken.None);
            result.Pages.ShouldAllBe(page => page.Text == null || !page.Text.Contains("Galeria Mare"));
        }
        catch (InvalidDataException)
        {
            // Refusing the package outright keeps the same promise.
        }
        catch (DocumentFormat.OpenXml.Packaging.OpenXmlPackageException)
        {
            // So does the library declining to open it.
        }
    }

    private const string ExcelMimeType =
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private const string WorksheetContentType =
        "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";

    /// <summary>
    /// A workbook of one sheet, written entry by entry so the sheet's part can be given any name
    /// and any declared content type. Its rows are written straight to the entry until it holds
    /// at least <paramref name="markupBytes"/>, so the test never holds the expanded text.
    /// </summary>
    private static MemoryStream WorkbookWithSheetPart(
        string sheetPartName, string sheetContentType, long markupBytes, Func<long, string> row)
    {
        var buffer = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(
            buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            void Entry(string name, string text)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }

            Entry("[Content_Types].xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
                + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>"
                + $"<Override PartName=\"/{sheetPartName}\" ContentType=\"{sheetContentType}\"/>"
                + "</Types>");
            Entry("_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
                + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>"
                + "</Relationships>");
            Entry("xl/workbook.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
                + "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">"
                + "<sheets><sheet name=\"Peșteri\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Entry("xl/_rels/workbook.xml.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
                + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + $"<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"/{sheetPartName}\"/>"
                + "</Relationships>");

            using var sheet = new StreamWriter(archive.CreateEntry(sheetPartName).Open(), new UTF8Encoding(false));
            sheet.Write(
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
                + "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
            long written = 0;
            for (long i = 0; written < markupBytes; i++)
            {
                var next = row(i);
                sheet.Write(next);
                written += next.Length;
            }

            sheet.Write("</sheetData></worksheet>");
        }

        buffer.Position = 0;
        return buffer;
    }

    /// <summary>
    /// A run of one letter, which every compressor stores at far beyond the two hundred to one that
    /// is refused. How far a repeated phrase goes differs with the compressor the runtime picks for
    /// the processor it is on, and on some that is under the ratio these tests are about.
    /// </summary>
    private static readonly string MostCompressibleText = new('a', 64 * 1024);

    /// <summary>
    /// What sixteen megabytes must be stored in for the ratio to be what refuses them. Asserted so
    /// that a compressor that does worse fails on the fixture and not on the reader.
    /// </summary>
    private const long CompressedBeyondOrdinaryText = 16L * 1024 * 1024 / 200;

    /// <summary>
    /// A word processing document whose main part is written as raw markup, paragraph after
    /// paragraph, until it holds at least <paramref name="markupBytes"/>. Written straight to
    /// the part's stream so the test never holds the expanded text itself.
    /// </summary>
    private static MemoryStream WordDocumentWithMarkup(long markupBytes, Func<long, string> paragraph)
    {
        var buffer = new MemoryStream();
        using (var document = WordprocessingDocument.Create(
            buffer, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            using var part = main.GetStream(FileMode.Create, FileAccess.Write);
            using var writer = new StreamWriter(part, new UTF8Encoding(false));
            writer.Write(
                "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>");
            long written = 0;
            for (long i = 0; written < markupBytes; i++)
            {
                var next = paragraph(i);
                writer.Write(next);
                written += next.Length;
            }

            writer.Write("</w:body></w:document>");
        }

        buffer.Position = 0;
        return buffer;
    }

    /// <summary>
    /// The most a reader takes into memory when it cannot read its source a second time. A file
    /// on disk can be read where it lies, so nothing about a stored document is bounded by this
    /// — which is exactly what the two tests above hold it to.
    /// </summary>
    private const long InMemoryBoundBytes = 64L * 1024 * 1024;

    /// <summary>
    /// A one-page document padded past the bound with a comment. The padding sits between the
    /// objects and the cross-reference table, so every recorded offset is still right and a
    /// reader that follows them never looks at it — the file is simply large.
    /// </summary>
    private static MemoryStream LargePdf() =>
        PdfStream([TextPage("Pestera Sura Mare")], InMemoryBoundBytes + (4 * 1024 * 1024));

    /// <summary>
    /// A word processing document padded past the bound by a picture, which is what makes a
    /// real scan large. The bytes are random because a picture does not compress and zeroes
    /// would leave the stored package small enough to prove nothing.
    /// </summary>
    private static MemoryStream LargeWordDocument()
    {
        var buffer = new MemoryStream(capacity: (int)InMemoryBoundBytes + (8 * 1024 * 1024));
        using (var document = WordprocessingDocument.Create(
            buffer, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Word.Document(new Word.Body(
                Paragraph("Peștera Șura Mare"),
                Paragraph("Prima vizită")));

            var image = main.AddImagePart(ImagePartType.Png);
            using var part = image.GetStream(FileMode.Create, FileAccess.Write);
            var chunk = new byte[1024 * 1024];
            for (var written = 0L; written <= InMemoryBoundBytes; written += chunk.Length)
            {
                Random.Shared.NextBytes(chunk);
                part.Write(chunk);
            }
        }

        buffer.Position = 0;
        return buffer;
    }

    /// <summary>A word processing document with two paragraphs.</summary>
    private static byte[] WordDocument()
    {
        var buffer = new MemoryStream();
        using (var document = WordprocessingDocument.Create(
            buffer, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Word.Document(new Word.Body(
                Paragraph("Peștera Șura Mare"),
                Paragraph("Prima vizită")));
        }

        return buffer.ToArray();
    }

    private static Word.Paragraph Paragraph(string text) =>
        new(new Word.Run(new Word.Text(text)));

    /// <summary>A workbook of two sheets, its text held in the shared string table.</summary>
    private static byte[] SpreadsheetDocumentBytes()
    {
        var buffer = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(buffer, SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = document.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();

            var sharedPart = workbookPart.AddNewPart<SharedStringTablePart>();
            sharedPart.SharedStringTable = new SharedStringTable(
                new SharedStringItem(new Text("Peștera")),
                new SharedStringItem(new Text("Note")));

            var first = workbookPart.AddNewPart<WorksheetPart>();
            first.Worksheet = new Worksheet(new SheetData(new Row(
                SharedCell("A1", 0),
                new Cell { CellReference = "B1", CellValue = new CellValue("1450") })));

            var second = workbookPart.AddNewPart<WorksheetPart>();
            second.Worksheet = new Worksheet(new SheetData(new Row(SharedCell("A1", 1))));

            workbookPart.Workbook.AppendChild(new Sheets(
                new Sheet
                {
                    Id = workbookPart.GetIdOfPart(first), SheetId = 1U, Name = "Galerii",
                },
                new Sheet
                {
                    Id = workbookPart.GetIdOfPart(second), SheetId = 2U, Name = "Descrieri",
                }));
        }

        return buffer.ToArray();
    }

    private static Cell SharedCell(string reference, int index) => new()
    {
        CellReference = reference,
        DataType = CellValues.SharedString,
        CellValue = new CellValue(index.ToString(System.Globalization.CultureInfo.InvariantCulture)),
    };

    /// <summary>A presentation of two slides, listed in the order they are shown.</summary>
    private static byte[] PresentationBytes()
    {
        var buffer = new MemoryStream();
        using (var document = PresentationDocument.Create(
            buffer, PresentationDocumentType.Presentation))
        {
            var part = document.AddPresentationPart();
            part.Presentation = new Presentation.Presentation();

            var list = new Presentation.SlideIdList();
            var id = 256U;
            foreach (var line in new[] { "Peștera Șura Mare", "Sala Mare" })
            {
                var slidePart = part.AddNewPart<SlidePart>();
                slidePart.Slide = new Presentation.Slide(
                    new Presentation.CommonSlideData(
                        new Presentation.ShapeTree(
                            new Presentation.Shape(
                                new Presentation.TextBody(
                                    new Drawing.BodyProperties(),
                                    new Drawing.Paragraph(
                                        new Drawing.Run(new Drawing.Text(line))))))));

                list.Append(new Presentation.SlideId
                {
                    Id = id, RelationshipId = part.GetIdOfPart(slidePart),
                });
                id++;
            }

            part.Presentation.SlideIdList = list;
        }

        return buffer.ToArray();
    }

    /// <summary>A compound-file workbook of the kind written before the packaged formats.</summary>
    private static byte[] LegacyWorkbook()
    {
        using var workbook = new HSSFWorkbook();
        var sheet = workbook.CreateSheet("Galerii");
        sheet.CreateRow(0).CreateCell(0).SetCellValue("Peștera Șura Mare");
        sheet.CreateRow(1).CreateCell(0).SetCellValue(1450d);

        var buffer = new MemoryStream();
        workbook.Write(buffer, leaveOpen: true);
        return buffer.ToArray();
    }

    /// <summary>A page whose content stream writes one line of text.</summary>
    private static byte[] TextPage(string line) =>
        Encoding.ASCII.GetBytes($"BT /F1 24 Tf 20 200 Td ({line}) Tj ET");

    /// <summary>
    /// A page whose content stream draws a small greyscale picture and nothing else — the
    /// shape a scanned page has. The sample values are chosen to be printable so this file
    /// stays reviewable as text.
    /// </summary>
    private static byte[] PicturePage() => Encoding.ASCII.GetBytes(
        "q 200 0 0 200 20 20 cm BI /W 2 /H 2 /CS /G /BPC 8 ID ABCD EI Q");

    /// <summary>
    /// A portable document of the given pages, with the cross-reference table its offsets
    /// actually require. Assembled here because nothing in the tree writes this format.
    /// </summary>
    private static byte[] Pdf(IReadOnlyList<byte[]> pageContents)
    {
        using var file = PdfStream(pageContents, padding: 0);
        return file.ToArray();
    }

    /// <summary>
    /// The same document as a stream, optionally padded with a comment of the given length
    /// between the last object and the cross-reference table.
    /// </summary>
    private static MemoryStream PdfStream(IReadOnlyList<byte[]> pageContents, long padding, string filter = "")
    {
        var kids = string.Join(
            ' ', Enumerable.Range(0, pageContents.Count).Select(i => $"{4 + (2 * i)} 0 R"));

        var objects = new List<byte[]>
        {
            Ascii("<</Type/Catalog/Pages 2 0 R>>"),
            Ascii($"<</Type/Pages/Kids[{kids}]/Count {pageContents.Count}>>"),
            Ascii("<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>"),
        };

        for (var i = 0; i < pageContents.Count; i++)
        {
            objects.Add(Ascii(
                "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 300]"
                + $"/Resources<</Font<</F1 3 0 R>>>>/Contents {5 + (2 * i)} 0 R>>"));
            objects.Add(
            [
                .. Ascii($"<</Length {pageContents[i].Length}{filter}>>\nstream\n"),
                .. pageContents[i],
                .. Ascii("\nendstream"),
            ]);
        }

        var file = new MemoryStream(capacity: (int)padding + (64 * 1024));
        var offsets = new List<long>(objects.Count);
        Write(file, Ascii("%PDF-1.4\n"));
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(file.Length);
            Write(file, Ascii($"{i + 1} 0 obj\n"));
            Write(file, objects[i]);
            Write(file, Ascii("\nendobj\n"));
        }

        if (padding > 0)
        {
            // A comment runs to the end of its line, so this is one very long comment: no
            // recorded offset points into it and a reader following the table never sees it.
            Write(file, Ascii("%"));
            var chunk = new byte[64 * 1024];
            Array.Fill(chunk, (byte)'A');
            for (var written = 0L; written < padding; written += chunk.Length)
            {
                file.Write(chunk, 0, (int)Math.Min(chunk.Length, padding - written));
            }

            Write(file, Ascii("\n"));
        }

        var startXref = file.Length;
        Write(file, Ascii($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
        {
            Write(file, Ascii($"{offset:D10} 00000 n \n"));
        }

        Write(file, Ascii(
            $"trailer\n<</Size {objects.Count + 1}/Root 1 0 R>>\nstartxref\n{startXref}\n%%EOF"));

        file.Position = 0;
        return file;
    }

    private const string DoubleFlate = "/Filter[/FlateDecode/FlateDecode]";

    /// <summary>The bytes compressed in the PDF's deflate wrapping, and that result compressed again.</summary>
    private static byte[] DeflateTwice(byte[] bytes) => Deflate(Deflate(bytes));

    private static byte[] Deflate(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(
            output, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(bytes);
        }

        return output.ToArray();
    }

    private static void Write(Stream stream, byte[] bytes) => stream.Write(bytes, 0, bytes.Length);

    private static byte[] Ascii(string value) => Encoding.ASCII.GetBytes(value);
}
