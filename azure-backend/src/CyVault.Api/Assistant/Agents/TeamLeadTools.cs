using OpenAI.Chat;

namespace CyVault.Api.Assistant.Agents;

/// <summary>
/// The team lead's tools: one per sub-agent, <c>ask_{name}_agent(question)</c>. Their descriptions
/// are the routing contract: they say what each sub-agent covers, and the lead's model picks from
/// them. The only argument is the question; who it's asked for is set in code (<see cref="AgentCaller"/>).
/// </summary>
public static class TeamLeadTools
{
    /// <summary>Longest question the lead may hand a sub-agent.</summary>
    public const int MaxQuestionLength = 2000;

    public static readonly ChatTool AskAccountsAgent = ChatTool.CreateFunctionTool(
        functionName: ToolName(AccountsAgent.AgentId),
        functionDescription:
            "Asks the accounts agent, which reads the signed-in user's own balances: purchases, income, " +
            "transfers and receives, spending or income on a topic or in a period, totals, counts and what " +
            "they have available. Later also their transactions and cards. It can't see anyone else's data " +
            "or change anything. Returns its answer.",
        functionParameters: QuestionParameters);

    public static readonly ChatTool AskStockAgent = ChatTool.CreateFunctionTool(
        functionName: ToolName(StockAgent.AgentId),
        functionDescription:
            "Asks the stock agent, which answers from CyVault's nightly scores of S&P 500 stocks: the " +
            "best-ranked stocks overall or in a sector, one stock's price, P/E, metrics and scores, and one " +
            "stock's recent news. It gives no investment advice. Returns its answer.",
        functionParameters: QuestionParameters);

    /// <summary>lead-v2's stock tool: v1's, plus the allocation illustrations the stock agent makes from stock-v2 on.</summary>
    public static readonly ChatTool AskStockAgentV2 = ChatTool.CreateFunctionTool(
        functionName: ToolName(StockAgent.AgentId),
        functionDescription:
            "Asks the stock agent, which answers from CyVault's nightly scores of S&P 500 stocks: the " +
            "best-ranked stocks overall or in a sector, one stock's price, P/E, metrics and scores, one " +
            "stock's recent news, and an illustration of how an amount of money could be spread over the " +
            "top-ranked stocks by a fixed rule (percent, amount and approximate shares per stock). It gives " +
            "no investment advice. Returns its answer.",
        functionParameters: QuestionParameters);

    /// <summary>lead-v3's stock tool: v2's, with the illustration described in whole shares (shares x price = cost).</summary>
    public static readonly ChatTool AskStockAgentV3 = ChatTool.CreateFunctionTool(
        functionName: ToolName(StockAgent.AgentId),
        functionDescription:
            "Asks the stock agent, which answers from CyVault's nightly scores of S&P 500 stocks: the " +
            "best-ranked stocks overall or in a sector, one stock's price, P/E, metrics and scores, one " +
            "stock's recent news, and an illustration of how an amount of money could be spread over the " +
            "top-ranked stocks by a fixed rule, in whole shares (per stock: shares x USD price = cost in the " +
            "user's currency, plus the total spent and the leftover). It gives no investment advice. Returns its answer.",
        functionParameters: QuestionParameters);

    /// <summary>lead-v1's tools, as released.</summary>
    public static IReadOnlyList<ChatTool> All { get; } = [AskAccountsAgent, AskStockAgent];

    /// <summary>lead-v2's tools: the stock tool also covers allocation illustrations.</summary>
    public static IReadOnlyList<ChatTool> V2 { get; } = [AskAccountsAgent, AskStockAgentV2];

    /// <summary>lead-v3's tools: the stock tool's illustrations are in whole shares.</summary>
    public static IReadOnlyList<ChatTool> V3 { get; } = [AskAccountsAgent, AskStockAgentV3];

    /// <summary>The lead's tool for the sub-agent called <paramref name="agent"/>.</summary>
    public static string ToolName(string agent) => $"ask_{agent}_agent";

    private static BinaryData QuestionParameters => BinaryData.FromString(
        """
        {
          "type": "object",
          "properties": {
            "question": {
              "type": "string",
              "description": "One self-contained question for this agent, in the user's language: it doesn't see the conversation, so include the topic, the period as dates and the company or ticker."
            }
          },
          "required": ["question"],
          "additionalProperties": false
        }
        """);
}
