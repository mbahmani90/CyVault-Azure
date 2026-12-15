using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI.Chat;

namespace CyVault.Api.Evals;

/// <summary>
/// The team lead alone, for the routing set: the real <see cref="AssistantChat"/> on the eval chat model
/// (EVAL_PROMPT_VERSION picks its prompt when it's a lead version) with canned sub-agents (<see cref="CannedSubAgent"/>) that
/// make no model call. The accounts and stock agents are evaluated on their own sets, the whole team
/// on the e2e sets.
/// </summary>
public sealed class RoutingTeam
{
    /// <summary>The oid the lead asks for; the canned sub-agents ignore it.</summary>
    public const string User = "routing-eval-user";

    public required AssistantChat Lead { get; init; }

    /// <summary>The lead's calls to the sub-agents, as asked and answered.</summary>
    public required SubAgentCalls SubAgentCalls { get; init; }

    /// <param name="answers">Per agent name, the answer to give instead of its default.</param>
    public static RoutingTeam Build(
        ChatClient chat, string chatModel, string? promptVersion, TimeProvider clock,
        IReadOnlyDictionary<string, string>? answers = null, TimeSpan? delay = null)
    {
        var subAgentCalls = new SubAgentCalls();
        ISubAgent[] subAgents =
        [
            new RecordingSubAgent(CannedSubAgent.Accounts(answers, delay), subAgentCalls),
            new RecordingSubAgent(CannedSubAgent.Stock(answers, delay), subAgentCalls),
        ];
        // An unknown EVAL_PROMPT_VERSION throws here and fails the case. An accounts or stock version
        // leaves the lead on its own prompt: the sub-agents here are canned.
        var versions = EvalPromptVersions.Resolve(promptVersion);
        var lead = new AssistantChat(
            new Dictionary<string, ChatClient> { [chatModel] = chat }, subAgents, clock, NullLogger<AssistantChat>.Instance, versions.Lead);
        return new RoutingTeam { Lead = lead, SubAgentCalls = subAgentCalls };
    }
}

/// <summary>
/// A sub-agent that answers with a fixed text after a short fixed delay, with no model call. The
/// delay keeps "asked in the same round" meaningful: calls of one round overlap, calls of two
/// rounds don't. Usage and prompt version are "fake-{name}", so a results line can't pass for a real one.
/// </summary>
public sealed class CannedSubAgent(string name, string answer, TimeSpan? delay = null) : ISubAgent
{
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>The accounts agent's default: a short balance answer.</summary>
    public const string DefaultAccountsAnswer =
        "Between 2026-12-01 and 2026-12-14 you spent 312.40 EUR over 9 purchases and received 2,150.00 EUR.";

    /// <summary>The stock agent's default: a short ranking that ends with its not-advice line.</summary>
    public const string DefaultStockAnswer =
        "Top 3 by score: 1. NVDA (NVIDIA), 2. MSFT (Microsoft), 3. JPM (JPMorgan Chase).\n" + StockAgentPrompts.NotAdviceLine;

    public string Name => name;

    public string Answer => answer;

    public string Version => $"fake-{name}";

    public async Task<SubAgentResult> AskAsync(string question, AgentCaller caller, CancellationToken cancellationToken)
    {
        await Task.Delay(delay ?? DefaultDelay, cancellationToken);
        return new SubAgentResult(answer, new AssistantUsage(Version, 0, 0, 0, 0), Version);
    }

    public static CannedSubAgent Accounts(IReadOnlyDictionary<string, string>? answers = null, TimeSpan? delay = null) =>
        For(AccountsAgent.AgentId, DefaultAccountsAnswer, answers, delay);

    public static CannedSubAgent Stock(IReadOnlyDictionary<string, string>? answers = null, TimeSpan? delay = null) =>
        For(StockAgent.AgentId, DefaultStockAnswer, answers, delay);

    private static CannedSubAgent For(
        string name, string defaultAnswer, IReadOnlyDictionary<string, string>? answers, TimeSpan? delay) =>
        new(name, answers is not null && answers.TryGetValue(name, out var given) ? given : defaultAnswer, delay);
}
