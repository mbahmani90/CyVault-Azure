using CyVault.Api.Balance.Domain;
using CyVault.Api.Balance.Domain.UseCases;
using CyVault.Api.Tests.Fakes;

namespace CyVault.Api.Tests.Balance.Domain;

public sealed class BalanceDomainTests
{
    private static readonly DateTimeOffset March = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Later_dates_sort_first()
    {
        var older = BalanceKey.For(March, "a");
        var newer = BalanceKey.For(March.AddDays(1), "a");

        Assert.True(string.CompareOrdinal(newer, older) < 0);
    }

    [Fact]
    public void The_unique_id_survives_in_the_key()
    {
        var key = BalanceKey.For(March, "abc_def");

        Assert.Equal(20 + "abc_def".Length, key.Length);
        Assert.Equal("abc_def", BalanceKey.UniqueIdOf(key));
    }

    [Theory]
    [InlineData("abc-DEF_123", true)]
    [InlineData("", false)]
    [InlineData("a/b", false)]
    [InlineData("~totals", false)]
    public void Ids_are_letters_digits_dash_and_underscore(string id, bool valid) =>
        Assert.Equal(valid, BalanceKey.IsValid(id));

    [Fact]
    public void Ids_have_a_maximum_length()
    {
        Assert.True(BalanceKey.IsValid(new string('a', 80)));
        Assert.False(BalanceKey.IsValid(new string('a', 81)));
        Assert.True(BalanceKey.IsValidUniqueId(new string('a', 50)));
        Assert.False(BalanceKey.IsValidUniqueId(new string('a', 51)));
    }

    [Theory]
    [InlineData(BalanceTypes.Purchase, -10)]
    [InlineData(BalanceTypes.Transfer, -10)]
    [InlineData(BalanceTypes.Income, 10)]
    [InlineData(BalanceTypes.Receive, 10)]
    public void Money_going_out_counts_negative(string type, decimal signed) =>
        Assert.Equal(signed, new BalanceRecord("u", "id", "", "", 10, "EUR", March, "c", type).SignedAmount);

    [Fact]
    public async Task Delete_removes_the_balance_and_its_document()
    {
        var repository = new FakeBalanceRepository();
        var index = new FakeBalanceSearchIndex();
        var balance = new BalanceRecord("u", "id", "", "", 10, "EUR", March, "c", BalanceTypes.Income);
        repository.Add(balance);
        await index.SaveAsync(balance, CancellationToken.None);

        await new DeleteBalance(repository, index).RunAsync("u", "id", CancellationToken.None);

        Assert.False(repository.Contains("u", "id"));
        Assert.Empty(index.Documents);
    }
}
