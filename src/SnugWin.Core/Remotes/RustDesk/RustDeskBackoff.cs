using System;

namespace SnugWin.Core.Remotes.RustDesk;

/// <summary>
/// Poll backoff for RustDesk local IPC queries:
/// doubles skip interval on consecutive failures (up to <see cref="MaxSkip"/> ticks, ~16s at 0.5s/tick)
/// and resets to polling every tick as soon as a query succeeds.
/// Ported from upstream <c>RustDeskBackoff.swift</c>.
/// </summary>
public sealed class RustDeskBackoff
{
    public const int MaxSkip = 32;

    private int _interval;
    private int _skipping;

    public bool ShouldAsk()
    {
        if (_skipping > 0)
        {
            _skipping--;
            return false;
        }
        return true;
    }

    public void Record(bool succeeded)
    {
        _interval = succeeded ? 0 : Math.Min(Math.Max(_interval * 2, 1), MaxSkip);
        _skipping = _interval;
    }

    public void Reset()
    {
        _interval = 0;
        _skipping = 0;
    }
}
