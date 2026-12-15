using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OpenAI;

namespace SyncDev.Intelligence.Services;

public sealed record ProviderTarget(
    string ProviderConnectionId,
    string ProviderType,
    string BaseUrl,
    string ApiKey,
    string ModelId,
    bool IsLocal);

public sealed record ModelCompletionResult(
    string Content,
    string ModelUsed,
    string ProviderType,
    int PromptTokens,
    int CompletionTokens);

/// <summary>One increment of a streamed completion. Token counts, when the provider reports them, arrive on any update.</summary>
public sealed record ProviderStreamUpdate(string Delta, int? PromptTokens = null, int? CompletionTokens = null);

public interface IProviderAdapter
{
    Task<(bool Ok, string Message, IReadOnlyList<string> Models)> TestConnectionAsync(
        ProviderTarget target,
        CancellationToken cancellationToken);

    Task<ModelCompletionResult> CompleteAsync(
        ProviderTarget target,
        string systemPrompt,
        string userPrompt,
        CancellationToken cancellationToken);

    /// <summary>
    /// Streams a completion. Adapters that cannot stream inherit this default, which returns the whole answer as a
    /// single update, so callers can always use the streaming path.
    /// </summary>
    IAsyncEnumerable<ProviderStreamUpdate> CompleteStreamingAsync(
        ProviderTarget target,
        string systemPrompt,
        string userPrompt,
        CancellationToken cancellationToken) =>
        CompleteAsSingleUpdateAsync(this, target, systemPrompt, userPrompt, cancellationToken);

    private static async IAsyncEnumerable<ProviderStreamUpdate> CompleteAsSingleUpdateAsync(
        IProviderAdapter adapter,
        ProviderTarget target,
        string systemPrompt,
        string userPrompt,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var result = await adapter.CompleteAsync(target, systemPrompt, userPrompt, cancellationToken);
        yield return new ProviderStreamUpdate(result.Content, result.PromptTokens, result.CompletionTokens);
    }
}

public sealed partial class DefaultProviderAdapter : IProviderAdapter
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<DefaultProviderAdapter> _logger;

    private static readonly string[] DefaultAnthropicModels =
    [
        "claude-sonnet-4-20250514",
        "claude-3-5-haiku-20241022",
    ];

    public DefaultProviderAdapter(
        IHttpClientFactory httpClientFactory,
        ILogger<DefaultProviderAdapter> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<(bool Ok, string Message, IReadOnlyList<string> Models)> TestConnectionAsync(
        ProviderTarget target,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        try
        {
            if (string.Equals(target.ProviderType, "ollama", StringComparison.OrdinalIgnoreCase))
            {
                using var client = new OllamaApiClient(new Uri(target.BaseUrl));
                var models = await client.ListLocalModelsAsync(cancellationToken);
                var names = models.Select(m => m.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
                return (true, $"Connected to Ollama ({names.Count} models).", names);
            }

            if (string.Equals(target.ProviderType, "anthropic", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(target.ApiKey))
                {
                    return (false, "Anthropic API key is required.", []);
                }

                var http = _httpClientFactory.CreateClient("ai-provider");
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{target.BaseUrl.TrimEnd('/')}/models");
                req.Headers.Add("x-api-key", target.ApiKey);
                req.Headers.Add("anthropic-version", "2023-06-01");
                using var resp = await http.SendAsync(req, cancellationToken);
                if (!resp.IsSuccessStatusCode)
                {
                    return (false, $"Anthropic returned HTTP {(int)resp.StatusCode}.", []);
                }

                var json = await resp.Content.ReadAsStringAsync(cancellationToken);
                var parsed = ParseModelList(json);
                return (true, "Connected to Anthropic.", parsed.Count > 0 ? parsed : DefaultAnthropicModels);
            }

            var modelEndpoint = $"{target.BaseUrl.TrimEnd('/')}/models";
            var compatHttp = _httpClientFactory.CreateClient("ai-provider");
            using var compatReq = new HttpRequestMessage(HttpMethod.Get, modelEndpoint);
            if (!string.IsNullOrWhiteSpace(target.ApiKey))
            {
                compatReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.ApiKey);
            }

            using var compatResp = await compatHttp.SendAsync(compatReq, cancellationToken);
            if (!compatResp.IsSuccessStatusCode)
            {
                return (false, $"Provider returned HTTP {(int)compatResp.StatusCode}.", []);
            }

            var compatBody = await compatResp.Content.ReadAsStringAsync(cancellationToken);
            var compatModels = ParseModelList(compatBody);
            return (true, $"Connected ({compatModels.Count} models visible).", compatModels);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            LogProviderTestFailed(_logger, target.ProviderType, ex.GetType().Name);
            return (false, $"Provider check failed ({ex.GetType().Name}).", []);
        }
    }

    public async Task<ModelCompletionResult> CompleteAsync(
        ProviderTarget target,
        string systemPrompt,
        string userPrompt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (string.Equals(target.ProviderType, "anthropic", StringComparison.OrdinalIgnoreCase))
        {
            return await CompleteAnthropicAsync(target, systemPrompt, userPrompt, cancellationToken);
        }

        using var chatClient = CreateMicrosoftAiChatClient(target);
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, systemPrompt),
            new(ChatRole.User, userPrompt),
        };

        var response = await chatClient.GetResponseAsync(messages, cancellationToken: cancellationToken);
        var content = response.Text ?? string.Empty;
        var inputTokens = (int)(response.Usage?.InputTokenCount ?? EstimateTokens(systemPrompt.Length + userPrompt.Length));
        var outputTokens = (int)(response.Usage?.OutputTokenCount ?? EstimateTokens(content.Length));
        return new ModelCompletionResult(content, target.ModelId, target.ProviderType, inputTokens, outputTokens);
    }

    public async IAsyncEnumerable<ProviderStreamUpdate> CompleteStreamingAsync(
        ProviderTarget target,
        string systemPrompt,
        string userPrompt,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (string.Equals(target.ProviderType, "anthropic", StringComparison.OrdinalIgnoreCase))
        {
            await foreach (var update in CompleteAnthropicStreamingAsync(target, systemPrompt, userPrompt, cancellationToken))
            {
                yield return update;
            }

            yield break;
        }

        using var chatClient = CreateMicrosoftAiChatClient(target);
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, systemPrompt),
            new(ChatRole.User, userPrompt),
        };

        await foreach (var update in chatClient.GetStreamingResponseAsync(messages, cancellationToken: cancellationToken))
        {
            int? inputTokens = null;
            int? outputTokens = null;
            foreach (var content in update.Contents)
            {
                if (content is UsageContent usage)
                {
                    inputTokens = (int?)usage.Details.InputTokenCount ?? inputTokens;
                    outputTokens = (int?)usage.Details.OutputTokenCount ?? outputTokens;
                }
            }

            var text = update.Text ?? string.Empty;
            if (text.Length > 0 || inputTokens is not null || outputTokens is not null)
            {
                yield return new ProviderStreamUpdate(text, inputTokens, outputTokens);
            }
        }
    }

    private async IAsyncEnumerable<ProviderStreamUpdate> CompleteAnthropicStreamingAsync(
        ProviderTarget target,
        string systemPrompt,
        string userPrompt,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var http = _httpClientFactory.CreateClient("ai-provider");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{target.BaseUrl.TrimEnd('/')}/messages");
        req.Headers.Add("x-api-key", target.ApiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");
        req.Content = new StringContent(
            JsonSerializer.Serialize(new
            {
                model = target.ModelId,
                max_tokens = 1400,
                stream = true,
                system = systemPrompt,
                messages = new[] { new { role = "user", content = userPrompt } },
            }),
            Encoding.UTF8,
            "application/json");

        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Anthropic HTTP {(int)resp.StatusCode}", null, resp.StatusCode);
        }

        await using var body = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(body);
        int? inputTokens = null;
        int? outputTokens = null;

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            var json = line["data:".Length..].Trim();
            if (json.Length == 0)
            {
                continue;
            }

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
            switch (type)
            {
                case "message_start"
                    when root.TryGetProperty("message", out var message)
                         && message.TryGetProperty("usage", out var startUsage)
                         && startUsage.TryGetProperty("input_tokens", out var inTok):
                    inputTokens = inTok.GetInt32();
                    break;
                case "content_block_delta"
                    when root.TryGetProperty("delta", out var delta)
                         && delta.TryGetProperty("text", out var text)
                         && text.GetString() is { Length: > 0 } piece:
                    yield return new ProviderStreamUpdate(piece);
                    break;
                case "message_delta"
                    when root.TryGetProperty("usage", out var deltaUsage)
                         && deltaUsage.TryGetProperty("output_tokens", out var outTok):
                    outputTokens = outTok.GetInt32();
                    break;
                case "error":
                    throw new InvalidOperationException("Anthropic reported a streaming error.");
            }
        }

        if (inputTokens is not null || outputTokens is not null)
        {
            yield return new ProviderStreamUpdate(string.Empty, inputTokens, outputTokens);
        }
    }

    private static IChatClient CreateMicrosoftAiChatClient(ProviderTarget target)
    {
        if (string.Equals(target.ProviderType, "ollama", StringComparison.OrdinalIgnoreCase))
        {
            return new OllamaApiClient(new Uri(target.BaseUrl), target.ModelId);
        }

        var credential = new ApiKeyCredential(string.IsNullOrWhiteSpace(target.ApiKey) ? "no-key" : target.ApiKey);
        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(target.BaseUrl),
            // The router enforces the per-provider time budget with a cancellation token; keep the SDK's own network
            // timeout above it and retry at most once, so a rate-limited provider fails over quickly.
            NetworkTimeout = TimeSpan.FromMinutes(5),
            RetryPolicy = new ClientRetryPolicy(maxRetries: 1),
        };
        var openAi = new OpenAIClient(credential, options);
        return openAi.GetChatClient(target.ModelId).AsIChatClient();
    }

    private async Task<ModelCompletionResult> CompleteAnthropicAsync(
        ProviderTarget target,
        string systemPrompt,
        string userPrompt,
        CancellationToken cancellationToken)
    {
        var http = _httpClientFactory.CreateClient("ai-provider");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{target.BaseUrl.TrimEnd('/')}/messages");
        req.Headers.Add("x-api-key", target.ApiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");

        var payload = JsonSerializer.Serialize(new
        {
            model = target.ModelId,
            max_tokens = 1400,
            system = systemPrompt,
            messages = new[]
            {
                new { role = "user", content = userPrompt },
            },
        });
        req.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        using var resp = await http.SendAsync(req, cancellationToken);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Anthropic HTTP {(int)resp.StatusCode}");
        }

        using var doc = JsonDocument.Parse(body);
        var text = string.Empty;
        if (doc.RootElement.TryGetProperty("content", out var contentArray)
            && contentArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in contentArray.EnumerateArray())
            {
                if (item.TryGetProperty("text", out var t))
                {
                    text += t.GetString();
                }
            }
        }

        var inTok = doc.RootElement.TryGetProperty("usage", out var u)
            && u.TryGetProperty("input_tokens", out var it)
            ? it.GetInt32()
            : EstimateTokens(systemPrompt.Length + userPrompt.Length);
        var outTok = doc.RootElement.TryGetProperty("usage", out u)
            && u.TryGetProperty("output_tokens", out var ot)
            ? ot.GetInt32()
            : EstimateTokens(text.Length);

        return new ModelCompletionResult(text, target.ModelId, "anthropic", inTok, outTok);
    }

    private static List<string> ParseModelList(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var list = new List<string>();
            foreach (var item in data.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } modelId)
                {
                    list.Add(modelId);
                }
            }

            return list.Take(50).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static int EstimateTokens(int charLength) => Math.Max(1, charLength / 4);

    [LoggerMessage(
        EventId = 5101,
        Level = LogLevel.Warning,
        Message = "Provider test failed for {ProviderType}: {ExceptionType}")]
    private static partial void LogProviderTestFailed(ILogger logger, string providerType, string exceptionType);
}
