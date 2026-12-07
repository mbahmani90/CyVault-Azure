using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace CyVault.Api.Tests.Fakes;

/// <summary>HTTP requests for the function tests, with a fake signed-in user instead of a real Entra token.</summary>
public static class FakeHttp
{
    /// <summary>A request with this body and query, from the user <paramref name="oid"/>, or signed out when it's null.</summary>
    public static HttpRequest Request(string? body, string? oid, string scope, string query = "")
    {
        var user = oid is null
            ? null
            : new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", oid), new Claim("scp", scope)], "Bearer"));
        var services = new ServiceCollection()
            .AddSingleton<IAuthenticationService>(new FakeAuthentication(user))
            .BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.QueryString = new QueryString(query);
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body ?? ""));
        return http.Request;
    }

    /// <summary>Stands in for the JWT bearer handler: the token is either valid for this user or missing.</summary>
    private sealed class FakeAuthentication(ClaimsPrincipal? user) : IAuthenticationService
    {
        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(user is null
                ? AuthenticateResult.NoResult()
                : AuthenticateResult.Success(new AuthenticationTicket(user, scheme ?? "Bearer")));

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
    }
}
