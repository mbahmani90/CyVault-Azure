using System.ClientModel;
using System.Globalization;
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
/// The AI assistant: the user asks a question about their own money or about stocks and gets an
/// answer. The question goes to the team lead (<see cref="AssistantChat"/>) on the chat model the
/// user picked from the allowlist (<see cref="AssistantModels"/>), else the default; it routes to the
/// sub-agents (accounts, stock), each on its own model. Every tool uses the oid from the token, never
/// a user ID chosen by a model. Each answer's tokens and cost, totalled over all the agents and each
/// part priced by its own model, are saved to the usage table and returned with it. Before any model
/// call, <see cref="AssistantLimits"/> checks the user's questions per minute and per day, the day's
/// token budget and an optional request id (429 or 409 when refused).
/// </summary>
public sealed class AssistantFunctions(
    AssistantChat chat,
    AssistantModels models,
    AssistantUsageLog usageLog,
    AssistantLimits limits,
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

    /// <summary>The 400 error code for a requestId that isn't a GUID.</summary>
    public const string InvalidRequestIdError = "invalid_request_id";

    /// <summary>The 429 error code for too many questions in a minute or a day (<see cref="AssistantLimits"/>).</summary>
    public const string RateLimitedError = "rate_limited";

    /// <summary>The 429 error code once the day's token budget is used up.</summary>
    public const string BudgetExceededError = "budget_exceeded";

    /// <summary>The 409 error code for a requestId already sent in the last 10 minutes.</summary>
    public const string DuplicateRequestError = "duplicate_request";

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
            return new BadRequestObjectResult("The body must be JSON: { \"question\", \"history\", \"model\", \"requestId\" }.");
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

        Guid? requestId = null;
        if (!string.IsNullOrWhiteSpace(body.RequestId))
        {
            if (!Guid.TryParse(body.RequestId, out var parsed))
                return new BadRequestObjectResult(new AssistantErrorResponse(
                    InvalidRequestIdError, "requestId must be a GUID, or left out."));
            requestId = parsed;
        }

        // Before any model call: the token budget, the request id and the question counters.
        AssistantLimitDecision limit;
        try
        {
            limit = await limits.TryStartAsync(caller.ObjectId!, requestId, cancellationToken);
        }
        catch (RequestFailedException e)
        {
            // Fail closed: without the counters nothing stops the model calls that cost money.
            logger.LogError(e, "Couldn't check the assistant limits for {ObjectId}", caller.ObjectId);
            return new ObjectResult("The assistant is busy, try again shortly.") { StatusCode = StatusCodes.Status503ServiceUnavailable };
        }
        if (limit.Outcome != AssistantLimitOutcome.Allowed)
            return Refused(req, caller.ObjectId!, limit);

        var answered = false;
        try
        {
            var reply = await chat.AskAsync(model.Id, caller.ObjectId!, question, turns, cancellationToken);
            answered = true;
            // Lead and sub-agents together, for the daily token budget.
            await limits.AddTokensAsync(caller.ObjectId!, reply.Usage.TotalTokens, cancellationToken);
            // Each agent at its own model's prices; the currency is the lead's (all share Assistant:Pricing:Currency).
            var currency = model.Pricing.Currency;
            var agents = reply.Agents.Select(part => new PricedAgentUsage(part, PricingOf(part.Usage.Model).CostOf(part.Usage))).ToList();
            var cost = agents.Sum(part => part.Cost);
            var answerId = await usageLog.SaveAsync(
                caller.ObjectId!, clock.GetUtcNow(), reply.Usage, reply.PromptVersion, cost, currency, agents,
                cancellationToken);
            // One line per answer with every number as its own field: the assistant workbook in
            // Application Insights charts these (infra/workbooks/assistant.workbook.json). The totals
            // are over every agent; Model is the lead's, the one the user picked.
            logger.LogInformation(
                "Assistant usage for {ObjectId}: {Model}, prompt {PromptVersion}, {ModelCalls} model calls, " +
                "{InputTokens} input ({CachedInputTokens} cached) and {OutputTokens} output tokens, cost {Cost} {Currency}",
                caller.ObjectId, reply.Usage.Model, reply.PromptVersion, reply.Usage.ModelCalls, reply.Usage.InputTokens,
                reply.Usage.CachedInputTokens, reply.Usage.OutputTokens, cost, currency);
            // And one line per agent ("Assistant agent usage", so the workbook's totals don't count it twice).
            foreach (var part in agents)
            {
                logger.LogInformation(
                    "Assistant agent usage for {ObjectId}: {Agent} on {Model}, prompt {PromptVersion}, {ModelCalls} model calls, " +
                    "{InputTokens} input ({CachedInputTokens} cached) and {OutputTokens} output tokens, cost {Cost} {Currency}",
                    caller.ObjectId, part.Part.Agent, part.Part.Usage.Model, part.Part.PromptVersion, part.Part.Usage.ModelCalls,
                    part.Part.Usage.InputTokens, part.Part.Usage.CachedInputTokens, part.Part.Usage.OutputTokens, part.Cost, currency);
            }
            return new OkObjectResult(new AssistantResponse(
                reply.Answer, answerId, AssistantUsageMapper.ToResponse(reply.Usage, cost, currency)));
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
        finally
        {
            // No answer: the app may send the same request id again. The question still counted.
            if (!answered && requestId is { } id)
                await limits.ReleaseAsync(caller.ObjectId!, id, CancellationToken.None);
        }
    }

    private IActionResult Refused(HttpRequest req, string oid, AssistantLimitDecision limit)
    {
        if (limit.Outcome == AssistantLimitOutcome.Duplicate)
        {
            logger.LogInformation("Assistant duplicate request from {ObjectId}", oid);
            return new ConflictObjectResult(new AssistantErrorResponse(
                DuplicateRequestError, "This question was already sent."));
        }

        // One line per refusal, so the workbook can chart abuse and budget hits.
        logger.LogWarning(
            "Assistant refused for {ObjectId}: {Outcome} {Limit}, retry after {RetryAfter} s",
            oid, limit.Outcome, limit.Limit ?? "tokens_per_day", limit.RetryAfterSeconds);
        req.HttpContext.Response.Headers.RetryAfter = limit.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        var body = limit.Outcome == AssistantLimitOutcome.BudgetExceeded
            ? new AssistantErrorResponse(BudgetExceededError, "You've used today's assistant allowance. Try again tomorrow.")
            : limit.Limit == AssistantLimits.PerDayLimit
                ? new AssistantErrorResponse(RateLimitedError, "You've asked the most questions allowed today. Try again tomorrow.")
                : new AssistantErrorResponse(RateLimitedError, "Too many questions at once. Try again in a moment.");
        return new ObjectResult(body) { StatusCode = StatusCodes.Status429TooManyRequests };
    }

    // Sub-agents' models come from the same allowlist (SubAgentModel.Resolve checks it at start-up).
    private AssistantPricing PricingOf(string modelId) => models.Find(modelId)?.Pricing ?? AssistantPricing.Unset;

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
/// client's to choose: the backend picks it for the model. <c>RequestId</c> is an optional GUID the
/// client picks once per question: the same one again within 10 minutes is refused with 409.
/// </summary>
public sealed record AssistantRequest(
    string? Question, IReadOnlyList<AssistantTurn>? History = null, string? Model = null, string? RequestId = null);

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

/// <summary>An error the client can act on (400, 409, 429): a stable code and a message for people.</summary>
public sealed record AssistantErrorResponse(string Error, string Message);
