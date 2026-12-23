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

    [Fact]
    public void EveryEndpoint_IsForAdministratorsOnly()
    {
        var policy = typeof(NeverFinController).GetCustomAttribute<AuthorizeAttribute>()?.Policy;
        Assert.Equal(Policies.RequiresElevation, policy);
        var actions = typeof(NeverFinController).GetMethods().Where(m => m.GetCustomAttribute<HttpMethodAttribute>() is not null).ToList();
        Assert.NotEmpty(actions);
        Assert.All(actions, m => Assert.Null(m.GetCustomAttribute<AllowAnonymousAttribute>()));
        Assert.All(
            typeof(Plugin).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(ControllerBase))),
            t => Assert.NotNull(t.GetCustomAttribute<AuthorizeAttribute>()));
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
