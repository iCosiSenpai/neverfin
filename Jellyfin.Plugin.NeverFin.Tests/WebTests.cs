using Jellyfin.Plugin.NeverFin.Api;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Web;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests
{
    /// <summary>The whole message inside Jellyfin's page.</summary>
    public class WebTests
    {
        private const string Page = "<!doctype html><html><head></head><body><div></div></body></html>";

        private static readonly Guid _anna = Guid.NewGuid();
        private static readonly TimeSpan _long = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan _short = TimeSpan.FromMilliseconds(50);
        private static readonly ScreenMessage _message = new("en", Message.Notice("hello"));
        private static readonly Func<string?, ScreenMessage> _write = language => language == "en" ? _message : throw new InvalidOperationException();

        private readonly WebScreens _screens = new();

        [Fact]
        public async Task PageFirst_GetsTheMessage()
        {
            var page = _screens.WaitAsync(_anna, "browser", "en", _long, default);
            Assert.True(await _screens.ShowAsync(_anna, "browser", _write, TimeSpan.Zero, default));
            Assert.Same(_message, await page);
            Assert.False(await _screens.ShowAsync(_anna, "browser", _write, TimeSpan.Zero, default)); // once
        }

        [Fact]
        public async Task MessageFirst_WaitsForThePage()
        {
            var message = _screens.ShowAsync(_anna, "browser", _write, _long, default);
            Assert.Same(_message, await _screens.WaitAsync(_anna, "browser", "en", _long, default));
            Assert.True(await message);
        }

        /// <summary>What nobody came for is told in another way, so it must not appear later as well.</summary>
        [Fact]
        public async Task NobodyComes_NothingIsLeft()
        {
            Assert.False(await _screens.ShowAsync(_anna, "browser", _write, _short, default));
            Assert.Null(await _screens.WaitAsync(_anna, "browser", "en", _short, default));
            Assert.False(await _screens.ShowAsync(_anna, "browser", _write, TimeSpan.Zero, default));
        }

        [Fact]
        public async Task PageThatIsGone_TakesNothing()
        {
            using var closed = new CancellationTokenSource();
            var page = _screens.WaitAsync(_anna, "browser", "en", _long, closed.Token);
            await closed.CancelAsync();
            Assert.Null(await page);
            Assert.False(await _screens.ShowAsync(_anna, "browser", _write, TimeSpan.Zero, default));
        }

        /// <summary>A second page of the same browser takes the place of the first; other people and browsers have nothing to do with it.</summary>
        [Fact]
        public async Task OnlyTheRightPage()
        {
            var first = _screens.WaitAsync(_anna, "browser", "en", _long, default);
            var second = _screens.WaitAsync(_anna, "browser", "en", _long, default);
            Assert.Null(await first);
            Assert.False(await _screens.ShowAsync(Guid.NewGuid(), "browser", _write, TimeSpan.Zero, default));
            Assert.False(await _screens.ShowAsync(_anna, "phone", _write, TimeSpan.Zero, default));
            Assert.True(await _screens.ShowAsync(_anna, "browser", _write, TimeSpan.Zero, default));
            Assert.Same(_message, await second);
        }

        /// <summary>The name of the device comes from the page: a script could make up any number of them.</summary>
        [Fact]
        public async Task TooManyPages_AreNotKeptWaiting()
        {
            var pages = Enumerable.Range(0, 10).Select(i => _screens.WaitAsync(_anna, "browser " + i, "en", _long, default)).ToList();
            Assert.Null(await _screens.WaitAsync(_anna, "one more", "en", _long, default).WaitAsync(_long / 2));
            Assert.DoesNotContain(pages, page => page.IsCompleted);

            var again = _screens.WaitAsync(_anna, "browser 3", "en", _long, default); // the same browser takes its own place
            var other = _screens.WaitAsync(Guid.NewGuid(), "one more", "en", _long, default);
            Assert.True(await _screens.ShowAsync(_anna, "browser 3", _write, TimeSpan.Zero, default));
            Assert.Same(_message, await again);
            Assert.False(other.IsCompleted); // someone else has places of their own
        }

        [Fact]
        public void Script_IsAddedOnce_AndOnlyToThePage()
        {
            var changed = WebClient.AddScript(new WebFile { Contents = Page })!;
            Assert.Equal(Page.Replace("</body>", $"""<script type="module" src="../NeverFin/Web/{SiteController.Build}/screen.js"></script></body>""", StringComparison.Ordinal), changed);
            Assert.Null(WebClient.AddScript(new WebFile { Contents = changed }));

            // The names of files are matched loosely, so a script may arrive here; and a file that is not there arrives empty.
            Assert.Null(WebClient.AddScript(new WebFile { Contents = "const page = '<!doctype html><body></body>';" }));
            Assert.Null(WebClient.AddScript(new WebFile()));
            Assert.Null(WebClient.AddScript(new WebFile { Contents = "<!doctype html><p>no end" }));
        }

        [Fact]
        public void FileTransformation_IsAskedInItsWay_AndMayNotBeThere()
        {
            Assert.False(WebClient.Register(null));
            Assert.False(WebClient.Register(typeof(string).Assembly));
            Assert.True(WebClient.Register(typeof(Jellyfin.Plugin.FileTransformation.PluginInterface).Assembly));

            var request = System.Text.Json.JsonDocument.Parse(Jellyfin.Plugin.FileTransformation.PluginInterface.Request!.Text).RootElement;
            string Value(string name) => request.GetProperty(name).GetString()!;
            Assert.True(Guid.TryParse(Value("id"), out _));
            Assert.Equal("index.html", Value("fileNamePattern"));

            // It looks for the method by these names, and fills an object with the text of the file.
            var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.FullName == Value("callbackAssembly"));
            var method = assembly.GetType(Value("callbackClass"))!.GetMethod(Value("callbackMethod"))!;
            Assert.True(method.IsStatic);
            Assert.NotNull(method.GetParameters().Single().ParameterType.GetProperty("Contents"));
        }
    }
}

namespace Jellyfin.Plugin.FileTransformation
{
    /// <summary>What NeverFin uses of the real plugin, with the same names.</summary>
    public static class PluginInterface
    {
        public static FakeJson? Request { get; private set; }

        public static void RegisterTransformation(FakeJson payload) => Request = payload;
    }

    public sealed record FakeJson(string Text)
    {
        public static FakeJson Parse(string json) => new(json);
    }
}
