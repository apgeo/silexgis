// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SilexGis.Domain.Pipelines;

/// <summary>What a plain YAML scalar is under the core schema.</summary>
public enum YamlScalarKind
{
    Text,
    Null,
    Boolean,
    Integer,
    Number,

    /// <summary>A number JSON cannot hold exactly — too large, not finite, or not a number at all.</summary>
    OutOfRange,
}

/// <summary>A plain scalar resolved: its kind and, for every kind but text and out-of-range, its JSON value.</summary>
/// <param name="Kind">What the scalar is.</param>
/// <param name="Value">The JSON value; null for text (the text is the value), for null, and for out-of-range.</param>
public readonly record struct YamlScalar(YamlScalarKind Kind, JsonValue? Value);

/// <summary>
/// The YAML 1.2 core schema's reading of a plain scalar, and nothing of YAML 1.1: <c>yes</c>,
/// <c>on</c>, <c>1:30</c>, a date and <c>1_000</c> stay text.
/// </summary>
/// <remarks>
/// Only a plain scalar is resolved; a quoted or block scalar is always text, and the caller never
/// asks. Integers are held to what a JSON reader can hold exactly, ±(2^53 − 1); a number in the
/// float form whose value is integral comes out as an integer, so a schema's <c>integer</c> and
/// code that reads the value as an <see cref="int"/> agree about <c>250.0</c>. Infinity and NaN
/// have no JSON form and are refused rather than turned into text.
/// </remarks>
public static partial class YamlCoreSchema
{
    /// <summary>The largest integer every JSON reader holds exactly.</summary>
    public const long MaxSafeInteger = 9_007_199_254_740_991;

    public static YamlScalar Resolve(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        switch (text)
        {
            case "" or "~" or "null" or "Null" or "NULL":
                return new YamlScalar(YamlScalarKind.Null, null);
            case "true" or "True" or "TRUE":
                return new YamlScalar(YamlScalarKind.Boolean, JsonValue.Create(true));
            case "false" or "False" or "FALSE":
                return new YamlScalar(YamlScalarKind.Boolean, JsonValue.Create(false));
        }

        if (Infinity().IsMatch(text) || NotANumber().IsMatch(text))
        {
            return new YamlScalar(YamlScalarKind.OutOfRange, null);
        }

        if (Decimal().IsMatch(text))
        {
            return Integer(text.TrimStart('+', '-'), 10, negative: text[0] == '-');
        }

        if (Octal().IsMatch(text))
        {
            return Integer(text[2..], 8, negative: false);
        }

        if (Hexadecimal().IsMatch(text))
        {
            return Integer(text[2..], 16, negative: false);
        }

        if (Float().IsMatch(text))
        {
            return FloatForm(text);
        }

        return new YamlScalar(YamlScalarKind.Text, null);
    }

    /// <summary>
    /// A scalar of the float form. Whether it is integral is decided on its digits, never on the
    /// double it rounds to: <c>250.0000000000000000001</c> is not the integer 250, and <c>1e-400</c>
    /// is not zero. A fraction a double cannot carry — one that rounds to an integer, or to zero —
    /// is out of range rather than silently another number.
    /// </summary>
    private static YamlScalar FloatForm(string text)
    {
        var body = text.TrimStart('+', '-');
        var e = body.IndexOfAny(['e', 'E']);
        var mantissa = e < 0 ? body : body[..e];
        var dot = mantissa.IndexOf('.', StringComparison.Ordinal);
        var whole = dot < 0 ? mantissa : mantissa[..dot];
        var fraction = dot < 0 ? "" : mantissa[(dot + 1)..];

        // The value is digits × 10^shift, with the digits' leading and trailing zeros taken off.
        var digits = (whole + fraction).TrimStart('0');
        var significant = digits.TrimEnd('0');
        if (significant.Length == 0)
        {
            return new YamlScalar(YamlScalarKind.Integer, JsonValue.Create(0L));
        }

        // An exponent of more than nine digits puts any non-zero value beyond every range here.
        var exponentText = e < 0 ? "0" : body[(e + 1)..];
        var exponentDigits = exponentText.TrimStart('+', '-').TrimStart('0');
        if (exponentDigits.Length > 9)
        {
            return new YamlScalar(YamlScalarKind.OutOfRange, null);
        }

        var exponent = exponentDigits.Length == 0 ? 0L : long.Parse(exponentDigits, CultureInfo.InvariantCulture);
        if (exponentText.StartsWith('-'))
        {
            exponent = -exponent;
        }

        var shift = exponent - fraction.Length + (digits.Length - significant.Length);
        if (shift >= 0)
        {
            if (significant.Length + shift > 16)
            {
                return new YamlScalar(YamlScalarKind.OutOfRange, null);
            }

            var value = long.Parse(significant, CultureInfo.InvariantCulture);
            for (var i = 0; i < shift; i++)
            {
                value *= 10;
            }

            return value > MaxSafeInteger
                ? new YamlScalar(YamlScalarKind.OutOfRange, null)
                : new YamlScalar(YamlScalarKind.Integer, JsonValue.Create(text[0] == '-' ? -value : value));
        }

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            || !double.IsFinite(number) || number == 0 || Math.Floor(number) == number)
        {
            return new YamlScalar(YamlScalarKind.OutOfRange, null);
        }

        return new YamlScalar(YamlScalarKind.Number, JsonValue.Create(number));
    }

    private static YamlScalar Integer(string digits, int radix, bool negative)
    {
        // Leading zeros carry no value; past them, any number of digits beyond what the largest safe
        // integer needs is out of range before it is converted, so no input makes a long conversion.
        var significant = digits.TrimStart('0');
        var maxDigits = radix switch { 8 => 18, 16 => 14, _ => 16 };
        if (significant.Length > maxDigits)
        {
            return new YamlScalar(YamlScalarKind.OutOfRange, null);
        }

        long value = 0;
        foreach (var c in significant)
        {
            value = (value * radix) + (c <= '9' ? c - '0' : char.ToLowerInvariant(c) - 'a' + 10);
        }

        return value > MaxSafeInteger
            ? new YamlScalar(YamlScalarKind.OutOfRange, null)
            : new YamlScalar(YamlScalarKind.Integer, JsonValue.Create(negative ? -value : value));
    }

    [GeneratedRegex(@"^[-+]?[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex Decimal();

    [GeneratedRegex(@"^0o[0-7]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex Octal();

    [GeneratedRegex(@"^0x[0-9a-fA-F]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex Hexadecimal();

    [GeneratedRegex(@"^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Float();

    [GeneratedRegex(@"^[-+]?\.(inf|Inf|INF)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Infinity();

    [GeneratedRegex(@"^\.(nan|NaN|NAN)\z", RegexOptions.CultureInvariant)]
    private static partial Regex NotANumber();
}
