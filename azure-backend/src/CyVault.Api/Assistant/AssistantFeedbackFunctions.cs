using System.Text.Json;
using System.Text.RegularExpressions;
using Azure;
using Azure.Identity;
using CyVault.Api.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Assistant;

/// <summary>
/// Like or dislike of one of the user's answers. With a dislike, the user may share the chat: the
/// app sends the earlier turns, the question and the answer, and they're kept encrypted for 90
/// days to become eval cases. Diagram: docs/azure/assistant-feedback-flow.svg.
/// </summary>
public sealed partial class AssistantFeedbackFunctions(
    AssistantFeedbackStore store,
    ILogger<AssistantFeedbackFunctions> logger)
{
    [Function("PostAssistantFeedback")]
    public async Task<IActionResult> Rate(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "me/assistant/feedback")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        // Rates an answer about the user's balances: the same scope as asking.
        var caller = await CallerAuthentication.AuthenticateAsync(req.HttpContext, CallerAuthentication.BalanceScope);
        if (caller.Failure is not null) return caller.Failure;

        AssistantFeedbackRequest? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<AssistantFeedbackRequest>(
                req.Body, JsonSerializerOptions.Web, cancellationToken);
        }
        catch (JsonException)
        {
            return new BadRequestObjectResult("The body must be JSON: { \"answerId\", \"rating\", \"sharedChat\" }.");
        }

        if (body?.AnswerId is not { } answerId || !AnswerIdPattern().IsMatch(answerId))
            return new BadRequestObjectResult("answerId must be the id an answer came with.");

        AssistantRating rating;
        switch (body.Rating)
        {
            case "up": rating = AssistantRating.Up; break;
            case "down": rating = AssistantRating.Down; break;
            default: return new BadRequestObjectResult("rating must be \"up\" or \"down\".");
        }

        SharedChat? chat = null;
        if (body.SharedChat is { } shared)
        {
            if (rating != AssistantRating.Down)
                return new BadRequestObjectResult("A chat can only be shared with a dislike.");
            if (Invalid(shared))
                return new BadRequestObjectResult(
                    $"sharedChat needs a question of 1-{AssistantFunctions.MaxQuestionLength} characters, an answer of " +
                    $"1-{AssistantFunctions.MaxHistoryAnswerLength} and at most {AssistantFunctions.MaxHistoryTurns} " +
                    "earlier turns like them.");
            chat = new SharedChat(
                (shared.History ?? []).Select(turn => new AssistantTurn(turn.Question!.Trim(), turn.Answer!.Trim())).ToList(),
                shared.Question!.Trim(),
                shared.Answer!.Trim());
        }

        try
        {
            return await store.SaveAsync(caller.ObjectId!, answerId, rating, chat, cancellationToken) switch
            {
                FeedbackResult.AnswerNotFound => new NotFoundResult(),
                _ => new NoContentResult(),
            };
        }
        catch (RequestFailedException e)
        {
            logger.LogError(e, "Couldn't save assistant feedback, storage or Key Vault failed with {Status}", e.Status);
            return new StatusCodeResult(StatusCodes.Status502BadGateway);
        }
        catch (AuthenticationFailedException e)
        {
            logger.LogError(e, "Couldn't get a token for storage or Key Vault");
            return new StatusCodeResult(StatusCodes.Status502BadGateway);
        }
    }

    private static bool Invalid(SharedChatRequest chat) =>
        InvalidTurn(chat.Question, chat.Answer) ||
        chat.History is { Count: > AssistantFunctions.MaxHistoryTurns } ||
        (chat.History ?? []).Any(turn => turn is null || InvalidTurn(turn.Question, turn.Answer));

    private static bool InvalidTurn(string? question, string? answer) =>
        string.IsNullOrWhiteSpace(question) || question.Length > AssistantFunctions.MaxQuestionLength ||
        string.IsNullOrWhiteSpace(answer) || answer.Length > AssistantFunctions.MaxHistoryAnswerLength;

    // As AssistantUsageMapper makes it: 19 digits of reversed ticks, then a GUID without dashes.
    [GeneratedRegex("^[0-9]{19}_[0-9a-f]{32}$")]
    private static partial Regex AnswerIdPattern();
}

/// <summary>
/// What the client sends: the answer's id, "up" or "down", and with a dislike, optionally, the
/// chat the user agreed to share.
/// </summary>
public sealed record AssistantFeedbackRequest(string? AnswerId, string? Rating, SharedChatRequest? SharedChat = null);

/// <summary>The earlier turns sent with the question (oldest first), the question and the answer.</summary>
public sealed record SharedChatRequest(string? Question, string? Answer, IReadOnlyList<AssistantTurn>? History = null);
