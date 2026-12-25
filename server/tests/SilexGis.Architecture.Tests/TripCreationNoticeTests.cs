// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Infrastructure.Trips;

namespace SilexGis.Architecture.Tests;

/// <summary>
/// Whoever creates a trip says whether the people on it are told.
/// </summary>
/// <remarks>
/// Creating a trip can write to everybody named on it, and a bulk creation must not. The choice is
/// an argument without a default, so the compiler asks every caller for it; giving it a default
/// again would compile everywhere and take the question away, and that is what this stops.
/// </remarks>
public class TripCreationNoticeTests
{
    [Fact]
    public void Creating_a_trip_cannot_be_asked_for_without_saying_whether_its_people_are_told()
    {
        var creations = typeof(TripLogWriteService).GetMethods()
            .Where(m => m.Name == nameof(TripLogWriteService.CreateAsync))
            .ToList();

        // The fixture half: there is a creation to look at.
        creations.ShouldNotBeEmpty();
        foreach (var creation in creations)
        {
            var notice = creation.GetParameters()
                .SingleOrDefault(p => p.ParameterType == typeof(TripWriteNotice))
                .ShouldNotBeNull($"{creation} creates a trip without taking the choice at all");
            notice.IsOptional.ShouldBeFalse(
                $"'{notice.Name}' has a default, so a caller can create a trip without choosing");
        }
    }
}
