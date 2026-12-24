// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Infrastructure.Pipelines.Workers;

namespace SilexGis.Api.Tests;

/// <summary>The build workers' settings, bound from the configuration and checked at start: off on the defaults, and every value inside its bounds.</summary>
public sealed class PipelineWorkerOptionsTests
{
    [Fact]
    public void An_installation_that_says_nothing_has_no_workers_and_starts()
    {
        var options = Bound([]);

        options.Enabled.ShouldBeFalse();
        options.Prefer.ShouldBe(WorkerPreference.Local);
        options.LeaseSeconds.ShouldBe(60);
        options.HeartbeatSeconds.ShouldBe(10);
        options.ClaimHoldSeconds.ShouldBe(20);
        options.OfferWait.ShouldBe(TimeSpan.FromMinutes(10));
        options.OnlineSeconds.ShouldBe(90);
        options.TransferAllowance.ShouldBe(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void Each_setting_is_read_under_its_name()
    {
        var options = Bound(new()
        {
            ["Enabled"] = "true",
            ["Prefer"] = "workers",
            ["LeaseSeconds"] = "120",
            ["HeartbeatSeconds"] = "40",
            ["ClaimHoldSeconds"] = "0",
            ["OfferWait"] = "00:30:00",
            ["OnlineSeconds"] = "30",
            ["TransferAllowance"] = "00:00:00",
        });

        options.Enabled.ShouldBeTrue();
        options.Prefer.ShouldBe(WorkerPreference.Workers);
        (options.LeaseSeconds, options.HeartbeatSeconds, options.ClaimHoldSeconds, options.OnlineSeconds).ShouldBe((120, 40, 0, 30));
        (options.OfferWait, options.TransferAllowance).ShouldBe((TimeSpan.FromMinutes(30), TimeSpan.Zero));
    }

    [Theory]
    [InlineData("LeaseSeconds", "19", "20")]
    [InlineData("LeaseSeconds", "601", "600")]
    [InlineData("HeartbeatSeconds", "1", "2")]
    [InlineData("HeartbeatSeconds", "21", "20")]
    [InlineData("ClaimHoldSeconds", "-1", "0")]
    [InlineData("ClaimHoldSeconds", "51", "50")]
    [InlineData("OfferWait", "00:00:29", "00:00:30")]
    [InlineData("OfferWait", "02:00:01", "02:00:00")]
    [InlineData("OnlineSeconds", "29", "30")]
    [InlineData("OnlineSeconds", "3601", "3600")]
    [InlineData("TransferAllowance", "-00:00:01", "00:00:00")]
    [InlineData("TransferAllowance", "01:00:01", "01:00:00")]
    [InlineData("Prefer", "7", "workers")]
    public void A_value_outside_its_bounds_stops_the_start_by_name_even_with_workers_off(string setting, string refused, string accepted)
    {
        // A heartbeat that fits the shortest lease, so that each row is about its own setting.
        Dictionary<string, string?> With(string value) => new() { ["HeartbeatSeconds"] = "6", [setting] = value };

        Should.Throw<OptionsValidationException>(() => Bound(With(refused)))
            .Failures.ShouldHaveSingleItem().ShouldStartWith($"SILEXGIS__Pipeline__Workers__{setting} must be ");
        Should.NotThrow(() => Bound(With(accepted)));
    }

    [Fact]
    public void A_heartbeat_is_at_most_a_third_of_the_lease()
    {
        Should.Throw<OptionsValidationException>(() => Bound(new() { ["LeaseSeconds"] = "20", ["HeartbeatSeconds"] = "7" }));
        Should.NotThrow(() => Bound(new() { ["LeaseSeconds"] = "20", ["HeartbeatSeconds"] = "6" }));
    }

    private static PipelineWorkerOptions Bound(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(s => $"{PipelineWorkerOptions.SectionName}:{s.Key}", s => s.Value))
            .Build();
        using var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddPipelineWorkers()
            .BuildServiceProvider();
        return services.GetRequiredService<IOptions<PipelineWorkerOptions>>().Value;
    }
}
