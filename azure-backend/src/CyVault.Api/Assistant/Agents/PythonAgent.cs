using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Assistant.Agents;

/// <summary>
/// A sub-agent in Python (src/CyVault.Agents), asked over HTTP. The team lead can't tell it from the C#
/// agent it stands in for: same name, same result, and any failure is an exception the lead turns into
/// "not available". Subclasses say what to send.
/// Diagram: docs/azure/python-stock-agent-architecture.svg.
/// </summary>
/// <param name="httpClientName">The name its HTTP client is registered under.</param>
/// <param name="path">The endpoint, e.g. api/stock/ask.</param>
public abstract class PythonAgent(
    string name, string httpClientName, string path, IHttpClientFactory httpClients, AssistantModels models, ILogger logger)
    : ISubAgent
{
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

    public string Name => name;

    public abstract Task<SubAgentResult> AskAsync(string question, AgentCaller caller, CancellationToken cancellationToken);

    /// <summary>Sends <paramref name="request"/> as JSON and returns the agent's answer. Neither is ever logged.</summary>
    protected async Task<SubAgentResult> PostAsync<TRequest>(TRequest request, CancellationToken cancellationToken)
    {
        // A new client per question: the factory reuses the connections, and renews them when DNS changes.
        var http = httpClients.CreateClient(httpClientName);
        // Not PostAsJsonAsync: it sends the body in chunks, without a Content-Length, and a Python Function
        // then gets an empty body.
        using var content = new StringContent(JsonSerializer.Serialize(request, Json), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(path, content, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"The Python {name} agent returned {(int)response.StatusCode}.", null, response.StatusCode);

        var body = await ReadAsync(response, cancellationToken);
        return PythonAgentMapper.ToResult(body, ModelId(body.Usage.Model));
    }

    private async Task<AgentAskResponseDto> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        AgentAskResponseDto? body;
        try
        {
            body = await response.Content.ReadFromJsonAsync<AgentAskResponseDto>(Json, cancellationToken);
        }
        catch (JsonException)
        {
            // Without the original error: its message can quote the response, and this one is logged.
            body = null;
        }

        // Negative tokens would give the user budget back, and a blank model would get the default's price.
        if (body is null || string.IsNullOrWhiteSpace(body.Usage.Model) || body.Usage.ModelCalls < 1 ||
            body.Usage.InputTokens < 0 || body.Usage.CachedInputTokens < 0 || body.Usage.OutputTokens < 0)
            throw new InvalidOperationException($"The Python {name} agent returned a 200 without a valid answer.");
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
            "The Python {Agent} agent used the model {Model}, which isn't in Assistant:Models: its cost is recorded as 0", name, model);
        return model;
    }
}

public static class PythonAgentServices
{
    /// <summary>
    /// Registers <see cref="PythonStockAgent"/> as the stock sub-agent, with its HTTP client. With an
    /// audience, every request carries a token of <paramref name="credential"/>, the app's Managed Identity.
    /// </summary>
    public static IServiceCollection AddPythonStockAgent(
        this IServiceCollection services, PythonAgentOptions options, TokenCredential credential) =>
        services.AddPythonAgent<PythonStockAgent>(StockAgent.AgentId, PythonStockAgent.HttpClientName, options, credential);

    /// <summary>The same for <see cref="PythonAccountsAgent"/>, the accounts sub-agent.</summary>
    public static IServiceCollection AddPythonAccountsAgent(
        this IServiceCollection services, PythonAgentOptions options, TokenCredential credential) =>
        services.AddPythonAgent<PythonAccountsAgent>(AccountsAgent.AgentId, PythonAccountsAgent.HttpClientName, options, credential);

    private static IServiceCollection AddPythonAgent<TAgent>(
        this IServiceCollection services, string agentId, string httpClientName, PythonAgentOptions options, TokenCredential credential)
        where TAgent : PythonAgent
    {
        var http = services.AddHttpClient(httpClientName, client =>
        {
            client.BaseAddress = options.Url;
            client.Timeout = PythonAgent.Timeout;
        });
        // A redirect would send the question to an address nobody configured; it's a failure instead.
        http.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        if (options.Audience is { } audience)
            http.AddHttpMessageHandler(() => new BearerTokenHandler(credential, audience));

        return services.AddKeyedSingleton<ISubAgent, TAgent>(agentId);
    }
}
