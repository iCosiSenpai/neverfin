using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Jellyfin.Plugin.NeverFin.Api;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Web;

/// <summary>
/// Adds a small script to Jellyfin's web page, when the plugin File Transformation is there: Jellyfin has no way of its
/// own to show more than a line. No file is changed. That plugin is found while running, so NeverFin never needs it.
/// </summary>
/// <param name="screens">Where the script finds the messages.</param>
/// <param name="logger">Writes to the server's log.</param>
public sealed class WebClient(WebScreens screens, ILogger<WebClient> logger) : IHostedService
{
    /// <summary>With the build in its address: after an update nobody gets the script of before.</summary>
    internal static readonly string Script = $"""<script type="module" src="../NeverFin/Web/{SiteController.Build}/screen.js"></script>""";

    /// <summary>Gets a value indicating whether the admin wants the script in the page.</summary>
    public static bool IsWanted => Plugin.Instance?.Configuration.WebPopup != false;

    /// <summary>
    /// Adds the script to the page. File Transformation calls it, by name, each time the page is asked for.
    /// </summary>
    /// <param name="file">The file as it is now: other plugins may have changed it already.</param>
    /// <returns>The file with the script; null to leave it as it is.</returns>
    public static string? AddScript(WebFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        // The names of the files are matched loosely: only the page itself must change, never a script that mentions it.
        var end = file.Contents.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return IsWanted
            && file.Contents.AsSpan().TrimStart().StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
            && end > 0
            && !file.Contents.Contains(Script, StringComparison.Ordinal)
            ? file.Contents.Insert(end, Script)
            : null;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            screens.IsInstalled = Register(AssemblyLoadContext.All.SelectMany(c => c.Assemblies).FirstOrDefault(a => a.GetName().Name == "Jellyfin.Plugin.FileTransformation"));
        }
        catch (Exception e)
        {
            // It belongs to someone else and may change at any time: the line of text is always there.
            logger.LogWarning(e, "NeverFin found File Transformation but could not use it. In the browser it shows one line");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Asks File Transformation to call <see cref="AddScript"/>.
    /// </summary>
    /// <param name="plugin">Its assembly.</param>
    /// <returns>Whether it is there.</returns>
    internal static bool Register(Assembly? plugin)
    {
        if (plugin?.GetType("Jellyfin.Plugin.FileTransformation.PluginInterface")?.GetMethod("RegisterTransformation") is not { } register)
        {
            return false;
        }

        // It runs only one group of changes for each file, and every plugin uses this name for the group.
        var request = JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["id"] = "8f0b6f5e-3a0a-4f8e-9d0e-5b1c7c1f4d52",
            ["fileNamePattern"] = "index.html",
            ["callbackAssembly"] = typeof(WebClient).Assembly.FullName,
            ["callbackClass"] = typeof(WebClient).FullName,
            ["callbackMethod"] = nameof(AddScript),
        });

        // The request is a JSON object of the library that plugin brings with it.
        var type = register.GetParameters().Single().ParameterType;
        register.Invoke(null, [type.GetMethod("Parse", [typeof(string)])!.Invoke(null, [request])]);
        return true;
    }
}

/// <summary>A file of the web page, as File Transformation passes it.</summary>
public sealed class WebFile
{
    /// <summary>Gets or sets the text of the file.</summary>
    public string Contents { get; set; } = string.Empty;
}
