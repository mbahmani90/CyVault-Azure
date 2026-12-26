using System.Net.Http.Headers;
using Azure.Core;

namespace CyVault.Api.Assistant.Agents;

/// <summary>
/// Adds this app's own Entra token for <paramref name="audience"/> to every request of an HttpClient (like
/// an OkHttp interceptor). The credential caches the token and renews it before it ends.
/// </summary>
public sealed class BearerTokenHandler(TokenCredential credential, string audience) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = await credential.GetTokenAsync(new TokenRequestContext([$"{audience}/.default"]), cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        return await base.SendAsync(request, cancellationToken);
    }
}
