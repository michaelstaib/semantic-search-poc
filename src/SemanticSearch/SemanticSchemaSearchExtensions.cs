using System.ClientModel;
using HotChocolate;
using HotChocolate.Fusion.Configuration;
using HotChocolate.SemanticSearch;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.VectorData;
using OpenAI;

namespace Microsoft.Extensions.DependencyInjection;

public static class SemanticSchemaSearchExtensions
{
    public static IFusionGatewayBuilder AddSemanticSchemaSearch(
        this IFusionGatewayBuilder builder,
        Func<IServiceProvider, IEmbeddingGenerator<string, Embedding<float>>> embeddingFactory,
        Func<IServiceProvider, VectorStore> vectorStoreFactory,
        Action<SemanticSchemaSearchOptions>? configure = null
    )
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(embeddingFactory);
        ArgumentNullException.ThrowIfNull(vectorStoreFactory);

        var services = builder.Services;

        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddSingleton(embeddingFactory);
        services.TryAddSingleton(vectorStoreFactory);
        services.AddSingleton<SemanticSchemaSearchProvider>();
        services.AddSingleton<SemanticSearchWarmupTask>();

        builder.AddWarmupTask(x =>
        {
            return x.GetRootServiceProvider().GetRequiredService<SemanticSearchWarmupTask>();
        });

        builder.ConfigureSchemaServices(
            (sp, services) =>
            {
                services.AddSingleton<ISchemaSearchProvider>(y =>
                    sp.GetRequiredService<SemanticSchemaSearchProvider>()
                );
            }
        );

        return builder;
    }

    public static IFusionGatewayBuilder AddSemanticSchemaSearch(
        this IFusionGatewayBuilder builder,
        string openAiApiKey,
        Func<IServiceProvider, VectorStore> vectorStoreFactory,
        string model = "text-embedding-3-small",
        int dimensions = 1536,
        Action<SemanticSchemaSearchOptions>? configure = null
    )
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(openAiApiKey);
        ArgumentNullException.ThrowIfNull(vectorStoreFactory);

        return builder.AddSemanticSchemaSearch(
            sp =>
            {
                var client = new OpenAIClient(new ApiKeyCredential(openAiApiKey));
                return client.GetEmbeddingClient(model).AsIEmbeddingGenerator(dimensions);
            },
            vectorStoreFactory,
            options =>
            {
                options.Dimensions = dimensions;
                configure?.Invoke(options);
            }
        );
    }
}
