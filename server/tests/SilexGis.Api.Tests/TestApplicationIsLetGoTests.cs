// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.CompilerServices;
using Shouldly;
using SilexGis.Api.Tests.Support;

namespace SilexGis.Api.Tests;

/// <summary>
/// An application a test has finished with leaves memory. The suite builds one for almost every
/// test, so anything that keeps a disposed one alive grows a test process by an application per
/// test, until the machine running it is out of memory and the run ends with no verdict.
/// </summary>
public sealed class TestApplicationIsLetGoTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const int Applications = 4;

    [Fact]
    public async Task An_application_that_has_been_disposed_can_be_collected()
    {
        var gone = new List<WeakReference>();
        for (var i = 0; i < Applications; i++)
        {
            gone.Add(await BuildUseAndDisposeAsync());
        }

        for (var i = 0; i < 20 && gone.Count(w => w.IsAlive) > 1; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        // One may stay: what a process caches for its whole life — the database layer's own
        // services, for one — may have been made on behalf of the first application to ask for it.
        gone.Count(w => w.IsAlive).ShouldBeLessThanOrEqualTo(1);
    }

    // Not inlined, and the reference taken here: a local of the test itself would keep the last
    // application alive for as long as the test runs.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<WeakReference> BuildUseAndDisposeAsync()
    {
        await using var factory = new SilexGisApiFactory(postgres.ConnectionString, ownHost: true);
        using var client = factory.CreateClient();
        using var answer = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        return new WeakReference(factory.Services);
    }
}
