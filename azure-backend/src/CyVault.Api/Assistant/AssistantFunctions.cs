using System.Text.Json;
using CyVault.Api.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Assistant;

/// <summary>
/// The AI assistant: the user asks a question about their own data and gets an answer.
/// For now it only checks the caller and the question, and returns a fixed answer. Later it runs
/// the agent loop with a model in Foundry; every tool will use the oid from the token, never a
/// user ID chosen by the model.
/// </summary>
public sealed class AssistantFunctions(ILogger<AssistantFunctions> logger)
{
    public const int MaxQuestionLength = 1000;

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
            return new BadRequestObjectResult("The body must be JSON: { \"question\" }.");
        }

        var question = body?.Question?.Trim();
        if (string.IsNullOrEmpty(question) || question.Length > MaxQuestionLength)
            return new BadRequestObjectResult($"question must be 1-{MaxQuestionLength} characters.");

        logger.LogInformation("Assistant question from {ObjectId}", caller.ObjectId);
        return new OkObjectResult(new AssistantResponse("The assistant isn't connected yet."));
    }
}

/// <summary>What the client sends: the user's question.</summary>
public sealed record AssistantRequest(string? Question);

/// <summary>What the API returns: the assistant's answer.</summary>
public sealed record AssistantResponse(string Answer);
