// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>The fixed bytes of the list of what a build reads, which every compile's key is made of.</summary>
public class TherionInputsTests
{
    private static readonly string A = new('a', 64);
    private static readonly string B = new('b', 64);
    private static readonly string C = new('c', 64);

    [Fact]
    public void A_fixed_document_gives_pinned_bytes()
    {
        var document = new TherionInputsDocument(
            1, "caves/demo/demo.thconfig", true, null, null, A, B,
            [new TherionInputFile("caves/demo/demo.th", C, 2210), new TherionInputFile("caves/demo/demo.thconfig", A, 480)]);

        var bytes = TherionInputs.ToBytes(document);

        Encoding.UTF8.GetString(bytes).ShouldBe(
            "{\"schema\":\"silexgis/therion-inputs@1\",\"reader\":1,\"thconfig\":\"caves/demo/demo.thconfig\",\"complete\":true,"
            + "\"reason\":null,\"snapshot\":null,"
            + $"\"buildConfigSha256\":\"{A}\",\"sourceConfigSha256\":\"{B}\",\"files\":["
            + $"{{\"path\":\"caves/demo/demo.th\",\"sha256\":\"{C}\",\"sizeBytes\":2210}},"
            + $"{{\"path\":\"caves/demo/demo.thconfig\",\"sha256\":\"{A}\",\"sizeBytes\":480}}]}}\n");
        bytes[0].ShouldBe((byte)'{');
        bytes[^1].ShouldBe((byte)'\n');
    }

    [Fact]
    public void Files_are_written_in_ordinal_order_whatever_order_they_were_found_in()
    {
        var found = new[] { new TherionInputFile("a.th", A, 1), new TherionInputFile("B.th", B, 2), new TherionInputFile("_c.th", C, 3) };

        var one = TherionInputs.ToBytes(new TherionInputsDocument(1, "x", true, null, null, A, B, found));
        var other = TherionInputs.ToBytes(new TherionInputsDocument(1, "x", true, null, null, A, B, [.. found.Reverse()]));

        other.ShouldBe(one);
        using var json = JsonDocument.Parse(one);
        json.RootElement.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("path").GetString())
            .ShouldBe(["B.th", "_c.th", "a.th"]);
    }

    [Fact]
    public void An_incomplete_document_has_no_files_and_has_the_snapshot()
    {
        var bytes = TherionInputs.ToBytes(new TherionInputsDocument(1, "x", false, TherionInputs.Budget, C, A, B, []));

        using var json = JsonDocument.Parse(bytes);
        json.RootElement.GetProperty("complete").GetBoolean().ShouldBeFalse();
        json.RootElement.GetProperty("reason").GetString().ShouldBe("budget");
        json.RootElement.GetProperty("snapshot").GetString().ShouldBe(C);
        json.RootElement.GetProperty("files").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public void The_members_are_the_schemas_in_its_order_and_its_reasons_are_the_documents()
    {
        using var schema = JsonDocument.Parse(PipelineSchemas.TherionInputsV1);
        var required = schema.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        using var written = JsonDocument.Parse(TherionInputs.ToBytes(new TherionInputsDocument(1, "x", true, null, null, A, B, [])));

        written.RootElement.EnumerateObject().Select(p => p.Name).ShouldBe(required);
        schema.RootElement.GetProperty("properties").EnumerateObject().Select(p => p.Name).ShouldBe(required);
        schema.RootElement.GetProperty("additionalProperties").GetBoolean().ShouldBeFalse();
        schema.RootElement.GetProperty("properties").GetProperty("reason").GetProperty("enum").EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString())
            .ShouldBe(TherionInputs.Reasons);
        schema.RootElement.GetProperty("properties").GetProperty("files").GetProperty("maxItems").GetInt32().ShouldBe(TherionInputs.MaxFiles);
        TherionInputs.ReaderVersion.ShouldBe(1);
    }
}
