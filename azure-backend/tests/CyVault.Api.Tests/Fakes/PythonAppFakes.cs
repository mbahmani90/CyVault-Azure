using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Azure.Core;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Tests.Fakes;

/// <summary>The Python app: answers from a function, and keeps what it was sent (read here, before the client disposes it).</summary>
public sealed class FakePythonApp(FakePythonApp.Respond respond) : HttpMessageHandler
{
    public delegate Task<HttpResponseMessage> Respond(HttpRequestMessage request, CancellationToken cancellationToken);

    /// <summary>Answers every request with <paramref name="body"/>.</summary>
    public static Respond Reply(
        string body, HttpStatusCode status = HttpStatusCode.OK, string contentType = "application/json") =>
        (_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, contentType),
        });

    /// <summary>Never answers: the caller has to give up.</summary>
    public static async Task<HttpResponseMessage> NeverAnswer(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        throw new InvalidOperationException("Not reached.");
    }

    public ConcurrentQueue<(string Line, string Headers, long? ContentLength, string Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // First: reading the body here would give it a length.
        var contentLength = request.Content!.Headers.ContentLength;
        var body = await request.Content!.ReadAsStringAsync(cancellationToken);
        Requests.Enqueue(($"{request.Method} {request.RequestUri}", $"{request.Headers}{request.Content.Headers}", contentLength, body));
        return await respond(request, cancellationToken);
    }
}

/// <summary>The app's Managed Identity: a fixed token, or <see cref="Error"/>.</summary>
public sealed class FakeCredential : TokenCredential
{
    public Exception? Error { get; set; }
    public List<string> Scopes { get; } = [];

    public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken cancellationToken)
    {
        Scopes.AddRange(context.Scopes);
        return Error is null
            ? ValueTask.FromResult(new AccessToken("app-token", DateTimeOffset.MaxValue))
            : ValueTask.FromException<AccessToken>(Error);
    }

    public override AccessToken GetToken(TokenRequestContext context, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}

/// <summary>Every log line of every class, HttpClient's own included, with the exception's full text.</summary>
public sealed class RecordingLogs : ILoggerProvider, ILogger
{
    private readonly ConcurrentQueue<(LogLevel Level, string Text)> lines = [];

    public IEnumerable<string> All => lines.Select(l => l.Text);
    public IEnumerable<string> Errors => lines.Where(l => l.Level >= LogLevel.Error).Select(l => l.Text);

    public ILogger CreateLogger(string categoryName) => this;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Dispose() { }

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        lines.Enqueue((logLevel, $"{formatter(state, exception)} {exception}"));
}
