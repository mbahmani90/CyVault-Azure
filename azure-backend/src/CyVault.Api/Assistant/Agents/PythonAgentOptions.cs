using Microsoft.Extensions.Configuration;

namespace CyVault.Api.Assistant.Agents;

/// <summary>
/// Where a Python agent (src/CyVault.Agents) runs, from its section: <c>StockAgent</c> or <c>AccountsAgent</c>.
/// <see cref="From"/> is null when the C# agent answers instead, the default.
/// </summary>
/// <param name="Url">The Python app's address; only the scheme, host and port are kept.</param>
/// <param name="Audience">Who the Managed Identity's token is for; null sends no token, as in local runs.</param>
public sealed record PythonAgentOptions(Uri Url, string? Audience)
{
    public const string CSharp = "csharp";
    public const string Python = "python";

    /// <exception cref="InvalidOperationException">Runtime isn't a known one, or it's python without a usable Url.</exception>
    public static PythonAgentOptions? From(IConfigurationSection config)
    {
        var runtime = config["Runtime"]?.Trim();
        if (string.IsNullOrEmpty(runtime) || Is(runtime, CSharp)) return null;
        if (!Is(runtime, Python))
            throw new InvalidOperationException($"{config.Path}:Runtime \"{runtime}\" must be {CSharp} or {Python}.");

        // Plain http only to this computer: the question and the token never cross a network unencrypted.
        // The value itself isn't in the message: a pasted function URL has its key in it.
        if (!Uri.TryCreate(config["Url"]?.Trim(), UriKind.Absolute, out var url) ||
            !(url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)))
            throw new InvalidOperationException(
                $"Set {config.Path}:Url to the Python app's https address (http only for localhost) when {config.Path}:Runtime is {Python}.");

        var audience = config["Audience"]?.Trim();
        return new PythonAgentOptions(
            new Uri(url.GetLeftPart(UriPartial.Authority)), string.IsNullOrEmpty(audience) ? null : audience);
    }

    private static bool Is(string value, string runtime) => string.Equals(value, runtime, StringComparison.OrdinalIgnoreCase);
}
