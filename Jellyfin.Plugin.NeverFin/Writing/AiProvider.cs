using Jellyfin.Plugin.NeverFin.Channels;

namespace Jellyfin.Plugin.NeverFin.Writing;

/// <summary>
/// A service with a language model. The page builds its guide from what is declared here and from the texts whose key
/// starts with "page." and the ID. Models are never listed here: they change every month, and the service knows them.
/// </summary>
/// <param name="Id">The ID. It is saved, so it never changes.</param>
/// <param name="Format">How to talk to it.</param>
/// <param name="Server">Its address, version included; null when the admin writes it.</param>
/// <param name="Key">Whether it wants a key; null when it may.</param>
public sealed record AiProvider(string Id, AiFormat Format, string? Server, bool? Key)
{
    /// <summary>The key of the settings of the AI among those of the channels.</summary>
    public const string Settings = "ai";

    /// <summary>Gets all of them, in the order of the page.</summary>
    public static IReadOnlyList<AiProvider> All { get; } =
    [
        new("claude", AiFormat.Anthropic, "https://api.anthropic.com/v1", true),
        new("openai", AiFormat.OpenAi, "https://api.openai.com/v1", true),
        new("deepseek", AiFormat.OpenAi, "https://api.deepseek.com", true),
        new("opencode", AiFormat.OpenAi, "https://opencode.ai/inference/openai/v1", true),
        new("ollama", AiFormat.OpenAi, null, false),
        new("ollamacloud", AiFormat.OpenAi, "https://ollama.com/v1", true),
        new("openailike", AiFormat.OpenAi, null, null),
        new("claudelike", AiFormat.Anthropic, null, null),
    ];

    /// <summary>Gets what the admin fills in. The model comes after, when the service can list them.</summary>
    public IReadOnlyList<ChannelField> Fields { get; } =
    [
        .. Server is null ? [new ChannelField("server", "url")] : Array.Empty<ChannelField>(),
        .. Key is false ? Array.Empty<ChannelField>() : [new ChannelField("key", "password", Key is true)],
    ];

    /// <summary>Gets a value indicating whether it only imitates another service, so that nobody knows what it can do.</summary>
    public bool IsCompatible => Key is null;

    /// <summary>
    /// Finds a service.
    /// </summary>
    /// <param name="id">Its ID.</param>
    /// <returns>The service, or null.</returns>
    public static AiProvider? Find(string? id) => All.FirstOrDefault(p => p.Id == id);

    /// <summary>
    /// Gets an address of the service.
    /// </summary>
    /// <param name="settings">What the admin wrote.</param>
    /// <param name="path">The last part, such as "models".</param>
    /// <returns>The address.</returns>
    public Uri Address(ChannelSettings settings, string path)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (Server is not null)
        {
            // OpenCode has one list for all the formats.
            return new Uri((Id == "opencode" && path == "models" ? "https://opencode.ai/inference/v1" : Server) + "/" + path);
        }

        // Addresses are written with the version in one format and without it in the other: both ways work here.
        var server = settings["server"].TrimEnd('/');
        var isWhole = Format == AiFormat.Anthropic ? server.EndsWith("/v1", StringComparison.Ordinal) : new Uri(server).AbsolutePath.Length > 1;
        return new Uri($"{server}{(isWhole ? string.Empty : "/v1")}/{path}");
    }
}

/// <summary>The two ways of talking to a language model that nearly every service understands.</summary>
public enum AiFormat
{
    /// <summary>OpenAI's Chat Completions.</summary>
    OpenAi,

    /// <summary>Anthropic's Messages.</summary>
    Anthropic,
}
