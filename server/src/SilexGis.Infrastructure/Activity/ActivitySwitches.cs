// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using SilexGis.Domain.Activity;

namespace SilexGis.Infrastructure.Activity;

/// <summary>
/// The activity log's switches as this node holds them: one field read on every request, never a
/// database call. Starts from the deployment's configuration; an administrator's saved values are
/// applied on save and by the writer's periodic refresh.
/// </summary>
public sealed class ActivitySwitches
{
    private volatile ActivitySwitchSet current;

    public ActivitySwitches(IConfiguration configuration) =>
        current = (configuration.GetSection("ActivityLog").Get<ActivityLogSettings>() ?? new ActivityLogSettings()).Resolved();

    public ActivitySwitchSet Current => current;

    public void Apply(ActivityLogSettings settings) => current = settings.Resolved();
}
