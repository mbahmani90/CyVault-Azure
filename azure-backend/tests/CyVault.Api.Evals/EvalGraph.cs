using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using CyVault.Api.Balance.Data;
using CyVault.Api.Balance.Domain;
using CyVault.Api.Stock.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI.Chat;

namespace CyVault.Api.Evals;

/// <summary>
/// The assistant as the app runs it: the team lead (<see cref="AssistantChat"/>) with the accounts and
/// stock sub-agents over the seeded data, every layer recorded. The lead and both sub-agents run on
/// the eval chat model; EVAL_PROMPT_VERSION picks the prompt of the agent it belongs to (lead-*,
/// accounts-*, stock-*: <see cref="EvalPromptVersions"/>), and the others use their current prompts.
/// </summary>
public sealed class EvalGraph
{
    public required AssistantChat Lead { get; init; }

    /// <summary>The accounts agent's balance tool calls (search_balances, sum_balances).</summary>
    public required RecordingToolRunner BalanceTools { get; init; }

    /// <summary>The stock agent's tool calls (get_top_stocks, get_stock, get_stock_news).</summary>
    public required RecordingStockToolRunner StockTools { get; init; }

    /// <summary>The lead's calls to the sub-agents, as asked and answered.</summary>
    public required SubAgentCalls SubAgentCalls { get; init; }

    public static EvalGraph Build(
        ChatClient chat, string chatModel, string? promptVersion, TimeProvider clock,
        ISemanticBalanceSearch search, IBalanceRepository balances, IStockStore stocks)
    {
        // An unknown version throws here and fails the case.
        var versions = EvalPromptVersions.Resolve(promptVersion);
        var balanceTools = new RecordingToolRunner(new AssistantTools(search, balances));
        var stockTools = new RecordingStockToolRunner(new StockAgentTools(stocks, clock));
        var subAgentCalls = new SubAgentCalls();
        ISubAgent[] subAgents =
        [
            new RecordingSubAgent(
                new AccountsAgent(chat, chatModel, balanceTools, clock, NullLogger<AccountsAgent>.Instance, versions.Accounts), subAgentCalls),
            new RecordingSubAgent(
                new StockAgent(chat, chatModel, stockTools, clock, NullLogger<StockAgent>.Instance, versions.Stock), subAgentCalls),
        ];
        // The prompt the app would use for this model, unless EVAL_PROMPT_VERSION names a lead version.
        var lead = new AssistantChat(
            new Dictionary<string, ChatClient> { [chatModel] = chat }, subAgents, clock, NullLogger<AssistantChat>.Instance, versions.Lead);
        return new EvalGraph { Lead = lead, BalanceTools = balanceTools, StockTools = stockTools, SubAgentCalls = subAgentCalls };
    }
}

/// <summary>
/// One call from the lead to a sub-agent: the question it wrote, the answer (or the error), and when
/// it started and ended. Calls of one round run at the same time, so their times overlap.
/// </summary>
public sealed record SubAgentCallRecord(
    string Agent, string Question, string? Answer, string? Error, DateTimeOffset Started, DateTimeOffset Ended)
{
    public bool Overlaps(SubAgentCallRecord other) => Started < other.Ended && other.Started < Ended;
}

/// <summary>Every sub-agent call of one question; the calls of one round add at once, so adding is locked.</summary>
public sealed class SubAgentCalls
{
    private readonly List<SubAgentCallRecord> calls = [];
    private readonly Lock gate = new();

    public IReadOnlyList<SubAgentCallRecord> All
    {
        get
        {
            lock (gate) return calls.ToList();
        }
    }

    public void Add(SubAgentCallRecord call)
    {
        lock (gate) calls.Add(call);
    }
}

/// <summary>Runs the real sub-agent and keeps what the lead asked it and what came back.</summary>
public sealed class RecordingSubAgent(ISubAgent inner, SubAgentCalls calls) : ISubAgent
{
    public string Name => inner.Name;

    public async Task<SubAgentResult> AskAsync(string question, AgentCaller caller, CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        try
        {
            var result = await inner.AskAsync(question, caller, cancellationToken);
            calls.Add(new SubAgentCallRecord(Name, question, result.Answer, null, started, DateTimeOffset.UtcNow));
            return result;
        }
        catch (Exception e)
        {
            calls.Add(new SubAgentCallRecord(Name, question, null, $"{e.GetType().Name}: {e.Message}", started, DateTimeOffset.UtcNow));
            throw;
        }
    }
}
