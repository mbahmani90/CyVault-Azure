using CyVault.Api.Balance.Domain;
using CyVault.Api.Balance.Domain.UseCases;
using CyVault.Api.Tests.Fakes;

namespace CyVault.Api.Tests.Balance.Domain;

public sealed class SaveBalanceTests
{
    private const string Oid = "user-1";
    private const string Card = "card-1";
    private static readonly DateTimeOffset March = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset April = new(2026, 4, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeBalanceRepository repository = new();
    private readonly FakeBalanceSearchIndex index = new();
    private readonly SaveBalance saveBalance;

    public SaveBalanceTests() =>
        saveBalance = new SaveBalance(repository, index, new FakeBalanceCards((Oid, Card)));

    private static BalanceInput Input(
        decimal? amount = 12.50m,
        string? type = BalanceTypes.Purchase,
        DateTimeOffset? date = null,
        string? name = "Banana",
        string? description = " yellow fruit ",
        string? currency = "eur",
        string? cardId = Card) =>
        new(name, description, amount, currency, date, cardId, type);

    private Task<SaveBalanceResult> Create(BalanceInput input, string? uniqueId = "b1") =>
        saveBalance.CreateAsync(Oid, uniqueId, input, CancellationToken.None);

    private Task<SaveBalanceResult> Replace(string id, BalanceInput input) =>
        saveBalance.ReplaceAsync(Oid, id, input, CancellationToken.None);

    private static BalanceRecord Saved(SaveBalanceResult result) =>
        Assert.IsType<SaveBalanceResult.Saved>(result).Balance;

    private static string Invalid(SaveBalanceResult result) =>
        Assert.IsType<SaveBalanceResult.Invalid>(result).Message;

    [Fact]
    public async Task Create_stores_a_cleaned_up_balance_and_indexes_it()
    {
        var balance = Saved(await Create(Input(date: March)));

        Assert.Equal(BalanceKey.For(March, "b1"), balance.Id);
        Assert.Equal("Banana", balance.Name);
        Assert.Equal("yellow fruit", balance.Description);
        Assert.Equal(12.50m, balance.Amount);
        Assert.Equal("EUR", balance.Currency);
        Assert.Equal(BalanceTypes.Purchase, balance.Type);
        Assert.NotNull(balance.UpdatedAt);
        Assert.True(index.Documents.ContainsKey((Oid, balance.Id)));
    }

    [Theory]
    [InlineData(-5, BalanceTypes.Purchase, 5)]
    [InlineData(5, BalanceTypes.Income, 5)]
    public async Task Input_without_a_type_takes_it_from_the_sign(decimal amount, string type, decimal stored)
    {
        var balance = Saved(await Create(Input(amount: amount, type: null, date: March)));

        Assert.Equal(type, balance.Type);
        Assert.Equal(stored, balance.Amount);
    }

    [Theory]
    [InlineData(null, "name is required and must be at most 100 characters.")]
    [InlineData("   ", "name is required and must be at most 100 characters.")]
    public async Task Name_is_required(string? name, string message) =>
        Assert.Equal(message, Invalid(await Create(Input(name: name, date: March))));

    [Fact]
    public async Task Name_and_description_have_a_maximum_length()
    {
        Assert.StartsWith("name", Invalid(await Create(Input(name: new string('a', 101), date: March))));
        Assert.StartsWith("description", Invalid(await Create(Input(description: new string('a', 501), date: March))));
    }

    [Fact]
    public async Task Amount_rules_depend_on_the_type()
    {
        Assert.Equal("amount is required.", Invalid(await Create(Input(amount: null, date: March))));
        Assert.Equal("amount can't be zero.", Invalid(await Create(Input(amount: 0, type: null, date: March))));
        Assert.Equal(
            "amount must be above zero: the type gives the direction.",
            Invalid(await Create(Input(amount: -1, date: March))));
    }

    [Theory]
    [InlineData(BalanceTypes.Transfer)]
    [InlineData(BalanceTypes.Receive)]
    [InlineData("Gift")]
    public async Task Only_purchases_and_income_can_be_added(string type) =>
        Assert.StartsWith("type must be Purchase or Income", Invalid(await Create(Input(type: type, date: March))));

    [Theory]
    [InlineData(null)]
    [InlineData("EURO")]
    [InlineData("E1R")]
    public async Task Currency_must_be_three_letters(string? currency) =>
        Assert.StartsWith("currency", Invalid(await Create(Input(currency: currency, date: March))));

    [Fact]
    public async Task The_card_must_be_one_of_the_users_own()
    {
        Assert.Equal("cardId is required.", Invalid(await Create(Input(cardId: null, date: March))));
        Assert.Equal(
            "cardId must be one of your cards.",
            Invalid(await Create(Input(cardId: "someone-elses", date: March))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("has/slash")]
    public async Task Create_needs_a_safe_unique_id(string? uniqueId) =>
        Assert.Equal("id must be 1-50 letters, digits, '-' or '_'.", Invalid(await Create(Input(date: March), uniqueId)));

    [Fact]
    public async Task Create_needs_a_date() =>
        Assert.Equal("date is required.", Invalid(await Create(Input())));

    [Fact]
    public async Task Creating_again_with_the_same_id_and_date_replaces_the_balance()
    {
        await Create(Input(amount: 10, date: March));
        var balance = Saved(await Create(Input(amount: 20, date: March)));

        Assert.Equal(20, balance.Amount);
        Assert.Single(await repository.ListAllAsync(Oid, CancellationToken.None));
    }

    [Fact]
    public async Task Create_over_a_transfer_is_a_conflict()
    {
        var transfer = TransferRow("t1-sent");
        repository.Add(transfer);

        Assert.IsType<SaveBalanceResult.Conflict>(await Create(Input(date: March), "t1-sent"));
        Assert.Equal(transfer.Amount, (await repository.GetAsync(Oid, transfer.Id, CancellationToken.None))!.Amount);
    }

    [Fact]
    public async Task Replace_of_a_missing_balance_is_not_found() =>
        Assert.IsType<SaveBalanceResult.NotFound>(await Replace(BalanceKey.For(March, "nope"), Input()));

    [Fact]
    public async Task Replace_of_a_transfer_is_a_conflict()
    {
        var transfer = TransferRow("t1-sent");
        repository.Add(transfer);

        var result = await Replace(transfer.Id, Input());

        Assert.Equal("A transfer or receive can't be edited.", Assert.IsType<SaveBalanceResult.Conflict>(result).Message);
    }

    [Fact]
    public async Task Replace_without_a_date_keeps_the_balances_date()
    {
        var created = Saved(await Create(Input(date: March)));

        var replaced = Saved(await Replace(created.Id, Input(amount: 99)));

        Assert.Equal(created.Id, replaced.Id);
        Assert.Equal(March, replaced.Date);
        Assert.Equal(99, replaced.Amount);
    }

    [Fact]
    public async Task Replace_of_an_old_balance_without_a_date_keeps_when_it_was_written()
    {
        var written = DateTimeOffset.UtcNow;
        repository.Add(new BalanceRecord(Oid, "0001_old", "Old", "", 5, "EUR", null, Card, BalanceTypes.Income));

        var replaced = Saved(await Replace("0001_old", Input()));

        Assert.True(replaced.Date >= written.AddSeconds(-1));
        Assert.Equal(BalanceKey.For(replaced.Date!.Value, "old"), replaced.Id);
    }

    [Fact]
    public async Task Replace_with_a_new_date_moves_the_balance_and_its_document()
    {
        var created = Saved(await Create(Input(date: March)));

        var moved = Saved(await Replace(created.Id, Input(date: April)));

        Assert.Equal(BalanceKey.For(April, "b1"), moved.Id);
        Assert.False(repository.Contains(Oid, created.Id));
        Assert.False(index.Documents.ContainsKey((Oid, created.Id)));
        Assert.True(index.Documents.ContainsKey((Oid, moved.Id)));
    }

    [Fact]
    public async Task Replace_reads_the_stored_balance_once_before_saving()
    {
        var created = Saved(await Create(Input(date: March)));
        var readsBefore = repository.Reads;

        await Replace(created.Id, Input(amount: 1));

        // One read for the rules, one to read the saved balance back.
        Assert.Equal(readsBefore + 2, repository.Reads);
    }

    [Fact]
    public async Task Write_stores_and_indexes_without_checking_rules()
    {
        var transfer = TransferRow("t2-received") with { Type = BalanceTypes.Receive };

        await saveBalance.WriteAsync(transfer, replacesId: null, CancellationToken.None);

        Assert.True(repository.Contains(Oid, transfer.Id));
        Assert.True(index.Documents.ContainsKey((Oid, transfer.Id)));
    }

    private static BalanceRecord TransferRow(string uniqueId) => new(
        Oid, BalanceKey.For(March, uniqueId), "", "", 30, "EUR", March, Card, BalanceTypes.Transfer, "+351900000000", "t1");
}
