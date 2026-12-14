using System.ClientModel;
using System.Text.Json;
using Azure;
using Azure.Identity;
using CyVault.Api.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Assistant;

/// <summary>
/// The AI assistant: the user asks a question about their own data and gets an answer.
/// The question goes to the agent loop (<see cref="AssistantChat"/>): the chat model the user picked
/// from the allowlist (<see cref="AssistantModels"/>), else the default, searches and sums the user's
/// balances through tools. Every tool uses the oid from the token,
/// never a user ID chosen by the model. Each answer's tokens and cost are saved to the usage table
/// and returned with it.
/// </summary>
public sealed class AssistantFunctions(
    AssistantChat chat,
    AssistantModels models,
    AssistantUsageLog usageLog,
    TimeProvider clock,
    ILogger<AssistantFunctions> logger)
{
    public const int MaxQuestionLength = 1000;

    /// <summary>Most earlier turns sent with a question; the app sends 6.</summary>
    public const int MaxHistoryTurns = 10;

    /// <summary>Longest earlier answer sent back with a question.</summary>
    public const int MaxHistoryAnswerLength = 4000;

    /// <summary>The 400 error code for a model id that isn't on the allowlist.</summary>
    public const string UnknownModelError = "unknown_model";

    [Function("PostAssistant")]
    public async Task<IActionResult> Ask(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "me/assistant")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        // The assistant will read the user's balances, so it needs the same scope as they do.
        var caller = await CallerAuthentication.AuthenticateAsync(req.HttpContext, CallerAuthentication.BalanceScope);
        if (caller.Failure is not null) return caller.Failure;

        AssistantRequest? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<AssistantRequest>(
                req.Body, JsonSerializerOptions.Web, cancellationToken);
        }
        catch (JsonException)
        {
            return new BadRequestObjectResult("The body must be JSON: { \"question\", \"history\", \"model\" }.");
        }

        var question = body?.Question?.Trim();
        if (string.IsNullOrEmpty(question) || question.Length > MaxQuestionLength)
            return new BadRequestObjectResult($"question must be 1-{MaxQuestionLength} characters.");

        var history = body!.History ?? [];
        if (history.Count > MaxHistoryTurns)
            return new BadRequestObjectResult($"history may have at most {MaxHistoryTurns} turns.");
        if (history.Any(turn =>
                string.IsNullOrWhiteSpace(turn?.Question) || turn.Question.Length > MaxQuestionLength ||
                string.IsNullOrWhiteSpace(turn.Answer) || turn.Answer.Length > MaxHistoryAnswerLength))
            return new BadRequestObjectResult(
                $"Each history turn needs a question of 1-{MaxQuestionLength} and an answer of 1-{MaxHistoryAnswerLength} characters.");

        var turns = history.Select(turn => new AssistantTurn(turn.Question!.Trim(), turn.Answer!.Trim())).ToList();

        // Only a model on the allowlist; none named means the default.
        var model = models.Find(body.Model);
        if (model is null && !string.IsNullOrWhiteSpace(body.Model))
            return new BadRequestObjectResult(new AssistantErrorResponse(
                UnknownModelError,
                $"model must be one of: {string.Join(", ", models.All.Select(m => m.Id))}."));

        if (model is null || !chat.IsConfigured(model.Id))
            return new ObjectResult("The assistant isn't set up here.") { StatusCode = StatusCodes.Status503ServiceUnavailable };

        try
        {
            var reply = await chat.AskAsync(model.Id, caller.ObjectId!, question, turns, cancellationToken);
            var pricing = model.Pricing;
            var cost = pricing.CostOf(reply.Usage);
            var answerId = await usageLog.SaveAsync(
                caller.ObjectId!, clock.GetUtcNow(), reply.Usage, reply.PromptVersion, cost, pricing.Currency,
                cancellationToken);
            // One line per answer with every number as its own field: the assistant workbook in
            // Application Insights charts these (infra/workbooks/assistant.workbook.json).
            logger.LogInformation(
                "Assistant usage for {ObjectId}: {Model}, prompt {PromptVersion}, {ModelCalls} model calls, " +
                "{InputTokens} input ({CachedInputTokens} cached) and {OutputTokens} output tokens, cost {Cost} {Currency}",
                caller.ObjectId, reply.Usage.Model, reply.PromptVersion, reply.Usage.ModelCalls, reply.Usage.InputTokens,
                reply.Usage.CachedInputTokens, reply.Usage.OutputTokens, cost, pricing.Currency);
            return new OkObjectResult(new AssistantResponse(
                reply.Answer, answerId, AssistantUsageMapper.ToResponse(reply.Usage, cost, pricing.Currency)));
        }
        // Still busy after the SDK's own retries: the user can ask again shortly.
        catch (ClientResultException e) when (e.Status == StatusCodes.Status429TooManyRequests)
        {
            logger.LogWarning(e, "The assistant's model is busy");
            return new ObjectResult("The assistant is busy, try again shortly.") { StatusCode = StatusCodes.Status503ServiceUnavailable };
        }
        catch (ClientResultException e)
        {
            logger.LogError(e, "The assistant's model failed with {Status}", e.Status);
            return new StatusCodeResult(StatusCodes.Status502BadGateway);
        }
        // The client's 30-second timeout, not the caller hanging up.
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(e, "The assistant didn't answer in time");
            return new StatusCodeResult(StatusCodes.Status504GatewayTimeout);
        }
        catch (RequestFailedException e)
        {
            logger.LogError(e, "The search service failed with {Status}", e.Status);
            return new StatusCodeResult(StatusCodes.Status502BadGateway);
        }
        catch (AuthenticationFailedException e)
        {
            logger.LogError(e, "Couldn't get a token for the assistant's model or search");
            return new StatusCodeResult(StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>The chat models the user may pick for <c>POST /me/assistant</c>, and the default.</summary>
    [Function("GetAssistantModels")]
    public async Task<IActionResult> Models(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "me/assistant/models")] HttpRequest req)
    {
        var caller = await CallerAuthentication.AuthenticateAsync(req.HttpContext, CallerAuthentication.BalanceScope);
        if (caller.Failure is not null) return caller.Failure;

        return new OkObjectResult(AssistantModelsMapper.ToResponse(models));
    }
}

/// <summary>
/// What the client sends: the user's question and the earlier turns of the conversation, oldest
/// first, so a follow-up like "what about October?" makes sense. The turns come from the client, so
/// they only steer the model: every tool still reads the caller's own data only. <c>Model</c> is an id
/// from <c>GET /me/assistant/models</c>; missing means the default. The prompt version is never the
/// client's to choose: the backend picks it for the model.
/// </summary>
public sealed record AssistantRequest(string? Question, IReadOnlyList<AssistantTurn>? History = null, string? Model = null);

/// <summary>One earlier question and the answer it got.</summary>
public sealed record AssistantTurn(string? Question, string? Answer);

/// <summary>
/// What the API returns: the assistant's answer, its id for rating it (null when its usage row
/// couldn't be saved), and what it used.
/// </summary>
public sealed record AssistantResponse(string Answer, string? AnswerId, AssistantUsageResponse Usage);

/// <summary>The tokens one answer used and what they cost. Cached input tokens are part of the input tokens.</summary>
public sealed record AssistantUsageResponse(
    int InputTokens, int CachedInputTokens, int OutputTokens, int TotalTokens, decimal Cost, string Currency);

/// <summary>A 400 the client can act on: a stable code and a message for people.</summary>
public sealed record AssistantErrorResponse(string Error, string Message);
