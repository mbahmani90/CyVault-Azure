using Microsoft.Extensions.Logging;

namespace CyVault.Api.Assistant.Agents;

/// <summary>
/// The Python stand-in for <see cref="AccountsAgent"/>. It sends the question and whose balances to read:
/// always <see cref="AgentCaller.Oid"/>, which the team lead sets from the token, never anything the
/// question or a model says. The Python app trusts this id, so it lets only this app call it.
/// </summary>
public sealed class PythonAccountsAgent(
    IHttpClientFactory httpClients, AssistantModels models, ILogger<PythonAccountsAgent> logger)
    : PythonAgent(AccountsAgent.AgentId, HttpClientName, "api/accounts/ask", httpClients, models, logger)
{
    public const string HttpClientName = "python-accounts-agent";

    /// <summary>The answer to <paramref name="question"/> from <paramref name="caller"/>'s balances only.</summary>
    /// <exception cref="InvalidOperationException">The caller has no oid.</exception>
    public override async Task<SubAgentResult> AskAsync(string question, AgentCaller caller, CancellationToken cancellationToken)
    {
        // As in the C# agent: never ask about the balances of nobody.
        if (string.IsNullOrWhiteSpace(caller.Oid))
            throw new InvalidOperationException("The accounts agent needs the signed-in user's oid.");

        return await PostAsync(new AccountsAskRequestDto(question, caller.Oid), cancellationToken);
    }
}
