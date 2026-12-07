// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;

namespace SilexGis.Infrastructure.TestData;

/// <summary>
/// The notes a run carries, as stable codes rather than sentences: <c>code</c>, or
/// <c>code:count</c> where the note is about a number of rows. The administrators' page words
/// each code in the reader's language; a sentence stored here would reach a Romanian page in
/// English. A note the page does not know is shown as it is stored.
/// </summary>
public static class TestDataNotes
{
    /// <summary>Elevations come from an invented surface: the installation has no terrain build over the run's regions.</summary>
    public const string InventedElevations = "inventedElevations";

    /// <summary>Elevations in this many regions come from the installation's terrain build.</summary>
    public const string TerrainElevations = "terrainElevations";

    /// <summary>Club-only visibility was written as signed-in-only: the run made no caving group to bind caves to.</summary>
    public const string ClubOnlyAsSignedIn = "clubOnlyAsSignedIn";

    /// <summary>Generated caves or places kept on removal because people have used them.</summary>
    public const string KeptInUse = "keptInUse";

    /// <summary>Generated areas or caves kept on removal because data no run made lies beneath them.</summary>
    public const string KeptBeneath = "keptBeneath";

    /// <summary>Generated caves written without their planned code, because a cave here already carries it.</summary>
    public const string CodesTaken = "codesTaken";

    /// <summary>Generated accounts given a tagged address, because an account here already has the planned one.</summary>
    public const string EmailsTaken = "emailsTaken";

    /// <summary>Generated accounts share the password given when the run was started.</summary>
    public const string AccountsSharePassword = "accountsSharePassword";

    /// <summary>Generated accounts have no password: no password was given when the run was started.</summary>
    public const string AccountsWithoutPassword = "accountsWithoutPassword";

    /// <summary>Generated people kept on removal because data no run made refers to them.</summary>
    public const string PeopleKeptInUse = "peopleKeptInUse";

    /// <summary>No share links or QR publications were made: the run was beside data no run created.</summary>
    public const string NoPublicationsBesideData = "noPublicationsBesideData";

    /// <summary>Private and club-only caves are not filed under their (public) massif, whose audience would otherwise reach them.</summary>
    public const string RestrictedCavesUnfiled = "restrictedCavesUnfiled";

    /// <summary>No terrain build was asked for: the installation cannot make terrain, already has some, or the profile said not to.</summary>
    public const string NoTerrainBuild = "noTerrainBuild";

    /// <summary>No terrain layers were asked for: the installation has no finished terrain build to compute them from.</summary>
    public const string NoTerrainDerivatives = "noTerrainDerivatives";

    /// <summary>Generated terrain kept on removal: it is still being built, or it is the terrain the scene draws.</summary>
    public const string TerrainKept = "terrainKept";

    public static string WithCount(string code, int count) =>
        $"{code}:{count.ToString(CultureInfo.InvariantCulture)}";
}
