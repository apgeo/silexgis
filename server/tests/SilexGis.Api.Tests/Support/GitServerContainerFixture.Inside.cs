// SPDX-License-Identifier: AGPL-3.0-or-later
using DotNet.Testcontainers.Containers;

namespace SilexGis.Api.Tests.Support;

/// <summary>What the tests that ask the git server about itself read from inside its container.</summary>
public sealed partial class GitServerContainerFixture
{
    /// <summary>The server's own configuration file, as it wrote it from the overlay's environment.</summary>
    public const string ConfigurationFile = "/var/lib/gitea/custom/conf/app.ini";

    /// <summary>Runs a command inside the git server's container, as the image's own user.</summary>
    public Task<ExecResult> ExecAsync(IList<string> command, CancellationToken ct) =>
        (container ?? throw new InvalidOperationException("The git server has not started.")).ExecAsync(command, ct);

    /// <summary>What the git server has written to its log so far.</summary>
    public async Task<string> LogAsync(CancellationToken ct)
    {
        var (stdout, stderr) = await (container ?? throw new InvalidOperationException("The git server has not started."))
            .GetLogsAsync(ct: ct);
        return stdout + stderr;
    }
}
