using System.Runtime.InteropServices;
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
    /// The text's vector as bytes (little-endian floats), ready for a Table Storage column; null
    /// when no model is configured (local runs) or the call fails. A missing vector never blocks a
    /// save: the row can be embedded again later.
    /// </summary>
    public async Task<byte[]?> TryEmbedAsync(string text, CancellationToken cancellationToken)
    {
        if (client is null || string.IsNullOrWhiteSpace(text)) return null;

        try
        {
            var embedding = await client.GenerateEmbeddingAsync(text, cancellationToken: cancellationToken);
            return ToBytes(embedding.Value.ToFloats().Span);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Couldn't embed a text; it's saved without a vector");
            return null;
        }
    }

    public static byte[] ToBytes(ReadOnlySpan<float> vector) => MemoryMarshal.AsBytes(vector).ToArray();

    public static float[] ToFloats(byte[] bytes) => MemoryMarshal.Cast<byte, float>(bytes).ToArray();
}
