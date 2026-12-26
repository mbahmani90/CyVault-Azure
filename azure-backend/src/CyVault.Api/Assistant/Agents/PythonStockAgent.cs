using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Assistant.Agents;

/// <summary>
/// The stock sub-agent in Python (src/CyVault.Agents), asked over HTTP. The team lead can't tell it from
/// the C# <see cref="StockAgent"/>: same name, same result, and any failure is an exception the lead
/// turns into "not available". Only the question is sent, nothing about the user.
/// Diagram: docs/azure/python-stock-agent-architecture.svg.
/// </summary>
public sealed class PythonStockAgent(
    IHttpClientFactory httpClients, AssistantModels models, ILogger<PythonStockAgent> logger) : ISubAgent
{
    public const string HttpClientName = "python-stock-agent";

    /// <summary>
    /// Longest wait for an answer, token included. The app gives up after 120 s; this leaves the lead 60 s
    /// for its own two model calls (at most 30 s each try): picking the agent, then answering.
    /// </summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>A missing or null field is an error, not a silent 0 or null.</summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public string Name => StockAgent.AgentId;

    /// <summary>The answer to <paramref name="question"/>. <paramref name="caller"/> stays here: market data isn't per user.</summary>
    public async Task<SubAgentResult> AskAsync(string question, AgentCaller caller, CancellationToken cancellationToken)
    {
        // A new client per question: the factory reuses the connections, and renews them when DNS changes.
        var http = httpClients.CreateClient(HttpClientName);
        // Not PostAsJsonAsync: it sends the body in chunks, without a Content-Length, and a Python Function
        // then gets an empty body.
        using var content = new StringContent(
            JsonSerializer.Serialize(new StockAskRequestDto(question), Json), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync("api/stock/ask", content, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"The Python stock agent returned {(int)response.StatusCode}.", null, response.StatusCode);

        var body = await ReadAsync(response, cancellationToken);
        return PythonStockAgentMapper.ToResult(body, ModelId(body.Usage.Model));
    }

    private static async Task<StockAskResponseDto> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        StockAskResponseDto? body;
        try
        {
            body = await response.Content.ReadFromJsonAsync<StockAskResponseDto>(Json, cancellationToken);
        }
        catch (JsonException)
        {
            // Without the original error: its message can quote the response, and this one is logged.
            body = null;
        }

        // Negative tokens would give the user budget back, and a blank model would get the default's price.
        if (body is null || string.IsNullOrWhiteSpace(body.Usage.Model) || body.Usage.ModelCalls < 1 ||
            body.Usage.InputTokens < 0 || body.Usage.CachedInputTokens < 0 || body.Usage.OutputTokens < 0)
            throw new InvalidOperationException("The Python stock agent returned a 200 without a valid answer.");
        return body;
    }

    /// <summary>
    /// The allowlist's id for <paramref name="model"/>. The Python app has its own model setting, so it can
    /// name one that isn't on the list: the answer and its tokens still count, but it has no price here.
    /// </summary>
    private string ModelId(string model)
    {
        if (models.Find(model) is { } known) return known.Id;
        logger.LogError(
            "The Python stock agent used the model {Model}, which isn't in Assistant:Models: its cost is recorded as 0", model);
        return model;
    }
}

public static class PythonStockAgentServices
{
    /// <summary>
    /// Registers <see cref="PythonStockAgent"/> as the stock sub-agent, with its HTTP client. With an
    /// audience, every request carries a token of <paramref name="credential"/>, the app's Managed Identity.
    /// </summary>
    public static IServiceCollection AddPythonStockAgent(
        this IServiceCollection services, PythonStockAgentOptions options, TokenCredential credential)
    {
        var http = services.AddHttpClient(PythonStockAgent.HttpClientName, client =>
        {
            client.BaseAddress = options.Url;
            client.Timeout = PythonStockAgent.Timeout;
        });
        // A redirect would send the question to an address nobody configured; it's a failure instead.
        http.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        if (options.Audience is { } audience)
            http.AddHttpMessageHandler(() => new BearerTokenHandler(credential, audience));

        return services.AddKeyedSingleton<ISubAgent, PythonStockAgent>(StockAgent.AgentId);
    }
}
