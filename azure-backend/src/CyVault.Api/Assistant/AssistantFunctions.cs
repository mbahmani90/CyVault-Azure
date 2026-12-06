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
/// The question goes to the agent loop (<see cref="AssistantChat"/>): the chat model on Foundry
/// searches and sums the user's balances through tools. Every tool uses the oid from the token,
/// never a user ID chosen by the model.
/// </summary>
public sealed class AssistantFunctions(AssistantChat chat, ILogger<AssistantFunctions> logger)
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

        if (!chat.IsConfigured)
            return new ObjectResult("The assistant isn't set up here.") { StatusCode = StatusCodes.Status503ServiceUnavailable };

        try
        {
            var answer = await chat.AskAsync(caller.ObjectId!, question, cancellationToken);
            logger.LogInformation("Answered an assistant question from {ObjectId}", caller.ObjectId);
            return new OkObjectResult(new AssistantResponse(answer));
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
}

/// <summary>What the client sends: the user's question.</summary>
public sealed record AssistantRequest(string? Question);

/// <summary>What the API returns: the assistant's answer.</summary>
public sealed record AssistantResponse(string Answer);
