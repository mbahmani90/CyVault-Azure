using CyVault.Api.Card.Domain;

namespace CyVault.Api.Tests.Card.Domain;

public sealed class CardRulesTests
{
    [Theory]
    [InlineData("4111111111111111", "Visa")]
    [InlineData("5105105105105100", "Mastercard")]
    [InlineData("2221000000000009", "Mastercard")]
    [InlineData("2720999999999996", "Mastercard")]
    [InlineData("5018000000000009", "Maestro")]
    [InlineData("6759000000000005", "Maestro")]
    [InlineData("6011000000000004", "Other")]
    public void The_brand_comes_from_the_first_digits(string number, string brand) =>
        Assert.Equal(brand, CardRules.BrandOf(number));

    [Theory]
    [InlineData("4111 1111 1111 1111", true)]
    [InlineData("4111-1111-1111-1111", true)]
    [InlineData("4111111111111111111", true)]
    [InlineData("411111111111111", false)]
    [InlineData("41111111111111111111", false)]
    [InlineData("4111x11111111111", false)]
    [InlineData(null, false)]
    public void A_card_number_is_16_to_19_digits_ignoring_spaces_and_dashes(string? number, bool valid) =>
        Assert.Equal(valid, CardRules.IsValidCardNumber(CardRules.Digits(number)));

    [Theory]
    [InlineData("912345678", "+351912345678")]
    [InlineData("912 345 678", "+351912345678")]
    [InlineData("+351912345678", "+351912345678")]
    [InlineData("00351912345678", "+351912345678")]
    [InlineData("+14155550123", "+14155550123")]
    [InlineData("212345678", null)]
    [InlineData("+0123456789", null)]
    [InlineData("12345", null)]
    [InlineData(null, null)]
    public void Phone_numbers_become_E164(string? value, string? normalized) =>
        Assert.Equal(normalized, CardRules.NormalizePhoneNumber(value));

    [Theory]
    [InlineData("card-1_A", true)]
    [InlineData("", false)]
    [InlineData("a/b", false)]
    [InlineData("a b", false)]
    public void Card_ids_are_letters_digits_dash_and_underscore(string id, bool valid) =>
        Assert.Equal(valid, CardRules.IsValidId(id));

    [Fact]
    public void Card_ids_have_a_maximum_length()
    {
        Assert.True(CardRules.IsValidId(new string('a', 64)));
        Assert.False(CardRules.IsValidId(new string('a', 65)));
    }
}
