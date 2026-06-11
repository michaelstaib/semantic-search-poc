var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHeaderPropagation(options =>
{
    options.Headers.Add("Authorization");
});

builder.Services
    .AddHttpClient("fusion", client => client.DefaultRequestHeaders.UserAgent.ParseAdd("fusion-gateway"))
    .AddHeaderPropagation();

var fusionBuilder = builder
    .AddGraphQLGateway()
    .AddFileSystemConfiguration("./gateway.far")
    .ModifyOptions(o => o.EnableSemanticIntrospection = true)
    .ModifyRequestOptions(o =>
    {
        o.AllowOperationPlanRequests = true;
        o.CollectOperationPlanTelemetry = true;
    })
    .ModifyServerOptions(o =>o.Tool.ServeMode = ChilliCream.Nitro.App.ServeMode.Embedded);

var openAiKey = builder.Configuration["OpenAI:ApiKey"]
    ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");

if (openAiKey is not null)
{
    fusionBuilder
        .AddSemanticSchemaSearch(
            openAiKey,
            _ => new HotChocolate.SemanticSearch.InMemory.InMemoryVectorStore(),
            model: "text-embedding-3-small",
            dimensions: 1536);
}

var app = builder.Build();

app.UseHeaderPropagation();

app.MapGraphQL();

app.Run();
