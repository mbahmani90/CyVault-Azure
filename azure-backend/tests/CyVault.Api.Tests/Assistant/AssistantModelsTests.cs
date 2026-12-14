using CyVault.Api.Assistant;
using Microsoft.Extensions.Configuration;

namespace CyVault.Api.Tests.Assistant;

public sealed class AssistantModelsTests
{
    private static IConfigurationSection Assistant(Dictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build().GetSection("Assistant");

    private static readonly Dictionary<string, string?> TwoModels = new()
    {
        ["Assistant:DefaultModel"] = "gpt-5.4-mini",
        ["Assistant:Deployment"] = "gpt-5.4-mini",
        ["Assistant:Pricing:Currency"] = "USD",
        ["Assistant:Pricing:InputPerMillion"] = "0.75",
        ["Assistant:Pricing:CachedInputPerMillion"] = "0.075",
        ["Assistant:Pricing:OutputPerMillion"] = "4.50",
        ["Assistant:Models:0:Id"] = "gpt-5.4-mini",
        ["Assistant:Models:0:Label"] = "GPT-5.4 mini",
        ["Assistant:Models:1:Id"] = "gpt-5.4",
        ["Assistant:Models:1:Label"] = "GPT-5.4",
        ["Assistant:Models:1:Deployment"] = "gpt-54-large",
        ["Assistant:Models:1:Pricing:InputPerMillion"] = "2.50",
        ["Assistant:Models:1:Pricing:CachedInputPerMillion"] = "0.25",
        ["Assistant:Models:1:Pricing:OutputPerMillion"] = "15",
    };

    [Fact]
    public void The_list_is_read_in_order_with_labels_deployments_and_prices()
    {
        var models = AssistantModels.From(Assistant(TwoModels));

        Assert.Equal(["gpt-5.4-mini", "gpt-5.4"], models.All.Select(m => m.Id));
        Assert.Equal("gpt-5.4-mini", models.Default!.Id);
        var mini = models.All[0];
        Assert.Equal("GPT-5.4 mini", mini.Label);
        Assert.Equal("gpt-5.4-mini", mini.Deployment); // defaults to the id
        Assert.Equal(new AssistantPricing("USD", 0.75m, 0.075m, 4.50m), mini.Pricing); // the shared prices
        var large = models.All[1];
        Assert.Equal("gpt-54-large", large.Deployment);
        Assert.Equal(new AssistantPricing("USD", 2.50m, 0.25m, 15m), large.Pricing); // its own
    }

    [Fact]
    public void Indexes_sort_as_numbers_not_text()
    {
        var settings = new Dictionary<string, string?>();
        for (var i = 0; i < 12; i++) settings[$"Assistant:Models:{i}:Id"] = $"m{i}";

        var models = AssistantModels.From(Assistant(settings));

        Assert.Equal(Enumerable.Range(0, 12).Select(i => $"m{i}"), models.All.Select(m => m.Id));
        Assert.Equal("m0", models.Default!.Id); // no default set: the first one
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void No_model_named_means_the_default(string? id) =>
        Assert.Equal("gpt-5.4-mini", AssistantModels.From(Assistant(TwoModels)).Find(id)!.Id);

    [Fact]
    public void A_listed_model_is_found_by_id_in_any_case_and_an_unlisted_one_is_not()
    {
        var models = AssistantModels.From(Assistant(TwoModels));

        Assert.Equal("gpt-5.4", models.Find(" GPT-5.4 ")!.Id);
        Assert.Null(models.Find("gpt-4o"));
        Assert.Null(models.Find("gpt-54-large")); // a deployment name isn't an id
    }

    [Fact]
    public void Without_a_list_the_single_deployment_is_the_list_as_before()
    {
        var models = AssistantModels.From(Assistant(new Dictionary<string, string?>
        {
            ["Assistant:Deployment"] = "gpt-5.4-mini",
            ["Assistant:Pricing:InputPerMillion"] = "0.75",
        }));

        var only = Assert.Single(models.All);
        Assert.Equal(new AssistantModel("gpt-5.4-mini", "gpt-5.4-mini", "gpt-5.4-mini", new AssistantPricing("USD", 0.75m, 0, 0)), only);
        Assert.Same(only, models.Default);
    }

    [Fact]
    public void Nothing_set_up_means_no_models_and_no_default()
    {
        var models = AssistantModels.From(Assistant([]));

        Assert.Empty(models.All);
        Assert.Null(models.Default);
        Assert.Null(models.Find(null));
    }

    [Fact]
    public void A_default_off_the_list_a_duplicate_or_a_missing_id_fails_at_start_up()
    {
        Assert.Contains("gpt-4o", Assert.Throws<InvalidOperationException>(() => AssistantModels.From(Assistant(new(TwoModels)
        {
            ["Assistant:DefaultModel"] = "gpt-4o",
        }))).Message);
        Assert.Throws<InvalidOperationException>(() => AssistantModels.From(Assistant(new(TwoModels)
        {
            ["Assistant:Models:1:Id"] = "GPT-5.4-MINI",
        })));
        Assert.Throws<InvalidOperationException>(() => AssistantModels.From(Assistant(new(TwoModels)
        {
            ["Assistant:Models:1:Id"] = "",
        })));
    }

    [Fact]
    public void The_models_response_has_ids_and_labels_only()
    {
        var response = AssistantModelsMapper.ToResponse(AssistantModels.From(Assistant(TwoModels)));

        Assert.Equal("gpt-5.4-mini", response.Default);
        Assert.Equal(
            [new AssistantModelResponse("gpt-5.4-mini", "GPT-5.4 mini"), new AssistantModelResponse("gpt-5.4", "GPT-5.4")],
            response.Models);
    }
}
