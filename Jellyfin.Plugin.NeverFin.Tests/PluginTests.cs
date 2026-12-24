using System.Reflection;
using Jellyfin.Plugin.NeverFin.Api;
using Jellyfin.Plugin.NeverFin.Configuration;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

public class PluginTests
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
