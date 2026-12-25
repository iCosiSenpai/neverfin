using System.Runtime.CompilerServices;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>
/// Keeps every temporary folder of a test run inside one folder, and deletes it when the run ends.
/// Each test makes its own folder and none removed it: on a server where /tmp is in memory, they filled it.
/// </summary>
internal static class TemporaryFiles
{
    [ModuleInitializer]
    internal static void KeepTogether()
    {
        var root = Directory.CreateTempSubdirectory("neverfin-tests-").FullName;

        // The temporary path is read from TMPDIR on Linux and macOS, from TMP on Windows.
        Environment.SetEnvironmentVariable(OperatingSystem.IsWindows() ? "TMP" : "TMPDIR", root);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A file still open must not turn a green run red.
            }
        };
    }
}
