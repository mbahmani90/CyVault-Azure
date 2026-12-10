using Microsoft.Extensions.Logging;
using OpenAI.Embeddings;

namespace CyVault.Api.Assistant;

/// <summary>
/// Turns text into a vector with the embedding model on Foundry (text-embedding-3-small: 1536
/// numbers). Semantic search compares these vectors, so texts that mean the same thing ("Galp
/// fuel", "oil change") end up close to each other even without a shared word.
/// </summary>
public sealed class TextEmbeddings(EmbeddingClient? client, ILogger<TextEmbeddings> logger)
{
    /// <summary>
    /// The text's vector; null when no model is configured (local runs) or the call fails, so a
    /// missing vector never blocks the caller.
    /// </summary>
    public async Task<float[]?> TryEmbedAsync(string text, CancellationToken cancellationToken)
    {
        if (client is null || string.IsNullOrWhiteSpace(text)) return null;

        try
        {
            var embedding = await client.GenerateEmbeddingAsync(text, cancellationToken: cancellationToken);
            return embedding.Value.ToFloats().ToArray();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Couldn't embed a text");
            return null;
        }
    }

    /// <summary>
    /// One vector per text, in the same order, from a single call to the model; null when no model
    /// is configured or the call fails.
    /// </summary>
    public async Task<IReadOnlyList<float[]>?> TryEmbedAllAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        if (client is null || texts.Count == 0 || texts.Any(string.IsNullOrWhiteSpace)) return null;

        try
        {
            var embeddings = await client.GenerateEmbeddingsAsync(texts, cancellationToken: cancellationToken);
            return embeddings.Value.OrderBy(e => e.Index).Select(e => e.ToFloats().ToArray()).ToList();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Couldn't embed {Count} texts", texts.Count);
            return null;
        }
    }
}
