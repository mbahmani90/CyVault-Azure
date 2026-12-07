using CyVault.Api.Card.Domain;

namespace CyVault.Api.Card.Api;

/// <summary>What the client sends to add a card or change its phone number.</summary>
public sealed record CardRequest(string? CardNumber, string? PhoneNumber, string? BankName);

/// <summary>What the API returns for a card: never the full number.</summary>
public sealed record CardResponse(
    string Id,
    string Last4,
    string Brand,
    string BankName,
    string PhoneNumber,
    DateTimeOffset CreatedAt);

/// <summary>Converts between the API's JSON and the domain's cards.</summary>
public static class CardApiMapper
{
    public static CardInput ToInput(CardRequest? request) =>
        new(request?.CardNumber, request?.PhoneNumber, request?.BankName);

    public static CardResponse ToResponse(CardRecord card) =>
        new(card.Id, card.Last4, card.Brand, card.BankName, card.PhoneNumber, card.CreatedAt);
}
