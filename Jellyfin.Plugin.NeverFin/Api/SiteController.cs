using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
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

    /// <summary>Texts as they are read, without escaping every accent.</summary>
    private static readonly JsonSerializerOptions _json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly FrozenDictionary<string, byte[]> _files = Load();

    /// <summary>Only the files of the page itself run or load, and nobody can put the page inside another.</summary>
    private static readonly string _policy = $"default-src 'none'; script-src 'self'; style-src 'self' 'sha256-{HashOfStyle()}'; img-src 'self'; font-src 'self'; manifest-src 'self'; connect-src 'self'; base-uri 'self'; form-action 'none'; frame-ancestors 'none'";

    /// <summary>It changes with every build, so what has it in its address never changes.</summary>
    internal static readonly string Build = typeof(SiteController).Assembly.ManifestModule.ModuleVersionId.ToString("N");
    private static readonly EntityTagHeaderValue _tag = new($"\"{Build}\"");

    private static readonly ConcurrentDictionary<string, byte[]> _texts = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets the personal page.
    /// </summary>
    /// <returns>The page.</returns>
    [HttpGet]
    public ActionResult GetPage()
    {
        Response.Headers.ContentSecurityPolicy = _policy;
        return Send(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(_files[Page]).Replace("{base}", WebUtility.HtmlEncode(Request.PathBase + "/"), StringComparison.Ordinal).Replace("{version}", Build, StringComparison.Ordinal)), "text/html; charset=utf-8");
    }

    /// <summary>
    /// Gets which build this is, for who has to know where the files of today are. Services in front of the server, such as
    /// Cloudflare, keep files for hours whatever they are told: an address without an extension is not a file to them.
    /// </summary>
    /// <returns>The build.</returns>
    [HttpGet("Build")]
    public ActionResult GetBuild()
    {
        Response.Headers.CacheControl = "no-store";
        return Content(Build, "text/plain");
    }

    /// <summary>
    /// Gets a file of the pages.
    /// </summary>
    /// <param name="file">The name.</param>
    /// <returns>The file.</returns>
    [HttpGet("Web/{file}")]
    public ActionResult GetFile([FromRoute] string file) => GetFile(string.Empty, file);

    /// <summary>
    /// Gets a file of the pages, by the build it is of: the browser keeps it and does not ask again.
    /// </summary>
    /// <param name="version">The build.</param>
    /// <param name="file">The name.</param>
    /// <returns>The file, always the one of today.</returns>
    [HttpGet("Web/{version}/{file}")]
    public ActionResult GetFile([FromRoute] string version, [FromRoute] string file)
        => file != Page && _files.TryGetValue(file, out var content)
            ? Send(content, Path.GetExtension(file) switch { ".js" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8", ".png" => "image/png", ".woff2" => "font/woff2", ".webmanifest" => "application/manifest+json", _ => "image/svg+xml" }, version == Build)
            : NotFound();

    /// <summary>
    /// Gets the texts of the pages.
    /// </summary>
    /// <param name="language">The language of the reader.</param>
    /// <returns>Texts by key.</returns>
    [HttpGet("Strings")]
    public ActionResult GetStrings([FromQuery] string? language)
    {
        var chosen = localizer.Choose(language, library.Language);
        return Send(
            _texts.GetOrAdd(chosen, l => JsonSerializer.SerializeToUtf8Bytes(localizer.All(l, "page."), _json)),
            "application/json; charset=utf-8",
            tag: new EntityTagHeaderValue($"\"{Build}-{chosen}\""));
    }

    /// <summary>What there is to see before the first file arrives is in the page itself, and the browser takes it only with its fingerprint.</summary>
    private static string HashOfStyle()
    {
        var html = Encoding.UTF8.GetString(_files[Page]);
        var start = html.IndexOf("<style>", StringComparison.Ordinal) + "<style>".Length;
        var style = html[start..html.IndexOf("</style>", StringComparison.Ordinal)].ReplaceLineEndings("\n"); // as the browser reads it
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(style)));
    }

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
    /// <param name="content">The file.</param>
    /// <param name="type">Its type.</param>
    /// <param name="isForever">Its address changes with every build, so it need not ask.</param>
    /// <param name="tag">What tells it from the others with the same address.</param>
    private FileContentResult Send(byte[] content, string type, bool isForever = false, EntityTagHeaderValue? tag = null)
    {
        Response.Headers.CacheControl = isForever ? "public, max-age=31536000, immutable" : "no-cache";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return File(content, type, null, tag ?? _tag);
    }
}
