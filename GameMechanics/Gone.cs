using System;

namespace GameMechanics;

/// <summary>
/// Whether a read failed because the row is gone (the character, the action, ...). The data portal wraps a
/// fetch's failures (DataPortalException, then CallMethodException, then the fetch's own), so a gone row
/// reaches its caller as the <see cref="Threa.Dal.NotFoundException"/> under them, not as that exception
/// itself; a caller that can carry on (the turn watcher, the agent's views, the extended-action service)
/// skips the gone row with it rather than failing the whole read.
/// </summary>
internal static class Gone
{
    /// <summary>Whether the exception is (or wraps) a <see cref="Threa.Dal.NotFoundException"/>.</summary>
    internal static bool IsGone(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
            if (e is Threa.Dal.NotFoundException)
                return true;
        return false;
    }
}
