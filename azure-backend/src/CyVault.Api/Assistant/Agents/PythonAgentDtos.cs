namespace CyVault.Api.Assistant.Agents;

/// <summary>
/// The JSON of the Python app's POST /api/stock/ask (stock/api/schemas.py there). Both sides are tested
/// against the same sample, src/CyVault.Agents/tests/stock_ask_contract.json.
/// </summary>
public sealed record StockAskRequestDto(string Question);

/// <summary>
/// The JSON of the Python app's POST /api/accounts/ask (accounts/api/schemas.py there). Both sides are
/// tested against the same sample, src/CyVault.Agents/tests/accounts_ask_contract.json.
/// </summary>
/// <param name="UserId">Whose balances: the signed-in user's oid, from the token.</param>
public sealed record AccountsAskRequestDto(string Question, string UserId);

/// <summary>The body of a 200 of either endpoint: the answer and what it took. Every field is required.</summary>
public sealed record AgentAskResponseDto(string Answer, string PromptVersion, AgentAskUsageDto Usage);

/// <summary>The tokens over all the agent's model calls. Cached input tokens are part of the input tokens.</summary>
public sealed record AgentAskUsageDto(string Model, int ModelCalls, int InputTokens, int CachedInputTokens, int OutputTokens);
