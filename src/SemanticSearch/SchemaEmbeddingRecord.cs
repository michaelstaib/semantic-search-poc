using Microsoft.Extensions.VectorData;

namespace HotChocolate.SemanticSearch;

public sealed class SchemaEmbeddingRecord
{
    [VectorStoreKey]
    public required string Id { get; init; }

    [VectorStoreData(IsIndexed = true)]
    public required string Fingerprint { get; init; }

    [VectorStoreData]
    public required string Kind { get; init; }

    [VectorStoreData]
    public required string Coordinate { get; init; }

    [VectorStoreData]
    public required string Text { get; init; }

    [VectorStoreData]
    public required string TextHash { get; init; }

    [VectorStoreVector(1536)]
    public required ReadOnlyMemory<float> Embedding { get; init; }
}
