// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Json;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Scans;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>The reuse key: what makes two steps' results interchangeable, and nothing else.</summary>
public class StepReuseTests
{
    private static readonly string Sha = new('a', 64);

    private static readonly string OtherSha = new('b', 64);

    private static Dictionary<string, IReadOnlyList<string>> Inputs(params (string Port, string[] Entries)[] ports) =>
        ports.ToDictionary(p => p.Port, p => (IReadOnlyList<string>)p.Entries, StringComparer.Ordinal);

    private static readonly string Params = CanonicalJson.Hash("""{"scale":500,"target":"main"}""");

    private static string Key(
        string type = "therion.compile@2", string? paramsHash = null, Dictionary<string, IReadOnlyList<string>>? inputs = null, string? tool = "6.3.4") =>
        StepReuse.Key(type, paramsHash ?? Params, inputs ?? Inputs(("source", [$"source.tar:{Sha}"])), tool);

    [Fact]
    public void The_key_changes_with_everything_the_result_can_depend_on()
    {
        var key = Key();
        key.ShouldMatch("^[0-9a-f]{64}$");
        Key(type: "therion.render@2").ShouldNotBe(key);
        Key(type: "therion.compile@3").ShouldNotBe(key);
        Key(paramsHash: CanonicalJson.Hash("""{"scale":1000,"target":"main"}""")).ShouldNotBe(key);
        Key(inputs: Inputs(("source", [$"source.tar:{OtherSha}"]))).ShouldNotBe(key);
        Key(inputs: Inputs(("other", [$"source.tar:{Sha}"]))).ShouldNotBe(key);
        Key(tool: "6.3.5").ShouldNotBe(key);
        Key(tool: null).ShouldNotBe(key);
    }

    [Fact]
    public void A_renamed_file_on_a_many_port_is_a_different_input_and_the_files_order_is_not()
    {
        var many = Key(inputs: Inputs(("outputs", [$"plan.pdf:{Sha}", $"cave.lox:{OtherSha}"])));
        Key(inputs: Inputs(("outputs", [$"cave.lox:{OtherSha}", $"plan.pdf:{Sha}"]))).ShouldBe(many);
        Key(inputs: Inputs(("outputs", [$"plan-1.pdf:{Sha}", $"cave.lox:{OtherSha}"]))).ShouldNotBe(many);
    }

    [Fact]
    public void A_single_file_port_contributes_a_list_of_one_like_a_many_port()
    {
        StepReuse.InputEntry("source.tar", Sha).ShouldBe($"source.tar:{Sha}");
        var single = Key(inputs: Inputs(("source", [StepReuse.InputEntry("source.tar", Sha)])));
        single.ShouldBe(Key());
    }

    [Fact]
    public void The_parameters_key_order_does_not_change_the_key()
    {
        var reordered = CanonicalJson.Hash("""{ "target": "main", "scale": 500.0 }""");
        reordered.ShouldBe(Params);
        Key(paramsHash: reordered).ShouldBe(Key());
    }

    [Fact]
    public void The_tool_is_left_out_by_the_caller_for_a_type_whose_result_does_not_depend_on_it() =>
        StepReuse.Key("release.record@1", Params, Inputs(), null).ShouldBe(StepReuse.Key("release.record@1", Params, Inputs(), null));

    [Fact]
    public void The_tool_entry_is_the_version_and_its_environment_when_there_is_one()
    {
        StepReuse.ToolEntry("therion 6.3.4", null).ShouldBe("therion 6.3.4");
        StepReuse.ToolEntry("therion 6.3.4", "3f2a01bc9d44").ShouldBe("therion 6.3.4 [3f2a01bc9d44]");
        StepReuse.ToolEntry(null, "3f2a01bc9d44").ShouldBeNull();
        StepReuse.ToolEntry(null, null).ShouldBeNull();
    }

    [Fact]
    public void Two_environments_are_two_keys_and_none_and_none_are_one()
    {
        var plain = Key(tool: StepReuse.ToolEntry("6.3.4", null));
        var one = Key(tool: StepReuse.ToolEntry("6.3.4", "aaaaaaaaaaaa"));
        var other = Key(tool: StepReuse.ToolEntry("6.3.4", "bbbbbbbbbbbb"));

        one.ShouldNotBe(other);
        one.ShouldNotBe(plain);
        Key(tool: StepReuse.ToolEntry("6.3.4", null)).ShouldBe(plain);
        Key(tool: StepReuse.ToolEntry("6.3.4", "aaaaaaaaaaaa")).ShouldBe(one);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("{}", true)]
    [InlineData("{\"warning\":\"pipeline.outputs_missing\",\"mapTooLarge\":true}", true)]
    [InlineData("{\"warning\":\"pipeline.outputs_missing\",\"mapTooLarge\":false}", false)]
    [InlineData("{\"warning\":\"pipeline.outputs_missing\"}", false)]
    [InlineData("{\"warning\":\"pipeline.outputs_skipped\"}", true)]
    [InlineData("{\"warning\":\"another\"}", true)]
    public void A_result_missing_outputs_for_another_cause_than_a_map_too_large_is_not_kept_for_reuse(string? data, bool kept)
    {
        JsonElement? element = data is null ? null : JsonDocument.Parse(data).RootElement;

        StepReuse.Keeps(element).ShouldBe(kept);
    }
}

/// <summary>The one canonical-JSON hash, moved out of the scan recipes with its values unchanged.</summary>
public class CanonicalJsonTests
{
    [Theory]
    [InlineData("""{"b": 1, "a": [1.0, "x"]}""", "a88dede55f330dbae7d6c99cb78c43213f114625ed11c8fd0b769d117c06bb50")]
    [InlineData("{}", "44136fa355b3678a1146ad16f7e8649e94fb4fc21fe77e8310c060f61caaff8a")]
    [InlineData("""{"rgb": true, "gamma": 0.5}""", "cb4a9e62537bffef13b5d97b94f416d470b3a7ee1817df2666b4e583424f6a6d")]
    public void The_hash_is_sha256_of_the_canonical_text_and_the_scan_recipes_get_the_same(string json, string expected)
    {
        CanonicalJson.Hash(json).ShouldBe(expected);
        ScanRecipes.ParamsHash(json).ShouldBe(expected);
        using var document = JsonDocument.Parse(json);
        ScanRecipes.ParamsHash(document.RootElement).ShouldBe(expected);
    }
}
