using CyVault.Api.Balance.Data;
using CyVault.Api.Balance.Domain;

namespace CyVault.Api.Tests.Balance.Data;

public sealed class BalanceMapperTests
{
    private static readonly DateTimeOffset March = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly BalanceRecord Transfer = new(
        "user-1", "0001_t1-sent", "", "", 30.50m, "EUR", March, "card-1", BalanceTypes.Transfer, "+351900000000", "t1");

    [Fact]
    public void A_balance_survives_the_round_trip_through_its_row()
    {
        var entity = BalanceEntityMapper.ToEntity(Transfer);

        Assert.Equal("user-1", entity.PartitionKey);
        Assert.Equal("0001_t1-sent", entity.RowKey);
        Assert.Equal("30.50", entity.Amount);
        Assert.Equal(Transfer, BalanceEntityMapper.ToDomain(entity));
    }

    [Theory]
    [InlineData("-7.25", BalanceTypes.Purchase, 7.25)]
    [InlineData("7.25", BalanceTypes.Income, 7.25)]
    public void A_row_from_before_the_type_column_reads_its_type_from_the_sign(string amount, string type, decimal positive)
    {
        var balance = BalanceEntityMapper.ToDomain(new BalanceEntity { Amount = amount, Currency = "EUR" });

        Assert.Equal(type, balance.Type);
        Assert.Equal(positive, balance.Amount);
        Assert.Equal(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), balance.SignedAmount);
    }

    [Fact]
    public void The_row_timestamp_becomes_when_it_was_updated()
    {
        var entity = BalanceEntityMapper.ToEntity(Transfer);
        entity.Timestamp = March.AddHours(1);

        Assert.Equal(March.AddHours(1), BalanceEntityMapper.ToDomain(entity).UpdatedAt);
    }

    [Fact]
    public void A_search_document_is_keyed_by_owner_and_id()
    {
        var vector = new float[] { 0.1f, 0.2f };

        var document = BalanceSearchMapper.ToDocument(Transfer, vector);

        Assert.Equal("user-1_0001_t1-sent", document.Id);
        Assert.Equal("user-1", document.Oid);
        Assert.Equal("0001_t1-sent", document.BalanceId);
        Assert.Equal("30.50", document.Amount);
        Assert.Equal(BalanceTypes.Transfer, document.Type);
        Assert.Equal(March, document.Date);
        Assert.Same(vector, document.Vector);
    }
}
