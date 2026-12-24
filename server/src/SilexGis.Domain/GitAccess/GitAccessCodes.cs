// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.GitAccess;

/// <summary>The problem codes of the git server, its accounts and tokens, and of hosted links.</summary>
public static class GitAccessCodes
{
    /// <summary>The installation runs no git server of its own.</summary>
    public const string ServerNotEnabled = "git_server.not_enabled";

    public const string ServerUnreachable = "git_server.unreachable";

    /// <summary>The git server already holds accounts or repositories SilexGIS did not make; it needs one of its own.</summary>
    public const string ServerInUse = "git_server.in_use";

    /// <summary>
    /// The git server refused SilexGIS's own account: its password no longer matches the server's (a
    /// backup restored from before the password was changed), or the account is no longer one of its
    /// administrators. Nothing is changed on the server until the set-up script is run again.
    /// </summary>
    public const string SignInRefused = "git_server.sign_in_refused";

    /// <summary>A warning in an answer, never an answer: the server's version is not one SilexGIS was tested with.</summary>
    public const string VersionUntested = "git_server.version_untested";

    public const string RepositoryInUse = "git_server.repository_in_use";
    public const string CaveStillLinked = "git_server.cave_still_linked";
    public const string ConfirmationMismatch = "git_server.confirmation_mismatch";

    /// <summary>A release asked of a hosted repository that is not held.</summary>
    public const string RepositoryNotHeld = "git_server.repository_not_held";

    public const string AccountExists = "git_account.exists";
    public const string AccountNotFound = "git_account.not_found";
    public const string AccountNameTaken = "git_account.name_taken";
    public const string AccountNameInvalid = "git_account.name_invalid";

    public const string TokenLimit = "git_token.limit";
    public const string TokenNameTaken = "git_token.name_taken";
    public const string TokenNotFound = "git_token.not_found";
    public const string TokenLifetimeInvalid = "git_token.lifetime_invalid";

    public const string RepositoryNameUnavailable = "pipeline_project.repository_name_unavailable";
    public const string RepositoryNameInvalid = "pipeline_project.repository_name_invalid";
    public const string RepositoryNotFound = "pipeline_project.repository_not_found";

    /// <summary>The person made as many repositories on the git server as one person may; archived ones count until deleted.</summary>
    public const string RepositoryLimit = "pipeline_project.repository_limit";
    public const string HostedSourceFixed = "pipeline_project.hosted_source_fixed";
    public const string SourceAmbiguous = "pipeline_project.source_ambiguous";
    public const string NotHosted = "pipeline_project.not_hosted";
    public const string ProtectionNeedsDrafts = "pipeline_project.protection_needs_drafts";

    /// <summary>A typed repository address that names the installation's own git server, whose repositories are linked by choosing them.</summary>
    public const string GitServerAddress = "pipeline.git_server_address";
}
