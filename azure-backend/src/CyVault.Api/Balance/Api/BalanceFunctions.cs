using System.Globalization;
using System.Text.Json;
using CyVault.Api.Auth;
using CyVault.Api.Balance.Domain;
using CyVault.Api.Balance.Domain.UseCases;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Balance.Api;

/// <summary>
/// The signed-in user's balances, over HTTP: each function checks the token, reads the request,
/// calls a use case and turns its result into a response. Like the avatar routes, no user ID is in
/// any route: the user is always the oid from the validated access token, so a caller can only ever
/// read or change their own balances.
/// </summary>
public sealed class BalanceFunctions(
    ListBalances listBalances,
    GetBalanceTotals getBalanceTotals,
    GetBalance getBalance,
    SaveBalance saveBalance,
    DeleteBalance deleteBalance,
    ILogger<BalanceFunctions> logger)
{
    private const string BodyShape =
        "The body must be JSON: { \"id\", \"name\", \"description\", \"amount\", \"currency\", \"date\", \"cardId\", \"type\" }.";

    /// <summary>
    /// The caller's balances, newest first. With pageSize, one page and the token for the next;
    /// without it, all of them.
    /// </summary>
    [Function("ListBalances")]
    public async Task<IActionResult> List(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "me/balances")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        var caller = await CallerAuthentication.AuthenticateAsync(req.HttpContext, CallerAuthentication.BalanceScope);
        if (caller.Failure is not null) return caller.Failure;

        if (req.Query.TryGetValue("pageSize", out var pageSizeValue))
        {
            if (!int.TryParse(pageSizeValue, CultureInfo.InvariantCulture, out var pageSize)
                || pageSize is < 1 or > IBalanceRepository.MaxPageSize)
                return new BadRequestObjectResult($"pageSize must be 1-{IBalanceRepository.MaxPageSize}.");

            var page = await listBalances.PageAsync(
                caller.ObjectId!, pageSize, req.Query["continuationToken"], cancellationToken);
            return new OkObjectResult(BalanceApiMapper.ToResponse(page));
        }

        var all = await listBalances.AllAsync(caller.ObjectId!, cancellationToken);
        return new OkObjectResult(all.Select(BalanceApiMapper.ToResponse).ToList());
    }

    /// <summary>The caller's totals and oldest balance date, kept up to date by every balance write.</summary>
    [Function("GetBalanceTotals")]
    public async Task<IActionResult> GetTotals(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "me/balance-totals")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        var caller = await CallerAuthentication.AuthenticateAsync(req.HttpContext, CallerAuthentication.BalanceScope);
        if (caller.Failure is not null) return caller.Failure;

        var totals = await getBalanceTotals.RunAsync(caller.ObjectId!, cancellationToken);
        return new OkObjectResult(BalanceApiMapper.ToResponse(totals));
    }

    [Function("GetBalance")]
    public async Task<IActionResult> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "me/balances/{id}")] HttpRequest req,
        string id,
        CancellationToken cancellationToken)
    {
        var caller = await CallerAuthentication.AuthenticateAsync(req.HttpContext, CallerAuthentication.BalanceScope);
        if (caller.Failure is not null) return caller.Failure;
        if (!BalanceKey.IsValid(id)) return InvalidId();

        var balance = await getBalance.RunAsync(caller.ObjectId!, id, cancellationToken);
        return balance is not null ? new OkObjectResult(BalanceApiMapper.ToResponse(balance)) : new NotFoundResult();
    }

    /// <summary>
    /// Creates the balance. The client picks the unique ID once per new balance, so a retry after a
    /// lost response replaces the row it already wrote instead of adding another.
    /// </summary>
    [Function("PostBalance")]
    public async Task<IActionResult> Post(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "me/balances")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        var caller = await CallerAuthentication.AuthenticateAsync(req.HttpContext, CallerAuthentication.BalanceScope);
        if (caller.Failure is not null) return caller.Failure;

        var body = await ReadAsync(req, cancellationToken);
        if (body is null) return new BadRequestObjectResult(BodyShape);

        var result = await saveBalance.CreateAsync(
            caller.ObjectId!, body.Id, BalanceApiMapper.ToInput(body), cancellationToken);
        return ToResponse(result, caller.ObjectId!);
    }

    /// <summary>
    /// Replaces an existing balance. The date is part of the ID, so a new date moves the row and
    /// the response carries its new ID.
    /// </summary>
    [Function("PutBalance")]
    public async Task<IActionResult> Put(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "me/balances/{id}")] HttpRequest req,
        string id,
        CancellationToken cancellationToken)
    {
        var caller = await CallerAuthentication.AuthenticateAsync(req.HttpContext, CallerAuthentication.BalanceScope);
        if (caller.Failure is not null) return caller.Failure;
        if (!BalanceKey.IsValid(id)) return InvalidId();

        var body = await ReadAsync(req, cancellationToken);
        if (body is null) return new BadRequestObjectResult(BodyShape);

        var result = await saveBalance.ReplaceAsync(
            caller.ObjectId!, id, BalanceApiMapper.ToInput(body), cancellationToken);
        return ToResponse(result, caller.ObjectId!);
    }

    [Function("DeleteBalance")]
    public async Task<IActionResult> Delete(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "me/balances/{id}")] HttpRequest req,
        string id,
        CancellationToken cancellationToken)
    {
        var caller = await CallerAuthentication.AuthenticateAsync(req.HttpContext, CallerAuthentication.BalanceScope);
        if (caller.Failure is not null) return caller.Failure;
        if (!BalanceKey.IsValid(id)) return InvalidId();

        await deleteBalance.RunAsync(caller.ObjectId!, id, cancellationToken);
        return new NoContentResult();
    }

    /// <summary>
    /// Deletes the balances in <c>{ "ids": [...] }</c>, up to 99, together with the totals: all of
    /// them or none. IDs that aren't there are skipped, so sending the same request again succeeds.
    /// </summary>
    [Function("DeleteBalances")]
    public async Task<IActionResult> DeleteMany(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "me/balance-deletions")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        var caller = await CallerAuthentication.AuthenticateAsync(req.HttpContext, CallerAuthentication.BalanceScope);
        if (caller.Failure is not null) return caller.Failure;

        DeleteBalancesRequest? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<DeleteBalancesRequest>(
                req.Body, JsonSerializerOptions.Web, cancellationToken);
        }
        catch (JsonException)
        {
            body = null;
        }
        if (body?.Ids is not { Count: > 0 and <= IBalanceRepository.MaxDeletesPerBatch } ids)
            return new BadRequestObjectResult(
                $"The body must be JSON: {{ \"ids\": [...] }} with 1-{IBalanceRepository.MaxDeletesPerBatch} IDs.");
        if (!ids.All(id => id is not null && BalanceKey.IsValid(id))) return InvalidId();

        await deleteBalance.RunManyAsync(caller.ObjectId!, ids, cancellationToken);
        logger.LogInformation("Deleted {Count} balances for {ObjectId}", ids.Count, caller.ObjectId);
        return new NoContentResult();
    }

    // The body, or null when it isn't a JSON object of the right shape.
    private static async Task<BalanceRequest?> ReadAsync(HttpRequest req, CancellationToken cancellationToken)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<BalanceRequest>(
                req.Body, JsonSerializerOptions.Web, cancellationToken);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private IActionResult ToResponse(SaveBalanceResult result, string oid)
    {
        switch (result)
        {
            case SaveBalanceResult.Saved saved:
                logger.LogInformation("Stored balance {Id} for {ObjectId}", saved.Balance.Id, oid);
                return new OkObjectResult(BalanceApiMapper.ToResponse(saved.Balance));
            case SaveBalanceResult.Invalid invalid:
                return new BadRequestObjectResult(invalid.Message);
            case SaveBalanceResult.Conflict conflict:
                return new ConflictObjectResult(conflict.Message);
            case SaveBalanceResult.NotFound:
                return new NotFoundResult();
            default:
                throw new InvalidOperationException($"Unknown result {result.GetType().Name}.");
        }
    }

    private static BadRequestObjectResult InvalidId() =>
        new("The balance ID must be 1-80 letters, digits, '-' or '_'.");
}
