using System.Collections.Frozen;
using System.Net;
using System.Text;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.NeverFin.Api;

/// <summary>
/// The personal page and its files. They are public because they contain no data: everything about
/// a person comes from <see cref="MeController"/>, which wants to know who is asking.
/// </summary>
/// <param name="localizer">The texts.</param>
/// <param name="library">Knows the language of the server.</param>
[ApiController]
[Route("NeverFin")]
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class SiteController(Localizer localizer, ILibrary library) : ControllerBase
{
    private const string Page = "me.html";

    /// <summary>Only the files of the page itself run or load, and nobody can put the page inside another.</summary>
    private const string Policy = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; font-src 'self'; manifest-src 'self'; connect-src 'self'; base-uri 'self'; form-action 'none'; frame-ancestors 'none'";

    private static readonly FrozenDictionary<string, byte[]> _files = Load();
    private static readonly EntityTagHeaderValue _tag = new($"\"{typeof(SiteController).Assembly.ManifestModule.ModuleVersionId:N}\"");

    /// <summary>
    /// Gets the personal page.
    /// </summary>
    /// <returns>The page.</returns>
    [HttpGet]
    public ActionResult GetPage()
    {
        Response.Headers.ContentSecurityPolicy = Policy;
        return Send(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(_files[Page]).Replace("{base}", WebUtility.HtmlEncode(Request.PathBase + "/"), StringComparison.Ordinal)), "text/html; charset=utf-8");
    }

    /// <summary>
    /// Gets a file of the pages.
    /// </summary>
    /// <param name="file">The name.</param>
    /// <returns>The file.</returns>
    [HttpGet("Web/{file}")]
    public ActionResult GetFile([FromRoute] string file)
        => file != Page && _files.TryGetValue(file, out var content)
            ? Send(content, Path.GetExtension(file) switch { ".js" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8", ".png" => "image/png", ".woff2" => "font/woff2", ".webmanifest" => "application/manifest+json", _ => "image/svg+xml" })
            : NotFound();

    /// <summary>
    /// Gets the texts of the pages.
    /// </summary>
    /// <param name="language">The language of the reader.</param>
    /// <returns>Texts by key.</returns>
    [HttpGet("Strings")]
    public ActionResult<IReadOnlyDictionary<string, string>> GetStrings([FromQuery] string? language)
        => Ok(localizer.All(localizer.Choose(language, library.Language), "page."));

    private static FrozenDictionary<string, byte[]> Load()
    {
        var assembly = typeof(SiteController).Assembly;
        var prefix = typeof(Plugin).Namespace + ".Web.Site.";
        return assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).ToFrozenDictionary(
            n => n[prefix.Length..],
            n =>
            {
                using var stream = assembly.GetManifestResourceStream(n)!;
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                return copy.ToArray();
            },
            StringComparer.Ordinal);
    }

    /// <summary>
    /// Sends a file the browser may keep, as long as it asks every time whether it changed: after an update nobody sees old parts.
    /// </summary>
    private FileContentResult Send(byte[] content, string type)
    {
        Response.Headers.CacheControl = "no-cache";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return File(content, type, null, _tag);
    }
}
