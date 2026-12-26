using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Api;
using Jellyfin.Plugin.NeverFin.Configuration;
using Jellyfin.Plugin.NeverFin.Localization;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

public partial class PluginTests
{
    [Fact]
    public void Pages_PointToEmbeddedFiles()
    {
        var plugin = new Plugin(new Paths(), new NoXml());
        var files = typeof(Plugin).Assembly.GetManifestResourceNames();
        Assert.All(plugin.GetPages(), p => Assert.Contains(p.EmbeddedResourcePath, files));
    }

    /// <summary>Everything is for administrators, except what a person does for themselves and the files of the page, which contain no data.</summary>
    [Fact]
    public void Endpoints_SayWhoTheyAreFor()
    {
        var controllers = typeof(Plugin).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(ControllerBase)) && !t.IsAbstract).ToList();
        Assert.True(controllers.Count > 4);
        Assert.Equal([typeof(MeController)], controllers.Where(t => t.GetCustomAttribute<AuthorizeAttribute>() is { Policy: null }));
        Assert.Equal([typeof(SiteController)], controllers.Where(t => t.GetCustomAttribute<AllowAnonymousAttribute>() is not null));
        Assert.All(controllers.Except([typeof(MeController), typeof(SiteController)]), t => Assert.Equal(Policies.RequiresElevation, t.GetCustomAttribute<AuthorizeAttribute>()?.Policy));
        Assert.All(controllers.SelectMany(t => t.GetMethods()).Where(m => m.GetCustomAttribute<HttpMethodAttribute>() is not null), m => Assert.Null(m.GetCustomAttribute<AllowAnonymousAttribute>()));
        Assert.All(typeof(SiteController).GetMethods().SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()), a => Assert.Equal(["GET"], a.HttpMethods));
    }

    /// <summary>The pages are files that name each other: a wrong name would leave an empty page.</summary>
    [Fact]
    public void Site_NamesOnlyFilesThatExist()
    {
        var files = SiteFiles();
        Assert.Contains("app.js", files.Keys);
        foreach (var (name, content) in files.Where(f => Path.GetExtension(f.Key) is ".js" or ".html" or ".css" or ".webmanifest"))
        {
            var named = FileName().Matches(Encoding.UTF8.GetString(content)).Select(m => m.Groups[1].Value);
            Assert.Empty(named.Except(files.Keys).Select(n => $"{name}: {n}"));
        }

        // A script that asks another for something it does not have does not even start.
        var exported = files.Where(f => f.Key.EndsWith(".js", StringComparison.Ordinal))
            .ToDictionary(f => f.Key, f => Exported().Matches(Encoding.UTF8.GetString(f.Value)).Select(m => m.Groups[1].Value).ToHashSet());
        foreach (var name in exported.Keys)
        {
            foreach (Match import in Imported().Matches(Encoding.UTF8.GetString(files[name])))
            {
                Assert.Empty(import.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Except(exported[import.Groups[2].Value]).Select(n => $"{name}: {n}"));
            }
        }
    }

    /// <summary>A browser that gets the wrong type refuses the file, and the app cannot be installed.</summary>
    [Theory]
    [InlineData("app.js", "text/javascript; charset=utf-8")]
    [InlineData("neverfin.css", "text/css; charset=utf-8")]
    [InlineData("app.webmanifest", "application/manifest+json")]
    [InlineData("icon-192.png", "image/png")]
    [InlineData("display.woff2", "font/woff2")]
    [InlineData("paypal.svg", "image/svg+xml")]
    public void Site_SendsTheRightType(string file, string type)
    {
        var site = new SiteController(null!, null!) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        Assert.Equal(type, Assert.IsType<FileContentResult>(site.GetFile(file)).ContentType);
        Assert.IsType<NotFoundResult>(site.GetFile("me.html"));
    }

    /// <summary>What has the build in its address is kept without asking again, and an old address still gets the files of today.</summary>
    [Fact]
    public void Site_KeepsWhatCannotChange()
    {
        (string Html, Func<string, string, string?> Cache) Open()
        {
            SiteController New() => new(new Localizer(), new FakeLibrary()) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
            return (Encoding.UTF8.GetString(Assert.IsType<FileContentResult>(New().GetPage()).FileContents), (version, file) =>
            {
                var site = New();
                Assert.IsType<FileContentResult>(site.GetFile(version, file));
                return site.Response.Headers.CacheControl;
            });
        }

        var (html, cache) = Open();
        var version = BuildInAddress().Match(html).Groups[1].Value;
        Assert.DoesNotContain("{version}", html, StringComparison.Ordinal);
        Assert.Contains("immutable", cache(version, "app.js"), StringComparison.Ordinal);
        Assert.Equal("no-cache", cache("an-older-one", "app.js"));
        Assert.Equal("no-cache", cache(string.Empty, "app.js"));
    }

    /// <summary>The texts are a third of the page: whoever has them already is told so, and never gets those of another language.</summary>
    [Fact]
    public void Site_TextsHaveATagForEachLanguage()
    {
        string Tag(string language)
        {
            var site = new SiteController(new Localizer(), new FakeLibrary()) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
            var texts = Assert.IsType<FileContentResult>(site.GetStrings(language));
            Assert.Equal(language, System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(texts.FileContents)!["page.lang"]);
            return texts.EntityTag!.Tag.ToString();
        }

        Assert.Equal(Tag("it"), Tag("it"));
        Assert.NotEqual(Tag("it"), Tag("en"));
    }

    private static Dictionary<string, byte[]> SiteFiles()
    {
        const string Prefix = "Jellyfin.Plugin.NeverFin.Web.Site.";
        var assembly = typeof(Plugin).Assembly;
        return assembly.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).ToDictionary(n => n[Prefix.Length..], n =>
        {
            using var copy = new MemoryStream();
            assembly.GetManifestResourceStream(n)!.CopyTo(copy);
            return copy.ToArray();
        });
    }

    [GeneratedRegex(@"[""'/(]([\w-]+\.(?:js|css|png|svg|woff2|webmanifest))[""')]")]
    private static partial Regex FileName();

    [GeneratedRegex("Web/([0-9a-f]{32})/me[.]js")]
    private static partial Regex BuildInAddress();

    [GeneratedRegex(@"^export (?:default )?(?:async )?(?:function|const|let) (\w+)", RegexOptions.Multiline)]
    private static partial Regex Exported();

    [GeneratedRegex(@"import \{([^}]*)\} from '\./([\w-]+\.js)'")]
    private static partial Regex Imported();

    [Fact]
    public void Configuration_HasNothingThatLooksLikeASecret()
        => Assert.DoesNotContain(
            typeof(PluginConfiguration).GetProperties(),
            p => new[] { "token", "key", "secret", "password" }.Any(s => p.Name.Contains(s, StringComparison.OrdinalIgnoreCase)));

    private sealed class Paths : IApplicationPaths
    {
        private static readonly string _root = Directory.CreateTempSubdirectory("neverfin").FullName;

        public string ProgramDataPath => _root;

        public string WebPath => _root;

        public string ProgramSystemPath => _root;

        public string DataPath => _root;

        public string ImageCachePath => _root;

        public string PluginsPath => _root;

        public string PluginConfigurationsPath => _root;

        public string LogDirectoryPath => _root;

        public string ConfigurationDirectoryPath => _root;

        public string SystemConfigurationFilePath => _root;

        public string CachePath => _root;

        public string TempDirectory => _root;

        public string VirtualDataPath => _root;

        public string TrickplayPath => _root;

        public string BackupPath => _root;

        public void MakeSanityCheckOrThrow()
        {
        }

        public void CreateAndCheckMarker(string path, string markerName, bool recursive = false)
        {
        }
    }

    private sealed class NoXml : IXmlSerializer
    {
        public object? DeserializeFromStream(Type type, Stream stream) => null;

        public void SerializeToStream(object obj, Stream stream)
        {
        }

        public void SerializeToFile(object obj, string file)
        {
        }

        public object? DeserializeFromFile(Type type, string file) => Activator.CreateInstance(type);

        public object? DeserializeFromBytes(Type type, byte[] buffer) => null;
    }
}
