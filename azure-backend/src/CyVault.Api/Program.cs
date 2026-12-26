using System.ClientModel;
using Azure.AI.OpenAI;
using Azure.Core;
using Azure.Data.Tables;
using Azure.Identity;
using Azure.Monitor.OpenTelemetry.Exporter;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Storage.Blobs;
using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using CyVault.Api.Balance.Data;
using CyVault.Api.Balance.Domain;
using CyVault.Api.Balance.Domain.UseCases;
using CyVault.Api.Card.Data;
using CyVault.Api.Card.Domain;
using CyVault.Api.Card.Domain.UseCases;
using CyVault.Api.Crypto;
using CyVault.Api.Device;
using CyVault.Api.Push;
using CyVault.Api.Session;
using CyVault.Api.Stock.Data;
using CyVault.Api.Stock.Domain;
using CyVault.Api.Stock.Domain.UseCases;
using CyVault.Api.Transfer;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Azure.Functions.Worker.OpenTelemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Identity.Web;
using OpenAI;
using OpenTelemetry;
using OpenTelemetry.Trace;

var builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();

if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING")))
{
    // The Azure SDK only emits its traces when this switch is on. With it, every Blob and Table
    // Storage call shows up as a dependency in Application Insights.
    AppContext.SetSwitch("Azure.Experimental.EnableActivitySource", true);

    builder.Services.AddOpenTelemetry()
        .UseFunctionsWorkerDefaults()
        .WithTracing(tracing => tracing.AddSource("Azure.*"))
        .UseAzureMonitorExporter();
}

// Validates the user's Entra External ID access token (signature, issuer, audience, expiry).
// The functions call it explicitly through CallerAuthentication, because the Functions host
// doesn't run ASP.NET Core's [Authorize] middleware.
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddMicrosoftIdentityWebApi(builder.Configuration.GetSection("AzureAd"));

builder.Services.AddSingleton(_ => CreateAvatarContainer(builder.Configuration.GetSection("AvatarStorage")));
builder.Services.AddSingleton(_ => CreateBalanceTable(builder.Configuration.GetSection("BalanceStorage")));
var models = CreateModelClient(builder.Configuration.GetSection("Assistant"));
builder.Services.AddSingleton(sp => new TextEmbeddings(
    Deployment(builder.Configuration.GetSection("Assistant"), "EmbeddingDeployment") is { } embeddingModel
        ? models?.GetEmbeddingClient(embeddingModel)
        : null,
    sp.GetRequiredService<ILogger<TextEmbeddings>>()));
builder.Services.AddSingleton(sp => new AssistantTools(
    sp.GetRequiredService<AiSearchBalanceIndex>(), sp.GetRequiredService<IBalanceRepository>()));
// The chat models the user may pick, and one client each (same Foundry resource or OpenAI key).
var chatModels = AssistantModels.From(builder.Configuration.GetSection("Assistant"));
builder.Services.AddSingleton(chatModels);
IReadOnlyDictionary<string, OpenAI.Chat.ChatClient> chatClients = models is null
    ? new Dictionary<string, OpenAI.Chat.ChatClient>()
    : chatModels.All.ToDictionary(model => model.Id, model => models.GetChatClient(model.Deployment), StringComparer.OrdinalIgnoreCase);
// The accounts sub-agent: the balance tools for the signed-in user only, its own prompt, on
// AccountsAgent:Model (else the assistant's default). With AccountsAgent:Runtime = python, the Python app
// (src/CyVault.Agents) answers instead.
if (PythonAgentOptions.From(builder.Configuration.GetSection("AccountsAgent")) is { } pythonAccountsAgent)
{
    builder.Services.AddPythonAccountsAgent(pythonAccountsAgent, new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned));
}
else
{
    builder.Services.AddKeyedSingleton<ISubAgent>(AccountsAgent.AgentId, (sp, _) =>
    {
        var accountsModel = AccountsAgent.ResolveModel(chatModels, builder.Configuration["AccountsAgent:Model"]);
        return new AccountsAgent(
            accountsModel is null ? null : chatClients.GetValueOrDefault(accountsModel.Id),
            accountsModel?.Id ?? "",
            sp.GetRequiredService<AssistantTools>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<AccountsAgent>>());
    });
}
// The assistant is the team lead: it runs on the model the user picks and routes to the sub-agents,
// each on its own model. Diagram: docs/azure/assistant-multi-agent.svg.
builder.Services.AddSingleton(sp => new AssistantChat(
    chatClients,
    [sp.GetRequiredKeyedService<ISubAgent>(AccountsAgent.AgentId), sp.GetRequiredKeyedService<ISubAgent>(StockAgent.AgentId)],
    TimeProvider.System,
    sp.GetRequiredService<ILogger<AssistantChat>>()));
builder.Services.AddSingleton(_ => CreateAssistantUsageTable(builder.Configuration.GetSection("AssistantUsageStorage")));
builder.Services.AddSingleton<AssistantUsageLog>();
// Per-user question limits and the daily token budget for POST /me/assistant, in the assistantlimits table.
builder.Services.AddSingleton(_ => CreateAssistantLimitsTable(builder.Configuration.GetSection("AssistantLimitsStorage")));
builder.Services.AddSingleton(AssistantLimitOptions.From(builder.Configuration.GetSection("Assistant:Limits")));
builder.Services.AddSingleton<AssistantLimits>();
builder.Services.AddSingleton(_ => CreateAssistantFeedbackTable(builder.Configuration.GetSection("AssistantFeedbackStorage")));
builder.Services.AddSingleton(_ => CreateAssistantFeedbackContainer(builder.Configuration.GetSection("AssistantFeedbackStorage")));
builder.Services.AddSingleton(sp => new AssistantFeedbackStore(
    sp.GetRequiredService<AssistantUsageTable>(),
    sp.GetRequiredService<AssistantFeedbackTable>(),
    sp.GetRequiredService<AssistantFeedbackContainer>(),
    CreateEnvelopeEncryption(builder.Configuration.GetSection("FeedbackEncryption"), "feedback-key"),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<ILogger<AssistantFeedbackStore>>()));
// The nightly feedback intake: yesterday's shared dislikes, cleaned, to the eval-candidates container.
// Diagram: docs/azure/assistant-feedback-to-evals.svg.
builder.Services.AddSingleton(_ => CreateEvalCandidatesContainer(builder.Configuration.GetSection("EvalCandidatesStorage")));
builder.Services.AddSingleton(FeedbackIntakeOptions.From(builder.Configuration.GetSection("FeedbackIntake")));
builder.Services.AddSingleton<IFeedbackIntakeSource, StorageFeedbackIntakeSource>();
builder.Services.AddSingleton<IEvalCandidateStore, BlobEvalCandidateStore>();
builder.Services.AddSingleton<FeedbackIntake>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => CreateBalanceIndex(
    builder.Configuration.GetSection("Search"),
    sp.GetRequiredService<TextEmbeddings>(),
    sp.GetRequiredService<ILogger<AiSearchBalanceIndex>>()));
// Balances, layer by layer: the use cases see only the interfaces; the data layer implements them.
builder.Services.AddSingleton<IBalanceSearchIndex>(sp => sp.GetRequiredService<AiSearchBalanceIndex>());
builder.Services.AddSingleton<IBalanceRepository, TableBalanceRepository>();
builder.Services.AddSingleton<IBalanceCards, TableBalanceCards>();
builder.Services.AddSingleton<ListBalances>();
builder.Services.AddSingleton<GetBalanceTotals>();
builder.Services.AddSingleton<GetBalance>();
builder.Services.AddSingleton<SaveBalance>();
builder.Services.AddSingleton<DeleteBalance>();
builder.Services.AddSingleton(_ => CreateCardTables(builder.Configuration.GetSection("CardStorage")));
builder.Services.AddSingleton<ICardEncryption>(_ => CreateCardEncryption(builder.Configuration.GetSection("CardEncryption")));
// Cards, layer by layer, as for balances.
builder.Services.AddSingleton<ICardRepository, TableCardRepository>();
builder.Services.AddSingleton<IPhoneLinks, TablePhoneLinks>();
builder.Services.AddSingleton<ListCards>();
builder.Services.AddSingleton<SaveCard>();
builder.Services.AddSingleton<DeleteCard>();
// Nightly stock scoring, layer by layer as for balances: Finnhub data (throttled under its free
// tier's 60 calls a minute), headlines labelled by the assistant's default small model (or
// Stock:LabelModel), scores saved to the stockdaily and stocknews tables.
var finnhubOptions = FinnhubOptions.From(builder.Configuration.GetSection("Stock"));
builder.Services.AddSingleton(finnhubOptions);
builder.Services.AddSingleton(sp => new FinnhubThrottle(finnhubOptions.CallsPerMinute, sp.GetRequiredService<TimeProvider>()));
builder.Services.AddHttpClient<FinnhubClient>(http =>
{
    http.BaseAddress = finnhubOptions.BaseUrl;
    http.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddTransient<IStockDataSource>(sp => sp.GetRequiredService<FinnhubClient>());
builder.Services.AddSingleton(_ => CreateStockTables(builder.Configuration.GetSection("StockStorage")));
builder.Services.AddSingleton<IStockStore, TableStockStore>();
builder.Services.AddSingleton<INewsLabeller>(sp =>
{
    var labelModel = chatModels.Find(builder.Configuration["Stock:LabelModel"]);
    return new ChatNewsLabeller(
        models is null || labelModel is null ? null : models.GetChatClient(labelModel.Deployment),
        labelModel?.Id ?? "",
        sp.GetRequiredService<ILogger<ChatNewsLabeller>>());
});
// The ECB's free daily euro reference rates (no key), saved after the stocks for illustrate_allocation.
builder.Services.AddHttpClient<EcbFxRateClient>(http =>
{
    http.Timeout = TimeSpan.FromSeconds(30);
    http.MaxResponseContentBufferSize = EcbFxRateClient.MaxResponseBytes;
});
builder.Services.AddTransient<IFxRateSource>(sp => sp.GetRequiredService<EcbFxRateClient>());
builder.Services.AddTransient<RunStockScoring>();
// The stock sub-agent: its own prompt and tools over the stock tables, on StockAgent:Model (else the
// assistant's default), with that model's client from the list above. The team lead calls it. With
// StockAgent:Runtime = python, the Python app (src/CyVault.Agents) answers instead.
if (PythonAgentOptions.From(builder.Configuration.GetSection("StockAgent")) is { } pythonStockAgent)
{
    builder.Services.AddPythonStockAgent(pythonStockAgent, new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned));
}
else
{
    builder.Services.AddSingleton(sp => new StockAgentTools(sp.GetRequiredService<IStockStore>(), sp.GetRequiredService<TimeProvider>()));
    builder.Services.AddKeyedSingleton<ISubAgent>(StockAgent.AgentId, (sp, _) =>
    {
        var stockModel = StockAgent.ResolveModel(chatModels, builder.Configuration["StockAgent:Model"]);
        return new StockAgent(
            stockModel is null ? null : chatClients.GetValueOrDefault(stockModel.Id),
            stockModel?.Id ?? "",
            sp.GetRequiredService<StockAgentTools>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<StockAgent>>());
    });
}
builder.Services.AddSingleton(_ => CreateTransferTable(builder.Configuration.GetSection("TransferStorage")));
builder.Services.AddSingleton(_ => CreateDeviceTable(builder.Configuration.GetSection("DeviceStorage")));
builder.Services.AddSingleton(_ => CreateChallengeTable(builder.Configuration.GetSection("ChallengeStorage")));
builder.Services.AddSingleton(_ => CreatePushTokenTable(builder.Configuration.GetSection("PushTokenStorage")));
builder.Services.AddSingleton<TransferSigning>();

builder.Services.AddHttpClient();
builder.Services.AddSingleton(sp =>
{
    var httpClients = sp.GetRequiredService<IHttpClientFactory>();
    var options = CreatePushOptions(builder.Configuration.GetSection("Push"));
    var googleToken = options is null
        ? null
        : new GoogleAccessToken(httpClients, new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned), options);
    return new PushNotifications(
        httpClients, sp.GetRequiredService<PushTokenTable>(), googleToken, options,
        sp.GetRequiredService<ILogger<PushNotifications>>());
});
builder.Services.AddSingleton(sp => new SignInSessions(
    sp.GetRequiredService<IHttpClientFactory>(),
    CreateGraphCredential(builder.Configuration.GetSection("AzureAd"), builder.Configuration.GetSection("Graph"))));

builder.Build().Run();

// Where the assistant's models run. Normally the Foundry resource, reached with the Managed
// Identity in Azure (or `az login` locally); key login is off. While Foundry can't be created
// (Assistant:Provider = "openai"), the OpenAI API instead, with the key the Functions host reads
// from Key Vault. Without an endpoint or key (local runs against Azurite) the assistant has no
// model and balances aren't embedded. The SDK retries busy (429) and failed (5xx) calls itself;
// the timeout stops one slow call from holding the request.
static OpenAIClient? CreateModelClient(IConfigurationSection config)
{
    var timeout = TimeSpan.FromSeconds(30);

    if (string.Equals(config["Provider"], "openai", StringComparison.OrdinalIgnoreCase))
    {
        var key = config["OpenAIApiKey"];
        // An unresolved Key Vault reference (secret not set yet, or no access) stays as its text.
        if (string.IsNullOrEmpty(key) || key.StartsWith("@Microsoft.KeyVault", StringComparison.Ordinal)) return null;
        return new OpenAIClient(new ApiKeyCredential(key), new OpenAIClientOptions { NetworkTimeout = timeout });
    }

    var endpoint = config["Endpoint"];
    if (string.IsNullOrEmpty(endpoint)) return null;

    return new AzureOpenAIClient(
        new Uri(endpoint), new DefaultAzureCredential(), new AzureOpenAIClientOptions { NetworkTimeout = timeout });
}

static string? Deployment(IConfigurationSection config, string key) =>
    string.IsNullOrEmpty(config[key]) ? null : config[key];

// The AI Search service, reached with the Managed Identity in Azure (or `az login` locally); key
// login is off. Without an endpoint (local runs against Azurite) nothing is indexed.
static AiSearchBalanceIndex CreateBalanceIndex(
    IConfigurationSection config, TextEmbeddings embeddings, ILogger<AiSearchBalanceIndex> logger)
{
    var endpoint = config["Endpoint"];
    var indexName = config["IndexName"] ?? "balances";
    var indexes = string.IsNullOrEmpty(endpoint)
        ? null
        : new SearchIndexClient(
            new Uri(endpoint), new DefaultAzureCredential(), new SearchClientOptions { Serializer = AiSearchBalanceIndex.Serializer });
    return new AiSearchBalanceIndex(indexes, indexName, embeddings, logger);
}

// Google only trusts the Function App's Managed Identity, so without a project (local runs) no
// push is sent.
static PushOptions? CreatePushOptions(IConfigurationSection config)
{
    var projectId = config["ProjectId"];
    if (string.IsNullOrEmpty(projectId)) return null;

    string Required(string key) => config[key] ?? throw new InvalidOperationException($"Set Push:{key}.");
    return new PushOptions(
        projectId,
        Required("ProjectNumber"),
        config["PoolId"] ?? "azure",
        config["ProviderId"] ?? "cyvault",
        Required("ServiceAccount"),
        Required("Audience"));
}

// Graph is called as the CyVault API app registration in the External ID tenant.
static TokenCredential CreateGraphCredential(IConfigurationSection azureAd, IConfigurationSection graph)
{
    var tenantId = azureAd["TenantId"] ?? throw new InvalidOperationException("Set AzureAd:TenantId.");
    var clientId = azureAd["ClientId"] ?? throw new InvalidOperationException("Set AzureAd:ClientId.");

    // Local development: a client secret of the app registration, kept in local.settings.json.
    var clientSecret = graph["ClientSecret"];
    if (!string.IsNullOrEmpty(clientSecret))
    {
        return new ClientSecretCredential(tenantId, clientId, clientSecret);
    }

    // In Azure there is no secret: the app registration trusts the Function App's Managed
    // Identity through a federated credential, and the identity's token is the client assertion.
    var managedIdentity = new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned);
    return new ClientAssertionCredential(tenantId, clientId, async cancellationToken =>
        (await managedIdentity.GetTokenAsync(
            new TokenRequestContext(["api://AzureADTokenExchange/.default"]), cancellationToken)).Token);
}

static TableClient CreateBalanceTable(IConfigurationSection config)
{
    var tableName = config["TableName"] ?? "balances";

    // Local development against Azurite. In Azure the Managed Identity is used, and Bicep
    // creates the table.
    var connectionString = config["ConnectionString"];
    if (!string.IsNullOrEmpty(connectionString))
    {
        var local = new TableClient(connectionString, tableName);
        local.CreateIfNotExists();
        return local;
    }

    var serviceUri = config["TableServiceUri"]
        ?? throw new InvalidOperationException("Set BalanceStorage:TableServiceUri or BalanceStorage:ConnectionString.");
    return new TableClient(new Uri(serviceUri), tableName, new DefaultAzureCredential());
}

static CardTables CreateCardTables(IConfigurationSection config)
{
    var cardsTableName = config["CardsTableName"] ?? "cards";
    var phonesTableName = config["PhonesTableName"] ?? "phones";

    // Local development against Azurite. In Azure the Managed Identity is used, and Bicep
    // creates the tables.
    var connectionString = config["ConnectionString"];
    if (!string.IsNullOrEmpty(connectionString))
    {
        var cards = new TableClient(connectionString, cardsTableName);
        var phones = new TableClient(connectionString, phonesTableName);
        cards.CreateIfNotExists();
        phones.CreateIfNotExists();
        return new CardTables(cards, phones);
    }

    var serviceUri = new Uri(config["TableServiceUri"]
        ?? throw new InvalidOperationException("Set CardStorage:TableServiceUri or CardStorage:ConnectionString."));
    var credential = new DefaultAzureCredential();
    return new CardTables(
        new TableClient(serviceUri, cardsTableName, credential),
        new TableClient(serviceUri, phonesTableName, credential));
}

static StockTables CreateStockTables(IConfigurationSection config)
{
    var dailyTableName = config["DailyTableName"] ?? "stockdaily";
    var newsTableName = config["NewsTableName"] ?? "stocknews";

    // Local development against Azurite. In Azure the Managed Identity is used, and Bicep
    // creates the tables.
    var connectionString = config["ConnectionString"];
    if (!string.IsNullOrEmpty(connectionString))
    {
        var daily = new TableClient(connectionString, dailyTableName);
        var news = new TableClient(connectionString, newsTableName);
        daily.CreateIfNotExists();
        news.CreateIfNotExists();
        return new StockTables(daily, news);
    }

    var serviceUri = new Uri(config["TableServiceUri"]
        ?? throw new InvalidOperationException("Set StockStorage:TableServiceUri or StockStorage:ConnectionString."));
    var credential = new DefaultAzureCredential();
    return new StockTables(
        new TableClient(serviceUri, dailyTableName, credential),
        new TableClient(serviceUri, newsTableName, credential));
}

static TransferTable CreateTransferTable(IConfigurationSection config)
{
    var tableName = config["TableName"] ?? "transfers";

    // Local development against Azurite. In Azure the Managed Identity is used, and Bicep
    // creates the table.
    var connectionString = config["ConnectionString"];
    if (!string.IsNullOrEmpty(connectionString))
    {
        var local = new TableClient(connectionString, tableName);
        local.CreateIfNotExists();
        return new TransferTable(local);
    }

    var serviceUri = config["TableServiceUri"]
        ?? throw new InvalidOperationException("Set TransferStorage:TableServiceUri or TransferStorage:ConnectionString.");
    return new TransferTable(new TableClient(new Uri(serviceUri), tableName, new DefaultAzureCredential()));
}

static ChallengeTable CreateChallengeTable(IConfigurationSection config)
{
    var tableName = config["TableName"] ?? "challenges";

    // Local development against Azurite. In Azure the Managed Identity is used, and Bicep
    // creates the table.
    var connectionString = config["ConnectionString"];
    if (!string.IsNullOrEmpty(connectionString))
    {
        var local = new TableClient(connectionString, tableName);
        local.CreateIfNotExists();
        return new ChallengeTable(local);
    }

    var serviceUri = config["TableServiceUri"]
        ?? throw new InvalidOperationException("Set ChallengeStorage:TableServiceUri or ChallengeStorage:ConnectionString.");
    return new ChallengeTable(new TableClient(new Uri(serviceUri), tableName, new DefaultAzureCredential()));
}

static PushTokenTable CreatePushTokenTable(IConfigurationSection config)
{
    var tableName = config["TableName"] ?? "pushtokens";

    // Local development against Azurite. In Azure the Managed Identity is used, and Bicep
    // creates the table.
    var connectionString = config["ConnectionString"];
    if (!string.IsNullOrEmpty(connectionString))
    {
        var local = new TableClient(connectionString, tableName);
        local.CreateIfNotExists();
        return new PushTokenTable(local);
    }

    var serviceUri = config["TableServiceUri"]
        ?? throw new InvalidOperationException("Set PushTokenStorage:TableServiceUri or PushTokenStorage:ConnectionString.");
    return new PushTokenTable(new TableClient(new Uri(serviceUri), tableName, new DefaultAzureCredential()));
}

static DeviceTable CreateDeviceTable(IConfigurationSection config)
{
    var tableName = config["TableName"] ?? "devices";

    // Local development against Azurite. In Azure the Managed Identity is used, and Bicep
    // creates the table.
    var connectionString = config["ConnectionString"];
    if (!string.IsNullOrEmpty(connectionString))
    {
        var local = new TableClient(connectionString, tableName);
        local.CreateIfNotExists();
        return new DeviceTable(local);
    }

    var serviceUri = config["TableServiceUri"]
        ?? throw new InvalidOperationException("Set DeviceStorage:TableServiceUri or DeviceStorage:ConnectionString.");
    return new DeviceTable(new TableClient(new Uri(serviceUri), tableName, new DefaultAzureCredential()));
}

static AssistantUsageTable CreateAssistantUsageTable(IConfigurationSection config)
{
    var tableName = config["TableName"] ?? "assistantusage";

    // Local development against Azurite. In Azure the Managed Identity is used, and Bicep
    // creates the table.
    var connectionString = config["ConnectionString"];
    if (!string.IsNullOrEmpty(connectionString))
    {
        var local = new TableClient(connectionString, tableName);
        local.CreateIfNotExists();
        return new AssistantUsageTable(local);
    }

    var serviceUri = config["TableServiceUri"]
        ?? throw new InvalidOperationException("Set AssistantUsageStorage:TableServiceUri or AssistantUsageStorage:ConnectionString.");
    return new AssistantUsageTable(new TableClient(new Uri(serviceUri), tableName, new DefaultAzureCredential()));
}

static AssistantLimitsTable CreateAssistantLimitsTable(IConfigurationSection config)
{
    var tableName = config["TableName"] ?? "assistantlimits";

    // Local development against Azurite. In Azure the Managed Identity is used, and Bicep
    // creates the table.
    var connectionString = config["ConnectionString"];
    if (!string.IsNullOrEmpty(connectionString))
    {
        var local = new TableClient(connectionString, tableName);
        local.CreateIfNotExists();
        return new AssistantLimitsTable(local);
    }

    var serviceUri = config["TableServiceUri"]
        ?? throw new InvalidOperationException("Set AssistantLimitsStorage:TableServiceUri or AssistantLimitsStorage:ConnectionString.");
    return new AssistantLimitsTable(new TableClient(new Uri(serviceUri), tableName, new DefaultAzureCredential()));
}

static AssistantFeedbackTable CreateAssistantFeedbackTable(IConfigurationSection config)
{
    var tableName = config["TableName"] ?? "assistantfeedback";

    // Local development against Azurite. In Azure the Managed Identity is used, and Bicep
    // creates the table.
    var connectionString = config["ConnectionString"];
    if (!string.IsNullOrEmpty(connectionString))
    {
        var local = new TableClient(connectionString, tableName);
        local.CreateIfNotExists();
        return new AssistantFeedbackTable(local);
    }

    var serviceUri = config["TableServiceUri"]
        ?? throw new InvalidOperationException("Set AssistantFeedbackStorage:TableServiceUri or AssistantFeedbackStorage:ConnectionString.");
    return new AssistantFeedbackTable(new TableClient(new Uri(serviceUri), tableName, new DefaultAzureCredential()));
}

static AssistantFeedbackContainer CreateAssistantFeedbackContainer(IConfigurationSection config)
{
    var containerName = config["ContainerName"] ?? "assistantfeedback";

    // Local development against Azurite. In Azure the Managed Identity is used, and Bicep creates
    // the container and its 90-day delete rule.
    var connectionString = config["ConnectionString"];
    if (!string.IsNullOrEmpty(connectionString))
    {
        var local = new BlobContainerClient(connectionString, containerName);
        local.CreateIfNotExists();
        return new AssistantFeedbackContainer(local);
    }

    var serviceUri = config["BlobServiceUri"]
        ?? throw new InvalidOperationException("Set AssistantFeedbackStorage:BlobServiceUri or AssistantFeedbackStorage:ConnectionString.");
    return new AssistantFeedbackContainer(
        new BlobServiceClient(new Uri(serviceUri), new DefaultAzureCredential()).GetBlobContainerClient(containerName));
}

static EvalCandidatesContainer CreateEvalCandidatesContainer(IConfigurationSection config)
{
    var containerName = config["ContainerName"] ?? "eval-candidates";

    // Local development against Azurite. In Azure the Managed Identity is used, and Bicep creates
    // the container.
    var connectionString = config["ConnectionString"];
    if (!string.IsNullOrEmpty(connectionString))
    {
        var local = new BlobContainerClient(connectionString, containerName);
        local.CreateIfNotExists();
        return new EvalCandidatesContainer(local);
    }

    var serviceUri = config["BlobServiceUri"]
        ?? throw new InvalidOperationException("Set EvalCandidatesStorage:BlobServiceUri or EvalCandidatesStorage:ConnectionString.");
    return new EvalCandidatesContainer(
        new BlobServiceClient(new Uri(serviceUri), new DefaultAzureCredential()).GetBlobContainerClient(containerName));
}

// The Managed Identity in Azure; locally, the developer's `az login`, which Bicep gives the same
// role on the vault. There's no local Key Vault emulator, so local runs use the real vault.
static KeyVaultEnvelopeEncryption CreateEnvelopeEncryption(IConfigurationSection config, string keyName)
{
    var keyId = config["KeyId"] ?? throw new InvalidOperationException($"Set {config.Path}:KeyId to {keyName}'s URI.");
    return new KeyVaultEnvelopeEncryption(new Uri(keyId), new DefaultAzureCredential());
}

// The Managed Identity in Azure; locally, the developer's `az login`, which Bicep gives the same
// role on the vault. There's no local Key Vault emulator, so local runs use the real vault.
static KeyVaultCardEncryption CreateCardEncryption(IConfigurationSection config)
{
    var keyId = config["KeyId"] ?? throw new InvalidOperationException("Set CardEncryption:KeyId to card-key's URI.");
    return new KeyVaultCardEncryption(new Uri(keyId), new DefaultAzureCredential());
}

static BlobContainerClient CreateAvatarContainer(IConfigurationSection config)
{
    var containerName = config["ContainerName"] ?? "avatars";

    // Local development against Azurite. In Azure there is no connection string: the
    // Function App's Managed Identity is used, and Bicep creates the container.
    var connectionString = config["ConnectionString"];
    if (!string.IsNullOrEmpty(connectionString))
    {
        var local = new BlobContainerClient(connectionString, containerName);
        local.CreateIfNotExists();
        return local;
    }

    var serviceUri = config["BlobServiceUri"]
        ?? throw new InvalidOperationException("Set AvatarStorage:BlobServiceUri or AvatarStorage:ConnectionString.");
    return new BlobServiceClient(new Uri(serviceUri), new DefaultAzureCredential())
        .GetBlobContainerClient(containerName);
}
