using System.ClientModel;
using System.ClientModel.Primitives;
using Anthropic;
using Anthropic.Models.Messages;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Threa.NpcAgent;

/// <summary>A model the agent can ask: its name in the settings and its client.</summary>
/// <param name="Prices">What it costs; null when it is free.</param>
public sealed record ChatModel(string Name, IChatClient Client, int? MaxOutputTokens, TimeSpan Timeout, ModelPrices? Prices = null)
{
    /// <summary>What the GM is shown: the name in the settings and the model it stands for.</summary>
    public string Label => Client.GetService<ChatClientMetadata>()?.DefaultModelId is { } id && id != Name ? $"{Name} ({id})" : Name;
}

/// <summary>Creates the clients for the models in the settings.</summary>
public static class ChatModels
{
    private const int AnthropicMaxOutputTokens = 16_000;

    /// <summary>The model with that name, its fallback, that one's fallback, and so on.</summary>
    /// <param name="warn">Told of a fallback that can't be used; the ones before it can.</param>
    /// <exception cref="SettingsException">The named model can't be used.</exception>
    public static IReadOnlyList<ChatModel> CreateLine(AgentSettings settings, string name, Action<string> warn)
    {
        List<ChatModel> line = [Create(settings, name)];
        while (settings.Models[line[^1].Name].Fallback is { } next && !string.IsNullOrWhiteSpace(next)
               && !line.Any(m => m.Name.Equals(next, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                line.Add(Create(settings, next));
            }
            catch (SettingsException ex)
            {
                warn($"{line[^1].Name} has no fallback for now. {ex.Message}");
                break;
            }
        }
        return line;
    }

    private static ModelPrices? Prices(string name, PriceSettings? prices)
    {
        if (prices is null)
            return null;
        if (prices.Input < 0 || prices.Output < 0 || prices.CachedInput < 0 || prices.CacheWrite < 0)
            throw new SettingsException($"Models:{name}:UsdPerMillionTokens can't be negative.");
        return new ModelPrices(prices.Input, prices.CachedInput ?? prices.Input, prices.CacheWrite ?? prices.Input, prices.Output);
    }

    /// <param name="settings">The agent's settings.</param>
    /// <param name="name">The model's name in the settings, any case.</param>
    /// <param name="http">Replaces the providers' own HTTP client (tests).</param>
    /// <exception cref="SettingsException">There is no such model, or its settings are incomplete.</exception>
    public static ChatModel Create(AgentSettings settings, string name, HttpClient? http = null)
    {
        var (key, model) = settings.Models.FirstOrDefault(m => m.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (model is null)
            throw new SettingsException($"There is no model named \"{name}\". The settings have: {string.Join(", ", settings.Models.Keys)}.");
        if (string.IsNullOrWhiteSpace(model.ModelId))
            throw new SettingsException($"Models:{key}:ModelId is not set.");
        if (model.TimeoutSeconds < 1)
            throw new SettingsException($"Models:{key}:TimeoutSeconds must be at least 1.");

        Uri? endpoint = null;
        if (!string.IsNullOrWhiteSpace(model.Endpoint)
            && (!Uri.TryCreate(model.Endpoint, UriKind.Absolute, out endpoint) || endpoint.Scheme is not ("http" or "https")))
            throw new SettingsException($"Models:{key}:Endpoint is not a web address.");

        var timeout = TimeSpan.FromSeconds(model.TimeoutSeconds);
        var client = model.Provider.ToUpperInvariant() switch
        {
            "OPENAICOMPATIBLE" => OpenAICompatible(key, model, endpoint, timeout, http),
            "ANTHROPIC" => AnthropicClient(key, model, endpoint, timeout, http),
            _ => throw new SettingsException($"Models:{key}:Provider must be OpenAICompatible or Anthropic."),
        };
        return new ChatModel(key, client, model.MaxOutputTokens, timeout, Prices(key, model.UsdPerMillionTokens));
    }

    private static IChatClient OpenAICompatible(string name, ModelSettings model, Uri? endpoint, TimeSpan timeout, HttpClient? http)
    {
        if (endpoint is null)
            throw new SettingsException($"Models:{name}:Endpoint is not set.");
        var options = new OpenAIClientOptions { Endpoint = endpoint, NetworkTimeout = timeout };
        if (http is not null)
            options.Transport = new HttpClientPipelineTransport(http);
        // The SDK insists on a key; a local server without one ignores it
        var credential = new ApiKeyCredential(string.IsNullOrWhiteSpace(model.ApiKey) ? "none" : model.ApiKey);
        return new OpenAIClient(credential, options).GetChatClient(model.ModelId).AsIChatClient();
    }

    private static IChatClient AnthropicClient(string name, ModelSettings model, Uri? endpoint, TimeSpan timeout, HttpClient? http)
    {
        if (string.IsNullOrWhiteSpace(model.ApiKey))
            throw new SettingsException($"Models:{name}:ApiKey is not set.");
        var client = new AnthropicClient { ApiKey = model.ApiKey, Timeout = timeout };
        if (endpoint is not null)
            client = new AnthropicClient { ApiKey = model.ApiKey, Timeout = timeout, BaseUrl = endpoint.ToString().TrimEnd('/') };
        if (http is not null)
            client = new AnthropicClient { ApiKey = model.ApiKey, Timeout = timeout, HttpClient = http };
        return new CachingAnthropicChatClient(client.AsIChatClient(model.ModelId, AnthropicMaxOutputTokens));
    }

    /// <summary>
    /// Marks the system prompt as cacheable. Every decision is a new conversation with the same tools
    /// and system prompt (the guide), so this is what later decisions read back at the cached price.
    /// </summary>
    private sealed class CachingAnthropicChatClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            base.GetResponseAsync(messages.Select(Mark), options, cancellationToken);

        private static ChatMessage Mark(ChatMessage message) =>
            message.Role != ChatRole.System
                ? message
                : new ChatMessage(ChatRole.System,
                    [new TextContent(message.Text).WithCacheControl(new CacheControlEphemeral())]);
    }
}
