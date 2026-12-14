namespace CyVault.Api.Stock.Domain;

/// <summary>Labels headlines by their effect on one company (a chat model; a fake in the tests).</summary>
public interface INewsLabeller
{
    /// <summary>False when no model is set up (local runs against Azurite): nothing gets labelled.</summary>
    bool IsConfigured { get; }

    /// <summary>
    /// One label (<see cref="NewsLabels"/>) per headline, in the same order, with the tokens the
    /// call used. Throws when the model's answer can't be read, so the headlines are tried again
    /// the next night instead of being stored with made-up labels.
    /// </summary>
    Task<NewsLabelling> LabelAsync(StockListing stock, IReadOnlyList<StockHeadline> headlines, CancellationToken cancellationToken);
}

public sealed record NewsLabelling(IReadOnlyList<int> Labels, int TokensUsed);
