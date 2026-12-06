using System;
using System.Collections.Generic;
using SnugWin.Core.Config;
using SnugWin.Core.Remote;

namespace SnugWin.Core.PhoneScreen;

/// <summary>
/// Candidate remotes for per-screen aspect fitting (<c>适配远控</c>).
/// Unconfigured screens and stale/unknown remote names fall back to an explicitly named
/// default (UU远程) rather than relying on adapter registration order.
/// </summary>
public sealed record FitRemotes(
    IReadOnlyList<RemoteIdentity> All,
    RemoteIdentity Fallback)
{
    public RemoteIdentity RemoteFor(ScreenConfig screen)
    {
        if (!string.IsNullOrWhiteSpace(screen.FitRemote))
        {
            foreach (var remote in All)
            {
                if (string.Equals(remote.LogName, screen.FitRemote, StringComparison.OrdinalIgnoreCase))
                    return remote;
            }
        }
        return Fallback;
    }

    public RemoteViewport ViewportFor(ScreenConfig screen) =>
        RemoteFor(screen).Viewport;
}
