using System;
using System.Runtime.CompilerServices;

namespace Jellyfin.Plugin.Pgsql.Tests.Database;

/// <summary>
/// Clears <c>PGOPTIONS</c> before any test runs, so no test depends on the shell it was started from.
/// </summary>
internal static class AmbientPgOptions
{
    [ModuleInitializer]
    internal static void Clear() => Environment.SetEnvironmentVariable("PGOPTIONS", null);
}
