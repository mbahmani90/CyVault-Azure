using System.Text.Json;
using CyVault.Api.Auth;
using CyVault.Api.Card.Domain;
using CyVault.Api.Card.Domain.UseCases;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Card.Api;

/// <summary>
/// The signed-in user's cards, each linked to a phone number, over HTTP: each function checks the
/// token, reads the request, calls a use case and turns its result into a response. Like the
/// balance routes, no user ID is in any route: the user is always the oid from the access token.
/// </summary>
public sealed class CardFunctions(
    ListCards listCards,
    SaveCard saveCard,
    DeleteCard deleteCard,
    ILogger<CardFunctions> logger)
{
    [Function("ListCards")]
    public async Task<IActionResult> List(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "me/cards")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        var caller = await CallerAuthentication.AuthenticateAsync(req.HttpContext, CallerAuthentication.CardScope);
        if (caller.Failure is not null) return caller.Failure;

        var cards = await listCards.RunAsync(caller.ObjectId!, cancellationToken);
        return new OkObjectResult(cards.Select(CardApiMapper.ToResponse).ToList());
    }

    /// <summary>
    /// Adds the card, or changes the phone number of the card with this ID. The client picks the
    /// ID, so a retried request updates the same card instead of adding a second one.
    /// </summary>
    [Function("PutCard")]
    public async Task<IActionResult> Put(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "me/cards/{id}")] HttpRequest req,
        string id,
        CancellationToken cancellationToken)
    {
        var caller = await CallerAuthentication.AuthenticateAsync(req.HttpContext, CallerAuthentication.CardScope);
        if (caller.Failure is not null) return caller.Failure;
        if (!CardRules.IsValidId(id)) return InvalidId();

        CardRequest? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<CardRequest>(
                req.Body, JsonSerializerOptions.Web, cancellationToken);
        }
        catch (JsonException)
        {
            return new BadRequestObjectResult("The body must be JSON: { \"cardNumber\", \"phoneNumber\", \"bankName\" }.");
        }

        switch (await saveCard.RunAsync(caller.ObjectId!, id, CardApiMapper.ToInput(body), cancellationToken))
        {
            case SaveCardResult.Saved saved:
                logger.LogInformation("Stored card {Id} for {ObjectId}", id, caller.ObjectId);
                return new OkObjectResult(CardApiMapper.ToResponse(saved.Card));
            case SaveCardResult.Invalid invalid:
                return new BadRequestObjectResult(invalid.Message);
            case SaveCardResult.Conflict conflict:
                return new ConflictObjectResult(conflict.Message);
            case var other:
                throw new InvalidOperationException($"Unknown result {other.GetType().Name}.");
        }
    }

    [Function("DeleteCard")]
    public async Task<IActionResult> Delete(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "me/cards/{id}")] HttpRequest req,
        string id,
        CancellationToken cancellationToken)
    {
        var caller = await CallerAuthentication.AuthenticateAsync(req.HttpContext, CallerAuthentication.CardScope);
        if (caller.Failure is not null) return caller.Failure;
        if (!CardRules.IsValidId(id)) return InvalidId();

        await deleteCard.RunAsync(caller.ObjectId!, id, cancellationToken);
        return new NoContentResult();
    }

    private static BadRequestObjectResult InvalidId() =>
        new("The card ID must be 1-64 letters, digits, '-' or '_'.");
}
