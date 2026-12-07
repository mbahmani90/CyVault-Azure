using Azure.Data.Tables;
using CyVault.Api.Balance.Data;
using CyVault.Api.Balance.Domain;

namespace CyVault.Api.Tests.Balance.Data;

/// <summary>
/// Runs against Azurite, the local Table Storage emulator: start it before the tests
/// (`azurite-table`), or point AZURITE_TABLES at another Table endpoint's connection string.
/// Each test gets its own table.
/// </summary>
[Trait("Category", "Azurite")]
public sealed class TableBalanceRepositoryTests : IAsyncLifetime
{
    private const string Oid = "user-1";
    private static readonly DateTimeOffset January = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset March = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset April = new(2026, 4, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly TableClient table = new(
        Environment.GetEnvironmentVariable("AZURITE_TABLES") ?? "UseDevelopmentStorage=true",
        "balances" + Guid.NewGuid().ToString("N")[..12]);

    private readonly TableBalanceRepository repository;

    public TableBalanceRepositoryTests() => repository = new TableBalanceRepository(table);

    public async Task InitializeAsync() => await table.CreateIfNotExistsAsync();

    public async Task DisposeAsync() => await table.DeleteAsync();

    private static BalanceRecord Balance(
        string uniqueId, decimal amount, DateTimeOffset date, string type = BalanceTypes.Purchase, string currency = "EUR") =>
        new(Oid, BalanceKey.For(date, uniqueId), uniqueId, "", amount, currency, date, "card-1", type);

    private async Task<BalanceTotals> Totals() => await repository.GetTotalsAsync(Oid, None);

    [Fact]
    public async Task A_user_with_no_balances_has_no_totals()
    {
        var totals = await Totals();

        Assert.Empty(totals.Amounts);
        Assert.Null(totals.OldestDate);
        Assert.Empty(await repository.ListAllAsync(Oid, None));
    }

    [Fact]
    public async Task A_saved_balance_reads_back_with_when_it_was_written()
    {
        var balance = Balance("a", 12.50m, March);

        await repository.SaveAsync(balance, null, None);
        var stored = await repository.GetAsync(Oid, balance.Id, None);

        Assert.NotNull(stored);
        Assert.Equal(balance with { UpdatedAt = stored.UpdatedAt }, stored);
        Assert.NotNull(stored.UpdatedAt);
    }

    [Fact]
    public async Task Totals_add_up_per_currency_with_the_direction_from_the_type()
    {
        await repository.SaveAsync(Balance("a", 12.50m, March), null, None);
        await repository.SaveAsync(Balance("b", 100, January, BalanceTypes.Income), null, None);
        await repository.SaveAsync(Balance("c", 30, March, BalanceTypes.Transfer), null, None);
        await repository.SaveAsync(Balance("d", 5, March, BalanceTypes.Receive, "USD"), null, None);

        var totals = await Totals();

        Assert.Equal(57.50m, totals.Amounts["EUR"]);
        Assert.Equal(5, totals.Amounts["USD"]);
        Assert.Equal(January, totals.OldestDate);
    }

    [Fact]
    public async Task Saving_the_same_balance_again_changes_nothing()
    {
        var balance = Balance("a", 10, March);

        await repository.SaveAsync(balance, null, None);
        await repository.SaveAsync(balance, null, None);

        Assert.Equal(-10, (await Totals()).Amounts["EUR"]);
        Assert.Single(await repository.ListAllAsync(Oid, None));
    }

    [Fact]
    public async Task Moving_a_balance_replaces_the_old_row_and_its_share_of_the_total()
    {
        var original = Balance("a", 10, January);
        await repository.SaveAsync(original, null, None);
        await repository.SaveAsync(Balance("b", 1, March), null, None);

        var moved = Balance("a", 25, April);
        await repository.SaveAsync(moved, original.Id, None);

        Assert.Null(await repository.GetAsync(Oid, original.Id, None));
        Assert.NotNull(await repository.GetAsync(Oid, moved.Id, None));
        var totals = await Totals();
        Assert.Equal(-26, totals.Amounts["EUR"]);
        // The oldest balance moved later, so the next oldest is found.
        Assert.Equal(March, totals.OldestDate);
    }

    [Fact]
    public async Task A_currency_with_nothing_left_drops_out_of_the_totals()
    {
        var balance = Balance("a", 10, March, currency: "USD");
        await repository.SaveAsync(balance, null, None);

        await repository.DeleteAsync(Oid, balance.Id, None);

        var totals = await Totals();
        Assert.Empty(totals.Amounts);
        Assert.Null(totals.OldestDate);
    }

    [Fact]
    public async Task Deleting_a_balance_that_isnt_there_does_nothing()
    {
        await repository.SaveAsync(Balance("a", 10, March), null, None);

        await repository.DeleteAsync(Oid, BalanceKey.For(March, "missing"), None);

        Assert.Equal(-10, (await Totals()).Amounts["EUR"]);
    }

    [Fact]
    public async Task A_row_from_before_the_type_column_counts_by_its_sign()
    {
        var key = BalanceKey.For(March, "legacy");
        await table.UpsertEntityAsync(new BalanceEntity
        {
            PartitionKey = Oid,
            RowKey = key,
            Name = "Old",
            Amount = "-7.25",
            Currency = "EUR",
            Date = March,
        });
        await repository.SaveAsync(Balance("a", 10, March, BalanceTypes.Income), null, None);

        // The first write counts the rows already stored, legacy one included: 10 - 7.25.
        Assert.Equal(2.75m, (await Totals()).Amounts["EUR"]);

        // Deleting it takes its -7.25 back off.
        await repository.DeleteAsync(Oid, key, None);

        Assert.Equal(10m, (await Totals()).Amounts["EUR"]);
    }

    [Fact]
    public async Task Balances_list_newest_first_a_page_at_a_time_without_the_totals_row()
    {
        await repository.SaveAsync(Balance("old", 1, January), null, None);
        await repository.SaveAsync(Balance("mid", 2, March), null, None);
        await repository.SaveAsync(Balance("new", 3, April), null, None);

        var all = await repository.ListAllAsync(Oid, None);
        var first = await repository.ListPageAsync(Oid, 2, null, None);
        var second = await repository.ListPageAsync(Oid, 2, first.ContinuationToken, None);

        Assert.Equal(["new", "mid", "old"], all.Select(b => b.Name));
        Assert.Equal(["new", "mid"], first.Items.Select(b => b.Name));
        Assert.NotNull(first.ContinuationToken);
        Assert.Equal(["old"], second.Items.Select(b => b.Name));
        Assert.Null(second.ContinuationToken);
    }

    [Fact]
    public async Task One_users_balances_are_invisible_to_another()
    {
        await repository.SaveAsync(Balance("a", 10, March), null, None);

        Assert.Empty(await repository.ListAllAsync("user-2", None));
        Assert.Empty((await repository.GetTotalsAsync("user-2", None)).Amounts);
    }

    [Fact]
    public async Task Concurrent_saves_keep_the_totals_right()
    {
        var balances = Enumerable.Range(0, 10).Select(i => Balance($"p{i}", 1, March.AddMinutes(i))).ToList();

        await Task.WhenAll(balances.Select(b => repository.SaveAsync(b, null, None)));

        Assert.Equal(-10, (await Totals()).Amounts["EUR"]);
    }
}
