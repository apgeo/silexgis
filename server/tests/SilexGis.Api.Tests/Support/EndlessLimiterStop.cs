// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Stops the clock a test application's rate limiter leaves running after the application itself
/// has been stopped and disposed.
/// </summary>
/// <remarks>
/// <para>
/// The framework's rate-limiting middleware makes a limiter of its own when the request pipeline is
/// built. That limiter wakes ten times a second for as long as it is not disposed, and nothing in
/// the framework disposes it: a server has one, and it ends with the process. A test process builds
/// an application for almost every test, and a running timer is something the garbage collector never
/// lets go of — nor of what it refers to, which through the middleware is the whole pipeline and
/// every service behind it. Each application a test had finished with therefore stayed in memory,
/// some twenty-five megabytes of it, until the machine had no more to give: a hosted runner with
/// sixteen gigabytes was killed part-way through its share of the suite.
/// </para>
/// <para>
/// The limiter is a private field of an internal type, so it is reached by reflection: from the
/// pipeline's first step along the steps each one holds. That is brittle by nature, and guarded for
/// that reason — a test asserts that an application which has been disposed can be collected, and
/// fails if a later framework moves the field.
/// </para>
/// </remarks>
internal sealed class EndlessLimiterStop : IStartupFilter, IDisposable
{
    private const string Middleware = "Microsoft.AspNetCore.RateLimiting.RateLimitingMiddleware";
    private const string Limiter = "_endpointLimiter";

    private IDisposable? limiter;

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        // Added first, so what it is handed is the built remainder of the pipeline — all of the
        // application. It adds no step of its own.
        app.Use((RequestDelegate rest) =>
        {
            limiter = FindIn(rest);
            return rest;
        });
        next(app);
    };

    /// <summary>With the application's other singletons, once the server has stopped taking requests.</summary>
    public void Dispose() => limiter?.Dispose();

    private static IDisposable? FindIn(RequestDelegate pipeline)
    {
        const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var waiting = new Queue<object>([pipeline]);
        while (waiting.TryDequeue(out var at))
        {
            if (!seen.Add(at))
            {
                continue;
            }

            if (at is Delegate step)
            {
                foreach (var one in step.GetInvocationList())
                {
                    if (one.Target is { } holder)
                    {
                        waiting.Enqueue(holder);
                    }
                }

                continue;
            }

            var type = at.GetType();
            if (type.FullName == Middleware)
            {
                return type.GetField(Limiter, Own)?.GetValue(at) as IDisposable;
            }

            // A middleware holds the step after it as a delegate. Where the framework wraps one in a
            // lambda, the middleware is a captured local of whatever type.
            var captured = type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false);
            foreach (var field in Lineage(type).SelectMany(t => t.GetFields(Own)))
            {
                if ((captured && !field.FieldType.IsValueType && field.FieldType != typeof(string)
                        && field.FieldType != typeof(IServiceProvider))
                    || typeof(Delegate).IsAssignableFrom(field.FieldType))
                {
                    if (field.GetValue(at) is { } held)
                    {
                        waiting.Enqueue(held);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>A type and those it derives from: a private field is listed only by the type that declares it.</summary>
    private static IEnumerable<Type> Lineage(Type type)
    {
        for (var at = type; at is not null; at = at.BaseType)
        {
            yield return at;
        }
    }
}
