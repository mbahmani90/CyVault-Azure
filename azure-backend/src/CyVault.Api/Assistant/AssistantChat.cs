using System.ClientModel;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using CyVault.Api.Assistant.Agents;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using OpenAI.Chat;

namespace CyVault.Api.Assistant;

/// <summary>
/// The assistant, as the team lead: asks the chat model the user picked the question, with the
/// conversation so far and one tool per sub-agent (<see cref="TeamLeadTools"/>), through the shared
/// <see cref="AgentLoop{TCaller}"/>. Each tool call hands a self-contained question to a sub-agent
/// (<see cref="AccountsAgent"/>, <see cref="StockAgent"/>) with the signed-in user set in code; the
/// calls of one round run at once. The lead combines their answers. Diagrams:
/// docs/azure/team-lead-loop.svg, docs/azure/assistant-multi-agent.svg.
/// </summary>
public sealed class AssistantChat : AgentLoop<LeadRun>
{
    /// <summary>The lead's own entry in <see cref="AssistantReply.Agents"/>.</summary>
    public const string LeadAgent = "lead";

    /// <summary>What a sub-agent's tool result says when it couldn't answer; the lead explains it.</summary>
    public const string UnavailableError = "That information isn't available right now.";

    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    private readonly IReadOnlyDictionary<string, ChatClient> clients;
    private readonly IReadOnlyDictionary<string, ISubAgent> subAgents;
    private readonly TimeProvider clock;
    private readonly ILogger<AssistantChat> logger;
    private readonly string? promptVersion;

    /// <param name="clients">One client per allowed model, by model id (<see cref="AssistantModel.Id"/>): the lead runs on the one the user picks.</param>
    /// <param name="subAgents">The sub-agents, each on its own configured model; every lead prompt's tools must have one.</param>
    /// <param name="clock">Gives the model today's date; the evals fix it so "this month" never drifts.</param>
    /// <param name="promptVersion">A lead prompt version to use for every model instead of its own (the evals' EVAL_PROMPT_VERSION).</param>
    public AssistantChat(
        IReadOnlyDictionary<string, ChatClient> clients,
        IEnumerable<ISubAgent> subAgents,
        TimeProvider clock,
        ILogger<AssistantChat> logger,
        string? promptVersion = null)
        : base(logger)
    {
        this.clients = new Dictionary<string, ChatClient>(clients, StringComparer.OrdinalIgnoreCase);
        this.subAgents = subAgents.ToDictionary(agent => TeamLeadTools.ToolName(agent.Name), StringComparer.Ordinal);
        this.clock = clock;
        this.logger = logger;
        this.promptVersion = string.IsNullOrWhiteSpace(promptVersion) ? null : promptVersion.Trim();
        // An unknown forced version, or a tool with no sub-agent behind it, throws here, at start-up,
        // not on the first question.
        if (this.promptVersion is not null) AssistantPrompts.Resolve(null, this.promptVersion);
        var unrouted = AssistantPrompts.All.Values.SelectMany(p => p.Tools).Select(t => t.FunctionName)
            .Distinct().Where(tool => !this.subAgents.ContainsKey(tool)).ToList();
        if (unrouted.Count > 0)
            throw new InvalidOperationException($"No sub-agent for the lead's tools: {string.Join(", ", unrouted)}.");
    }

    protected override string AgentName => "TeamLead";

    /// <summary>
    /// The lead prompt <paramref name="model"/> gets: the forced version when one was given, else the
    /// one <see cref="AssistantPrompts"/> picks for the model.
    /// </summary>
    public AssistantPrompt PromptFor(string model) => AssistantPrompts.Resolve(model, promptVersion);

    /// <summary>False where <paramref name="model"/> has no client, as in local runs against Azurite.</summary>
    public bool IsConfigured(string model) => clients.ContainsKey(model);

    /// <summary>
    /// The answer to <paramref name="question"/>, read after the earlier turns in <paramref name="history"/>,
    /// from the lead on <paramref name="model"/> and the sub-agents it asks, every one of them for
    /// <paramref name="oid"/> only. The usage is the total over all their model calls, recorded under
    /// <paramref name="model"/>, with the breakdown per agent; the prompt version is the lead's.
    /// </summary>
    public async Task<AssistantReply> AskAsync(
        string model, string oid, string question, IReadOnlyList<AssistantTurn> history, CancellationToken cancellationToken)
    {
        if (!clients.TryGetValue(model, out var client))
            throw new InvalidOperationException($"No client is configured for the assistant model \"{model}\".");
        var prompt = PromptFor(model);

        var today = clock.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        // Only the lead sees the conversation; each sub-agent gets the question the lead writes it.
        List<ChatMessage> conversation = [];
        foreach (var turn in history)
        {
            conversation.Add(new UserChatMessage(turn.Question!));
            conversation.Add(new AssistantChatMessage(turn.Answer!));
        }
        conversation.Add(new UserChatMessage(question));

        var run = new LeadRun(new AgentCaller(oid));
        var setup = new AgentSetup(
            client, model, prompt.Version, string.Format(CultureInfo.InvariantCulture, prompt.Instructions, today), prompt.Tools);
        var result = await RunLoopAsync(setup, conversation, run, cancellationToken);

        List<AgentUsage> agents = [new(LeadAgent, prompt.Version, result.Usage), .. run.SubAgentUsage()];
        var total = agents.Skip(1).Aggregate(result.Usage, (sum, agent) => sum.Plus(agent.Usage));
        return new AssistantReply(result.Answer, total, prompt.Version, agents);
    }

    /// <summary>
    /// One ask_*_agent call: the sub-agent answers the question from the arguments for the run's caller.
    /// Only "question" is read from the arguments; whose data it is comes from <paramref name="run"/>.
    /// A failed sub-agent is a result the lead can explain, except a busy model (429), which stays the
    /// busy answer, and the caller hanging up.
    /// </summary>
    protected override async Task<string> RunToolAsync(LeadRun run, ChatToolCall call, CancellationToken cancellationToken)
    {
        if (!subAgents.TryGetValue(call.FunctionName, out var agent))
            return JsonSerializer.Serialize(new { error = $"There's no tool called {call.FunctionName}." }, Json);

        string? question;
        try
        {
            using var arguments = JsonDocument.Parse(call.FunctionArguments);
            question = arguments.RootElement.ValueKind == JsonValueKind.Object &&
                       arguments.RootElement.TryGetProperty("question", out var value) &&
                       value.ValueKind == JsonValueKind.String
                ? value.GetString()?.Trim()
                : null;
        }
        catch (JsonException)
        {
            question = null;
        }
        if (string.IsNullOrEmpty(question) || question.Length > TeamLeadTools.MaxQuestionLength)
            return JsonSerializer.Serialize(
                new { error = $"Give one question of 1-{TeamLeadTools.MaxQuestionLength} characters." }, Json);

        try
        {
            var answer = await agent.AskAsync(question, run.Caller, cancellationToken);
            run.Add(new AgentUsage(agent.Name, answer.PromptVersion, answer.Usage));
            return JsonSerializer.Serialize(new { agent = agent.Name, answer = answer.Answer }, Json);
        }
        catch (ClientResultException e) when (e.Status == StatusCodes.Status429TooManyRequests)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            // What it used before failing isn't known here: only answered calls are counted.
            logger.LogError(e, "The {SubAgent} agent couldn't answer", agent.Name);
            return JsonSerializer.Serialize(new { agent = agent.Name, error = UnavailableError }, Json);
        }
    }
}

/// <summary>
/// One question's run of the team lead: the caller every sub-agent answers for (from the token, set
/// in code) and what each answered sub-agent call used. A new one per question, so the lead itself
/// stays stateless; the calls of one round add at the same time.
/// </summary>
public sealed class LeadRun(AgentCaller caller)
{
    private readonly ConcurrentQueue<AgentUsage> usage = new();

    public AgentCaller Caller => caller;

    internal void Add(AgentUsage agentUsage) => usage.Enqueue(agentUsage);

    /// <summary>The usage per sub-agent, each agent once, in the order their first answer came back.</summary>
    internal IReadOnlyList<AgentUsage> SubAgentUsage() =>
        usage.GroupBy(u => u.Agent)
            .Select(g => g.Skip(1).Aggregate(g.First(), (sum, next) => sum with { Usage = sum.Usage.Plus(next.Usage) }))
            .ToList();
}
