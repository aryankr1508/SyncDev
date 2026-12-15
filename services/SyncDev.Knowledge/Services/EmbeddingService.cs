using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.AI;
using OllamaSharp;
using Pgvector;
using SyncDev.Knowledge.Data;

namespace SyncDev.Knowledge.Services;

public interface IKnowledgeEmbeddingService
{
    Task<Vector> EmbedAsync(string text, CancellationToken cancellationToken = default);
}

public sealed partial class OllamaKnowledgeEmbeddingService : IKnowledgeEmbeddingService
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<OllamaKnowledgeEmbeddingService> _logger;

    public OllamaKnowledgeEmbeddingService(
        IConfiguration configuration,
        ILogger<OllamaKnowledgeEmbeddingService> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<Vector> EmbedAsync(string text, CancellationToken cancellationToken = default)
    {
        var ollamaUrl = _configuration["AI:OllamaUrl"];
        if (!string.IsNullOrWhiteSpace(ollamaUrl))
        {
            try
            {
                // A busy Ollama (e.g. loading or pulling a large chat model) must not stall search for the default
                // 100 s HttpClient timeout: give up quickly and use the deterministic vector instead.
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(
                    Math.Clamp(_configuration.GetValue("AI:EmbeddingTimeoutSeconds", 15), 1, 120)));
                using var client = new OllamaApiClient(new Uri(ollamaUrl), KnowledgeDbContext.FixedEmbeddingModel);
                IEmbeddingGenerator<string, Embedding<float>> generator = client;
                var embedding = await generator.GenerateVectorAsync(text, cancellationToken: timeoutCts.Token);
                if (embedding.Length == KnowledgeDbContext.FixedEmbeddingDimensions)
                {
                    return new Vector(embedding.ToArray());
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Only the caller's own cancellation propagates; a timeout or Ollama error falls back.
                LogOllamaEmbeddingFallback(_logger, ex);
            }
        }

        // Deterministic local normalized trigram projection to fixed 768 dimensions when Ollama isn't running.
        return CreateDeterministicVector(text);
    }

    public static Vector CreateDeterministicVector(string text)
    {
        var dims = new float[KnowledgeDbContext.FixedEmbeddingDimensions];
        var normalized = (text ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Length == 0)
        {
            dims[0] = 1f;
            return new Vector(dims);
        }

        var tokens = normalized.Split([' ', '\n', '\r', '\t', '.', ',', '(', ')', '{', '}', ':', ';'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens)
        {
            ProjectFeature(dims, token, 1.0f);
            for (var i = 0; i <= token.Length - 3; i++)
            {
                ProjectFeature(dims, token.Substring(i, 3), 0.5f);
            }
        }

        double normSq = 0;
        for (var i = 0; i < dims.Length; i++)
        {
            normSq += dims[i] * dims[i];
        }

        var norm = (float)Math.Sqrt(normSq);
        if (norm > 0f)
        {
            for (var i = 0; i < dims.Length; i++)
            {
                dims[i] /= norm;
            }
        }
        else
        {
            dims[0] = 1f;
        }

        return new Vector(dims);
    }

    private static void ProjectFeature(float[] dims, string feature, float weight)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(feature));
        var idx = BitConverter.ToUInt16(hash, 0) % dims.Length;
        var sign = (hash[2] & 1) == 0 ? 1f : -1f;
        dims[idx] += sign * weight;
    }

    [LoggerMessage(
        EventId = 6101,
        Level = LogLevel.Debug,
        Message = "Ollama embedding unavailable; using deterministic 768-d fallback vector.")]
    private static partial void LogOllamaEmbeddingFallback(ILogger logger, Exception exception);
}
