using System.Diagnostics.CodeAnalysis;

namespace Jellyfin.Plugin.Pgsql.Setup;

/// <summary>
/// Lets only one action that can change the server's database run at a time: a migration, saving settings or switching back.
/// </summary>
public sealed class DatabaseSwitchGuard
{
    private readonly object _gate = new();
    private string? _activity;

    /// <summary>
    /// Claims the guard for an activity.
    /// </summary>
    /// <param name="activity">What is about to run, in plain language (for example "a migration from SQLite is running").</param>
    /// <param name="busyWith">When the guard is taken, the activity that holds it.</param>
    /// <returns><see langword="true"/> when the guard was claimed; the caller then calls <see cref="Release"/>.</returns>
    public bool TryClaim(string activity, [NotNullWhen(false)] out string? busyWith)
    {
        lock (_gate)
        {
            busyWith = _activity;
            if (busyWith is not null)
            {
                return false;
            }

            _activity = activity;
            return true;
        }
    }

    /// <summary>
    /// Releases the guard.
    /// </summary>
    public void Release()
    {
        lock (_gate)
        {
            _activity = null;
        }
    }
}
