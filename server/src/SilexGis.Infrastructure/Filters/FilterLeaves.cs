// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Filters;

namespace SilexGis.Infrastructure.Filters;

/// <summary>
/// What each kind of condition means, once, for every world.
/// </summary>
/// <remarks>
/// <para>
/// A world differs from another in which fields it has, not in what "contains" means. Whether a
/// comparison folds diacritics, whether a range includes both ends, what an empty value list
/// matches — those are answers this application gives once. A second world with its own copy would
/// not be a second implementation for long; it would be a second implementation that drifted, and
/// the drift would show up as one screen finding a cave another could not.
/// </para>
/// <para>
/// Each takes the column as an expression and returns a predicate over the same parameter, so a
/// world spells out only the part that is genuinely its own: which column a field key names.
/// </para>
/// </remarks>
internal static class FilterLeaves
{
    /// <summary>The escape character every text pattern built here names explicitly.</summary>
    /// <remarks>
    /// PostgreSQL's LIKE escapes with a backslash unless told otherwise, so a value ending in one
    /// would be refused as a malformed pattern; naming it, and escaping it in the value, makes the
    /// backslash a character like any other.
    /// </remarks>
    public const string LikeEscape = "\\";

    /// <summary>
    /// What a person typed, as a LIKE pattern that matches exactly that text: <c>%</c>, <c>_</c> and
    /// the escape character itself stand for themselves rather than for "anything".
    /// </summary>
    public static string Literal(string text) => text
        .Replace(LikeEscape, LikeEscape + LikeEscape, StringComparison.Ordinal)
        .Replace("%", LikeEscape + "%", StringComparison.Ordinal)
        .Replace("_", LikeEscape + "_", StringComparison.Ordinal);

    /// <summary>
    /// Text, compared without regard to case or diacritics.
    /// </summary>
    /// <remarks>
    /// A handheld writes "Pestera" and a person writes "Peștera"; a comparison that told them apart
    /// would find neither. Spelled as the existing list screens already spell it, so moving a screen
    /// onto this changes what can be asked without changing what the database does about it.
    /// </remarks>
    public static Expression<Func<T, bool>> Text<T>(
        ConditionNode condition, Expression<Func<T, string?>> selector)
    {
        var parameter = selector.Parameters[0];
        var column = selector.Body;
        var nothing = Expression.Constant(null, typeof(string));

        if (condition.Op is FilterOp.IsEmpty or FilterOp.IsNotEmpty)
        {
            // Only spaces is nothing written, exactly as an empty text is.
            Expression<Func<string?, bool>> isBlank = value => string.IsNullOrWhiteSpace(value);
            var blank = Substitution.Apply(isBlank.Body, isBlank.Parameters[0], column);
            return Expression.Lambda<Func<T, bool>>(
                condition.Op == FilterOp.IsEmpty ? blank : Expression.Not(blank), parameter);
        }

        var text = Literal(((TextValue)condition.Values[0]).Value);
        var pattern = condition.Op switch
        {
            FilterOp.Contains => $"%{text}%",
            FilterOp.StartsWith => $"{text}%",
            _ => text,
        };

        // Written as a lambda over one string and then grafted onto the column, rather than built
        // by naming the provider's methods through reflection. The compiler checks it, so a rename
        // upstream is a build error here instead of a request that fails at run time.
        Expression<Func<string, bool>> matches = value =>
            EF.Functions.ILike(EF.Functions.Unaccent(value), EF.Functions.Unaccent(pattern), LikeEscape);

        var applied = Substitution.Apply(matches.Body, matches.Parameters[0], column);
        return Expression.Lambda<Func<T, bool>>(
            Expression.AndAlso(Expression.NotEqual(column, nothing), applied), parameter);
    }

    /// <summary>
    /// Identity values matched one at a time and joined with OR, through a per-value matcher.
    /// </summary>
    /// <remarks>
    /// An empty list matches nothing rather than everything. That is the honest reading of "any of
    /// none", and the alternative is the dangerous one: a multi-select somebody cleared would
    /// silently widen the answer instead of narrowing it to nothing.
    /// </remarks>
    public static Expression<Func<T, bool>> Ids<T>(
        ConditionNode condition, Func<string, Expression<Func<T, bool>>> matcher)
    {
        var values = condition.Values.OfType<IdValue>().Select(v => v.Value).ToList();
        return values.Count == 0
            ? _ => false
            : values.Select(matcher).Aggregate((left, right) => left.Or(right));
    }

    /// <summary>An enum column matched by name, matching nothing when the name is not one.</summary>
    public static Func<string, Expression<Func<T, bool>>> Enum<T, TEnum>(
        Expression<Func<T, TEnum>> selector)
        where TEnum : struct, Enum =>
        raw =>
        {
            if (!System.Enum.TryParse<TEnum>(raw, ignoreCase: true, out var value)
                || !System.Enum.IsDefined(value))
            {
                // Validation checks shape, not membership of every enum name, so an unknown name
                // lands here. Matching nothing is honest: it is a value no row has.
                return _ => false;
            }

            return Expression.Lambda<Func<T, bool>>(
                Expression.Equal(selector.Body, Expression.Constant(value)), selector.Parameters);
        };

    /// <summary>A nullable enum column matched by name.</summary>
    /// <remarks>
    /// Emptiness is answered here rather than by the caller, because "has no type" is a question
    /// people genuinely ask of a half-filled record and there is nothing to match it against.
    /// </remarks>
    public static Expression<Func<T, bool>> NullableEnum<T, TEnum>(
        ConditionNode condition, Expression<Func<T, TEnum?>> selector)
        where TEnum : struct, Enum
    {
        if (condition.Op is FilterOp.IsEmpty or FilterOp.IsNotEmpty)
        {
            return NullCheck(selector, condition.Op == FilterOp.IsNotEmpty);
        }

        return Ids<T>(condition, raw =>
        {
            if (!System.Enum.TryParse<TEnum>(raw, ignoreCase: true, out var value)
                || !System.Enum.IsDefined(value))
            {
                return _ => false;
            }

            return Expression.Lambda<Func<T, bool>>(
                Expression.Equal(
                    selector.Body, Expression.Constant(value, typeof(TEnum?))),
                selector.Parameters);
        });
    }

    /// <summary>
    /// A calendar date — the day a trip happened, rather than the instant a row was written.
    /// </summary>
    /// <remarks>
    /// Kept apart from the timestamp leaf because the two are not the same question. A trip on the
    /// third of May happened on the third of May in the valley it happened in; reading it as an
    /// instant would put an evening trip on the fourth for anybody east of here, and a filter for
    /// "trips in May" would quietly lose the last one.
    /// <para>
    /// The same holds for the bound. A day picked in a browser arrives as a moment of that day in
    /// the picker's own time zone — "on or after the 5th" from Bucharest is midnight of the 5th at
    /// +03:00, "on or before the 5th" from Lima is the last moment of the 5th at -05:00. The day it
    /// means is the calendar day it names at the offset it was written with; reading it at UTC
    /// instead would turn the first into the 4th and the second into the 6th, taking in a day
    /// nobody chose. A bound written at UTC (midnight UTC, as the gallery's date controls write a
    /// plain day) names its UTC day, which is the same rule.
    /// </para>
    /// </remarks>
    public static Expression<Func<T, bool>> Date<T>(
        ConditionNode condition, Expression<Func<T, DateOnly>> selector)
    {
        if (condition.Op is FilterOp.IsEmpty)
        {
            return _ => false;
        }

        if (condition.Op is FilterOp.IsNotEmpty)
        {
            return _ => true;
        }

        var days = condition.Values.OfType<InstantValue>().Select(DayNamed).ToList();

        var body = condition.Op switch
        {
            FilterOp.LessThan => Expression.LessThan(selector.Body, Expression.Constant(days[0])),
            FilterOp.GreaterThan => Expression.GreaterThan(selector.Body, Expression.Constant(days[0])),
            FilterOp.LessOrEqual => Expression.LessThanOrEqual(selector.Body, Expression.Constant(days[0])),
            FilterOp.GreaterOrEqual => Expression.GreaterThanOrEqual(selector.Body, Expression.Constant(days[0])),
            FilterOp.Between => Expression.AndAlso(
                Expression.GreaterThanOrEqual(selector.Body, Expression.Constant(days[0])),
                Expression.LessThanOrEqual(selector.Body, Expression.Constant(days[1]))),
            FilterOp.Equals => Expression.Equal(selector.Body, Expression.Constant(days[0])),
            _ => throw Unsupported(condition),
        };

        return Expression.Lambda<Func<T, bool>>(body, selector.Parameters);
    }

    /// <summary>
    /// A span of calendar days — a trip's stay — compared the way the listings and the map compare
    /// it, so a saved filter finds the rows the list finds.
    /// </summary>
    /// <remarks>
    /// A span with no stored end lasted a single day. The bounds mean what a reader means by them
    /// of something that went on for several days: "on or after the 1st" and "before the 31st" take
    /// in a stay that reached the 1st or that began before the 31st, "between" and "on" take in any
    /// stay that overlapped the days named. Reading only the first day would lose a stay that ran
    /// from the end of February into March from every filter for March, while the list and the map
    /// both show it. The overlap rule itself has one home, in the domain.
    /// </remarks>
    public static Expression<Func<T, bool>> DateSpan<T>(
        ConditionNode condition,
        Expression<Func<T, DateOnly>> firstDay,
        Expression<Func<T, DateOnly?>> lastDay)
    {
        if (condition.Op is FilterOp.IsEmpty)
        {
            return _ => false;
        }

        if (condition.Op is FilterOp.IsNotEmpty)
        {
            return _ => true;
        }

        var days = condition.Values.OfType<InstantValue>().Select(DayNamed).ToList();

        return condition.Op switch
        {
            FilterOp.LessThan => DayRangeQueryExtensions.BeganBefore(firstDay, days[0]),
            FilterOp.GreaterThan => DayRangeQueryExtensions.RanAfter(firstDay, lastDay, days[0]),
            FilterOp.LessOrEqual => DayRangeQueryExtensions.BeganOnOrBefore(firstDay, days[0]),
            FilterOp.GreaterOrEqual => DayRangeQueryExtensions.RanOnOrAfter(firstDay, lastDay, days[0]),
            FilterOp.Between => DayRangeQueryExtensions.RanOnOrAfter(firstDay, lastDay, days[0])
                .And(DayRangeQueryExtensions.BeganOnOrBefore(firstDay, days[1])),
            FilterOp.Equals => DayRangeQueryExtensions.RanOnOrAfter(firstDay, lastDay, days[0])
                .And(DayRangeQueryExtensions.BeganOnOrBefore(firstDay, days[0])),
            _ => throw Unsupported(condition),
        };
    }

    /// <summary>
    /// The calendar day a bound names: its date as written, at the offset it was written with — the
    /// day a bound means to every field that holds a day rather than a moment.
    /// </summary>
    public static DateOnly DayNamed(InstantValue bound) => DateOnly.FromDateTime(bound.Value.DateTime);

    /// <summary>
    /// A calendar date that may be missing — the day a survey was taken, when anybody wrote it down.
    /// </summary>
    /// <remarks>
    /// A missing date answers no comparison, so "surveyed before 2000" does not quietly include
    /// every survey nobody dated, and its negation does — which is what "not before 2000" means.
    /// </remarks>
    public static Expression<Func<T, bool>> NullableDate<T>(
        ConditionNode condition, Expression<Func<T, DateOnly?>> selector)
    {
        if (condition.Op is FilterOp.IsEmpty or FilterOp.IsNotEmpty)
        {
            return NullCheck(selector, condition.Op == FilterOp.IsNotEmpty);
        }

        var day = Expression.Convert(selector.Body, typeof(DateOnly));
        var present = Expression.NotEqual(selector.Body, Expression.Constant(null, typeof(DateOnly?)));
        var compared = Date(condition, Expression.Lambda<Func<T, DateOnly>>(day, selector.Parameters));
        return Expression.Lambda<Func<T, bool>>(
            Expression.AndAlso(present, compared.Body), selector.Parameters);
    }

    /// <summary>
    /// An enum column the schema never leaves empty.
    /// </summary>
    /// <remarks>
    /// The emptiness pair is answered here rather than falling through to the identity leaf, which
    /// reads "no values given" as "matches nothing" — correct for a cleared multi-select, and wrong
    /// for these two operators, where no values is what they mean. Left as it was, a vocabulary that
    /// offers "kind is not empty" answered it with nothing at all, and its negation with everything.
    /// </remarks>
    public static Expression<Func<T, bool>> EnumField<T, TEnum>(
        ConditionNode condition, Expression<Func<T, TEnum>> selector)
        where TEnum : struct, Enum
    {
        if (condition.Op is FilterOp.IsEmpty)
        {
            return _ => false;
        }

        if (condition.Op is FilterOp.IsNotEmpty)
        {
            return _ => true;
        }

        return Ids(condition, Enum(selector));
    }

    public static Expression<Func<T, bool>> Longs<T>(
        ConditionNode condition, Expression<Func<T, long?>> selector) =>
        Nullable<T, long>(condition, selector, v => long.TryParse(v, out var p) ? p : null);

    public static Expression<Func<T, bool>> Guids<T>(
        ConditionNode condition, Expression<Func<T, Guid?>> selector) =>
        Nullable<T, Guid>(condition, selector, v => Guid.TryParse(v, out var p) ? p : null);

    public static Expression<Func<T, bool>> Boolean<T>(
        ConditionNode condition, Expression<Func<T, bool>> selector)
    {
        var wanted = ((BooleanValue)condition.Values[0]).Value;
        return Expression.Lambda<Func<T, bool>>(
            Expression.Equal(selector.Body, Expression.Constant(wanted)), selector.Parameters);
    }

    /// <summary>A timestamp column that is never null.</summary>
    /// <remarks>
    /// A bound is compared as the moment it names, whatever offset it was written at: it is turned
    /// to UTC first because the database driver writes only a zero offset into a timestamp column,
    /// and a bound sent from a browser east or west of UTC would otherwise fail the whole request.
    /// </remarks>
    public static Expression<Func<T, bool>> Instant<T>(
        ConditionNode condition, Expression<Func<T, DateTimeOffset>> selector)
    {
        // Emptiness has a definite answer for a column the schema never leaves null, and giving it
        // is better than producing an expression the provider cannot translate.
        if (condition.Op is FilterOp.IsEmpty)
        {
            return _ => false;
        }

        if (condition.Op is FilterOp.IsNotEmpty)
        {
            return _ => true;
        }

        var values = condition.Values.OfType<InstantValue>().Select(v => v.Value.ToUniversalTime()).ToList();
        var body = condition.Op switch
        {
            FilterOp.LessThan => Expression.LessThan(selector.Body, Expression.Constant(values[0])),
            FilterOp.GreaterThan => Expression.GreaterThan(selector.Body, Expression.Constant(values[0])),
            FilterOp.LessOrEqual => Expression.LessThanOrEqual(selector.Body, Expression.Constant(values[0])),
            FilterOp.GreaterOrEqual => Expression.GreaterThanOrEqual(selector.Body, Expression.Constant(values[0])),
            // Both ends included, which is what somebody picking two dates means by "between".
            FilterOp.Between => Expression.AndAlso(
                Expression.GreaterThanOrEqual(selector.Body, Expression.Constant(values[0])),
                Expression.LessThanOrEqual(selector.Body, Expression.Constant(values[1]))),
            FilterOp.Equals => Expression.Equal(selector.Body, Expression.Constant(values[0])),
            _ => throw Unsupported(condition),
        };

        return Expression.Lambda<Func<T, bool>>(body, selector.Parameters);
    }

    /// <summary>A timestamp column that may be null; bounds are turned to UTC as in <see cref="Instant{T}"/>.</summary>
    public static Expression<Func<T, bool>> NullableInstant<T>(
        ConditionNode condition, Expression<Func<T, DateTimeOffset?>> selector)
    {
        if (condition.Op is FilterOp.IsEmpty or FilterOp.IsNotEmpty)
        {
            return NullCheck(selector, condition.Op == FilterOp.IsNotEmpty);
        }

        var values = condition.Values.OfType<InstantValue>().Select(v => v.Value.ToUniversalTime()).ToList();
        var column = Expression.Convert(selector.Body, typeof(DateTimeOffset));
        var present = Expression.NotEqual(
            selector.Body, Expression.Constant(null, typeof(DateTimeOffset?)));

        var body = condition.Op switch
        {
            FilterOp.LessThan => Expression.LessThan(column, Expression.Constant(values[0])),
            FilterOp.GreaterThan => Expression.GreaterThan(column, Expression.Constant(values[0])),
            FilterOp.LessOrEqual => Expression.LessThanOrEqual(column, Expression.Constant(values[0])),
            FilterOp.GreaterOrEqual => Expression.GreaterThanOrEqual(column, Expression.Constant(values[0])),
            FilterOp.Between => Expression.AndAlso(
                Expression.GreaterThanOrEqual(column, Expression.Constant(values[0])),
                Expression.LessThanOrEqual(column, Expression.Constant(values[1]))),
            FilterOp.Equals => Expression.Equal(column, Expression.Constant(values[0])),
            _ => throw Unsupported(condition),
        };

        return Expression.Lambda<Func<T, bool>>(
            Expression.AndAlso(present, body), selector.Parameters);
    }

    /// <summary>
    /// A measured quantity — a length, a depth — held as a fixed-point column that may be null.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The value arrives as a floating-point number, because that is what a browser sends and what
    /// the stored document holds, and it is converted here on the <em>constant</em> side. Casting
    /// the column instead would read the same and behave differently in the two ways that matter:
    /// the comparison would stop being served by any index over the column, and it would round the
    /// stored value to the caller's type rather than the caller's value to the stored one — so a
    /// length recorded as 1234.5 would answer differently depending on which side was widened.
    /// </para>
    /// <para>
    /// The conversion is safe because a number past what a fixed-point column can hold is refused
    /// before it reaches here; overflowing it would turn a bad request into a server error.
    /// </para>
    /// <para>
    /// Both ends of a range are included, which is what somebody picking a low and a high means by
    /// "between", and is the same reading the timestamp leaves give it.
    /// </para>
    /// </remarks>
    public static Expression<Func<T, bool>> Decimals<T>(
        ConditionNode condition, Expression<Func<T, decimal?>> selector)
    {
        if (condition.Op is FilterOp.IsEmpty or FilterOp.IsNotEmpty)
        {
            return NullCheck(selector, condition.Op == FilterOp.IsNotEmpty);
        }

        var values = condition.Values.OfType<NumberValue>()
            .Select(v => (decimal)v.Value)
            .ToList();

        // Unwrapping the nullable rather than casting the column: the provider reads this as the
        // column itself, guarded by the presence test beside it, so nothing is computed per row.
        var column = Expression.Convert(selector.Body, typeof(decimal));
        var present = Expression.NotEqual(
            selector.Body, Expression.Constant(null, typeof(decimal?)));

        var body = condition.Op switch
        {
            FilterOp.LessThan => Expression.LessThan(column, Expression.Constant(values[0])),
            FilterOp.GreaterThan => Expression.GreaterThan(column, Expression.Constant(values[0])),
            FilterOp.LessOrEqual => Expression.LessThanOrEqual(column, Expression.Constant(values[0])),
            FilterOp.GreaterOrEqual => Expression.GreaterThanOrEqual(column, Expression.Constant(values[0])),
            FilterOp.Between => Expression.AndAlso(
                Expression.GreaterThanOrEqual(column, Expression.Constant(values[0])),
                Expression.LessThanOrEqual(column, Expression.Constant(values[1]))),
            FilterOp.Equals => Expression.Equal(column, Expression.Constant(values[0])),
            _ => throw Unsupported(condition),
        };

        return Expression.Lambda<Func<T, bool>>(
            Expression.AndAlso(present, body), selector.Parameters);
    }

    /// <summary>
    /// What an ordered leaf answers for an operator it has no arm for.
    /// </summary>
    /// <remarks>
    /// These leaves once ended in "otherwise compare for equality", which read as a harmless
    /// default and was not: an operator added to the table later compiled silently as "exactly",
    /// so "at least 300" would have answered as "exactly 300" and nothing would have failed. Throwing
    /// instead turns that into a failure the conformance suite sees, because it runs every operator
    /// the table admits against every field a world declares.
    /// </remarks>
    private static InvalidOperationException Unsupported(ConditionNode condition) =>
        new($"No arm for operator '{condition.Op}' on '{condition.Field}'. An operator the table "
            + "admits for a field's kind must have one here.");

    public static Expression<Func<T, bool>> NullCheck<T, TValue>(
        Expression<Func<T, TValue>> selector, bool wantPresent)
    {
        var nothing = Expression.Constant(null, typeof(TValue));
        return Expression.Lambda<Func<T, bool>>(
            wantPresent
                ? Expression.NotEqual(selector.Body, nothing)
                : Expression.Equal(selector.Body, nothing),
            selector.Parameters);
    }

    private static Expression<Func<T, bool>> Nullable<T, TValue>(
        ConditionNode condition,
        Expression<Func<T, TValue?>> selector,
        Func<string, TValue?> parse)
        where TValue : struct
    {
        if (condition.Op is FilterOp.IsEmpty or FilterOp.IsNotEmpty)
        {
            return NullCheck(selector, condition.Op == FilterOp.IsNotEmpty);
        }

        var wanted = condition.Values.OfType<IdValue>()
            .Select(v => parse(v.Value))
            .Where(v => v is not null)
            .Select(v => v!.Value)
            .ToArray();

        var contains = Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.Contains),
            [typeof(TValue)],
            Expression.Constant(wanted),
            Expression.Convert(selector.Body, typeof(TValue)));
        var present = Expression.NotEqual(
            selector.Body, Expression.Constant(null, typeof(TValue?)));

        return Expression.Lambda<Func<T, bool>>(
            Expression.AndAlso(present, contains), selector.Parameters);
    }
}

/// <summary>
/// The walk every world's filter takes from its tree to one predicate, so that what a group means is
/// answered once: all of nothing matches every row, any of nothing matches none (clearing the last
/// choice out of a group narrows rather than widens), and a negation inverts what it holds.
/// Validation refuses empty groups today; this is what they would mean if a caller ever skipped it.
/// </summary>
internal static class FilterTree
{
    /// <summary>
    /// The tree as one predicate, each condition answered by <paramref name="leaf"/>; no tree at all
    /// matches every row.
    /// </summary>
    public static Expression<Func<T, bool>> Compile<T>(
        FilterNode? node, Func<ConditionNode, Expression<Func<T, bool>>> leaf) => node switch
    {
        null => _ => true,
        AllOfNode all => all.Of.Count == 0
            ? _ => true
            : all.Of.Select(child => Compile(child, leaf)).Aggregate((left, right) => left.And(right)),
        AnyOfNode any => any.Of.Count == 0
            ? _ => false
            : any.Of.Select(child => Compile(child, leaf)).Aggregate((left, right) => left.Or(right)),
        NotNode not => Compile(not.Of, leaf).Not(),
        ConditionNode condition => leaf(condition),
        _ => throw new InvalidOperationException($"No compiler arm for {node.GetType().Name}."),
    };
}

/// <summary>
/// Combining predicates over the same parameter.
/// </summary>
/// <remarks>
/// Written out rather than taken from a library because a filter tree composes predicates in
/// exactly three ways and each is four lines. The parameter rebinding is the whole content: two
/// lambdas built separately have different parameter instances, and combining their bodies without
/// rewriting one would produce an expression the provider cannot translate.
/// </remarks>
internal static class PredicateComposition
{
    public static Expression<Func<T, bool>> And<T>(
        this Expression<Func<T, bool>> left, Expression<Func<T, bool>> right) =>
        Compose(left, right, Expression.AndAlso);

    public static Expression<Func<T, bool>> Or<T>(
        this Expression<Func<T, bool>> left, Expression<Func<T, bool>> right) =>
        Compose(left, right, Expression.OrElse);

    public static Expression<Func<T, bool>> Not<T>(this Expression<Func<T, bool>> inner) =>
        Expression.Lambda<Func<T, bool>>(Expression.Not(inner.Body), inner.Parameters);

    private static Expression<Func<T, bool>> Compose<T>(
        Expression<Func<T, bool>> left,
        Expression<Func<T, bool>> right,
        Func<Expression, Expression, BinaryExpression> join)
    {
        var parameter = left.Parameters[0];
        var rebound = new ParameterRebinder(right.Parameters[0], parameter).Visit(right.Body);
        return Expression.Lambda<Func<T, bool>>(join(left.Body, rebound), parameter);
    }

    private sealed class ParameterRebinder(ParameterExpression from, ParameterExpression to)
        : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            node == from ? to : base.VisitParameter(node);
    }
}

/// <summary>Grafting a lambda written about one value onto the column it is asked about.</summary>
internal static class Substitution
{
    public static Expression Apply(Expression body, ParameterExpression from, Expression to) =>
        new Visitor(from, to).Visit(body)
        ?? throw new InvalidOperationException("A lambda body cannot visit to nothing.");

    private sealed class Visitor(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) =>
            node == from ? to : base.Visit(node);
    }
}
