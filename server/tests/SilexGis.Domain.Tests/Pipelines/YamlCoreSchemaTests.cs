// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>A plain scalar read by the YAML 1.2 core schema and by nothing of YAML 1.1.</summary>
public class YamlCoreSchemaTests
{
    [Theory]
    [InlineData("")]
    [InlineData("~")]
    [InlineData("null")]
    [InlineData("Null")]
    [InlineData("NULL")]
    public void The_core_schemas_nulls_are_null(string text)
    {
        var scalar = YamlCoreSchema.Resolve(text);
        scalar.Kind.ShouldBe(YamlScalarKind.Null);
        scalar.Value.ShouldBeNull();
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("False", false)]
    [InlineData("FALSE", false)]
    public void The_core_schemas_booleans_are_booleans(string text, bool expected)
    {
        var scalar = YamlCoreSchema.Resolve(text);
        scalar.Kind.ShouldBe(YamlScalarKind.Boolean);
        scalar.Value!.GetValue<bool>().ShouldBe(expected);
    }

    [Theory]
    [InlineData("0", 0L)]
    [InlineData("250", 250L)]
    [InlineData("+12", 12L)]
    [InlineData("-12", -12L)]
    [InlineData("007", 7L)]
    [InlineData("0o17", 15L)]
    [InlineData("0x1F", 31L)]
    [InlineData("0xff", 255L)]
    [InlineData("9007199254740991", 9_007_199_254_740_991L)]
    [InlineData("-9007199254740991", -9_007_199_254_740_991L)]
    [InlineData("000000000000000000000000000000042", 42L)]
    public void Integers_in_every_core_form_are_integers(string text, long expected)
    {
        var scalar = YamlCoreSchema.Resolve(text);
        scalar.Kind.ShouldBe(YamlScalarKind.Integer);
        scalar.Value!.GetValue<long>().ShouldBe(expected);
    }

    [Theory]
    [InlineData("250.0", 250L)]
    [InlineData("2.5e2", 250L)]
    [InlineData("1.0", 1L)]
    [InlineData("1.", 1L)]
    [InlineData("-0.0", 0L)]
    [InlineData("1E3", 1000L)]
    [InlineData("12.5e1", 125L)]
    [InlineData("0.0e999999", 0L)]
    [InlineData("1250e-1", 125L)]
    [InlineData("1.000000000000000000000", 1L)]
    [InlineData("9.007199254740991e15", 9_007_199_254_740_991L)]
    [InlineData("-9.007199254740991e15", -9_007_199_254_740_991L)]
    [InlineData("1e+0015", 1_000_000_000_000_000L)]
    public void A_number_in_the_float_form_whose_value_is_integral_is_an_integer(string text, long expected)
    {
        var scalar = YamlCoreSchema.Resolve(text);
        scalar.Kind.ShouldBe(YamlScalarKind.Integer);
        scalar.Value!.GetValue<long>().ShouldBe(expected);
    }

    [Theory]
    [InlineData("2.5", 2.5)]
    [InlineData(".5", 0.5)]
    [InlineData("-1.25e-1", -0.125)]
    [InlineData("+3.75", 3.75)]
    public void Other_floats_are_numbers(string text, double expected)
    {
        var scalar = YamlCoreSchema.Resolve(text);
        scalar.Kind.ShouldBe(YamlScalarKind.Number);
        scalar.Value!.GetValue<double>().ShouldBe(expected);
    }

    [Theory]
    [InlineData("9007199254740992")]
    [InlineData("-9007199254740992")]
    [InlineData("99999999999999999999999999")]
    [InlineData("0x20000000000000")]
    [InlineData("0o400000000000000000")]
    [InlineData("1e400")]
    [InlineData("-1e400")]
    [InlineData("1e20")]
    [InlineData("9007199254740992.0")]
    [InlineData("9.007199254740992e15")]
    [InlineData("1e16")]
    [InlineData("1e9999999999")]
    [InlineData("1e-9999999999")]
    [InlineData(".inf")]
    [InlineData(".Inf")]
    [InlineData(".INF")]
    [InlineData("-.inf")]
    [InlineData("+.inf")]
    [InlineData("-.Inf")]
    [InlineData(".nan")]
    [InlineData(".NaN")]
    [InlineData(".NAN")]
    public void Numbers_JSON_cannot_hold_exactly_are_out_of_range(string text)
    {
        var scalar = YamlCoreSchema.Resolve(text);
        scalar.Kind.ShouldBe(YamlScalarKind.OutOfRange);
        scalar.Value.ShouldBeNull();
    }

    // Integral or not is decided on the digits; a double would round these to 250, 1 and 0.
    [Theory]
    [InlineData("250.0000000000000000001")]
    [InlineData("1.0000000000000000001")]
    [InlineData("1e-400")]
    [InlineData("-1e-400")]
    public void A_fraction_a_double_cannot_carry_is_out_of_range_and_not_another_number(string text)
    {
        var scalar = YamlCoreSchema.Resolve(text);
        scalar.Kind.ShouldBe(YamlScalarKind.OutOfRange);
        scalar.Value.ShouldBeNull();
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("no")]
    [InlineData("Yes")]
    [InlineData("on")]
    [InlineData("off")]
    [InlineData("y")]
    [InlineData("n")]
    [InlineData("1:30")]
    [InlineData("2026-12-17")]
    [InlineData("1_000")]
    [InlineData("0b101")]
    [InlineData("0X1F")]
    [InlineData("0O17")]
    [InlineData("-0x1F")]
    [InlineData("1e")]
    [InlineData(".")]
    [InlineData("nul")]
    [InlineData("tRUE")]
    [InlineData(".iNf")]
    [InlineData("12 ")]
    [InlineData("therion/example.thconfig")]
    public void Everything_else_including_the_YAML_1_1_words_is_text(string text)
    {
        var scalar = YamlCoreSchema.Resolve(text);
        scalar.Kind.ShouldBe(YamlScalarKind.Text);
        scalar.Value.ShouldBeNull();
    }

    [Fact]
    public void A_line_break_after_digits_does_not_make_a_number() =>
        YamlCoreSchema.Resolve("12\n").Kind.ShouldBe(YamlScalarKind.Text);
}
