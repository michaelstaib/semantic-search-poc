using System.Collections.Frozen;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.VectorData;

namespace HotChocolate.SemanticSearch;

internal sealed class SemanticSchemaSearchProvider(
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    VectorStore vectorStore,
    IOptionsMonitor<SemanticSchemaSearchOptions> optionsMonitor
) : ISchemaSearchProvider
{
    private const int MaxPaths = 5;

    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator =
        embeddingGenerator ?? throw new ArgumentNullException(nameof(embeddingGenerator));
    private readonly VectorStore _vectorStore =
        vectorStore ?? throw new ArgumentNullException(nameof(vectorStore));
    private readonly IOptionsMonitor<SemanticSchemaSearchOptions> _optionsMonitor =
        optionsMonitor ?? throw new ArgumentNullException(nameof(optionsMonitor));
    private volatile SchemaIndexSnapshot? _snapshot;

    internal async Task EnsureIndexAsync(ISchemaDefinition schema, CancellationToken ct)
    {
        var options = _optionsMonitor.CurrentValue;
        var fingerprint = SchemaFingerprinter.ComputeFingerprint(schema);
        var indexResult = SchemaIndexer.Index(schema);

        var dims = options.Dimensions;
        var collectionName = $"hc_embeddings__{dims}";

        var definition = new VectorStoreCollectionDefinition
        {
            Properties =
            [
                new VectorStoreKeyProperty("Id", typeof(string)),
                new VectorStoreDataProperty("Fingerprint", typeof(string)) { IsIndexed = true },
                new VectorStoreDataProperty("Kind", typeof(string)),
                new VectorStoreDataProperty("Coordinate", typeof(string)),
                new VectorStoreDataProperty("Text", typeof(string)),
                new VectorStoreDataProperty("TextHash", typeof(string)),
                new VectorStoreVectorProperty("Embedding", typeof(ReadOnlyMemory<float>), dims),
            ],
        };

        var collection = _vectorStore.GetCollection<string, SchemaEmbeddingRecord>(
            collectionName,
            definition
        );
        await collection.EnsureCollectionExistsAsync(ct).ConfigureAwait(false);

        await UpsertChunksAsync(
                collection,
                indexResult.Documents,
                fingerprint,
                options,
                ct
            )
            .ConfigureAwait(false);

        var rootTypeNames = new HashSet<string>(StringComparer.Ordinal) { schema.QueryType.Name };
        if (schema.MutationType is not null)
        {
            rootTypeNames.Add(schema.MutationType.Name);
        }
        if (schema.SubscriptionType is not null)
        {
            rootTypeNames.Add(schema.SubscriptionType.Name);
        }

        var frozenOptions = new SemanticSchemaSearchOptions
        {
            WarmupFailureMode = options.WarmupFailureMode,
            WarmupTimeout = options.WarmupTimeout,
            MaxQueryLength = options.MaxQueryLength,
            ScoreNormalization = options.ScoreNormalization,
            BatchSize = options.BatchSize,
            MaxConcurrency = options.MaxConcurrency,
            Dimensions = options.Dimensions,
        };

        var newSnapshot = new SchemaIndexSnapshot(
            fingerprint,
            indexResult.ReverseMap.ToFrozenDictionary(
                kvp => kvp.Key,
                kvp => kvp.Value.ToArray(),
                StringComparer.Ordinal
            ),
            rootTypeNames.ToFrozenSet(StringComparer.Ordinal),
            collection,
            frozenOptions
        );

        var old = Interlocked.Exchange(ref _snapshot, newSnapshot);
        if (old is not null)
        {
            _ = DisposeAfterGraceAsync(old, TimeSpan.FromSeconds(30));
        }
    }

    private async Task UpsertChunksAsync(
        VectorStoreCollection<string, SchemaEmbeddingRecord> collection,
        IReadOnlyList<IndexDocument> documents,
        string fingerprint,
        SemanticSchemaSearchOptions options,
        CancellationToken ct
    )
    {
        var chunks = documents
            .Select(d =>
                new ChunkWork(
                    Id: BuildChunkId(d),
                    Document: d,
                    TextHash: SchemaIndexer.ComputeTextHash(d.Text)
                )
            )
            .ToList();

        var existingRecords = new Dictionary<string, SchemaEmbeddingRecord>(StringComparer.Ordinal);
        var ids = chunks.Select(c => c.Id).ToArray();
        await foreach (
            var existing in collection.GetAsync(ids, cancellationToken: ct).ConfigureAwait(false)
        )
        {
            existingRecords[existing.Id] = existing;
        }

        var toReuse = new List<SchemaEmbeddingRecord>();
        var toEmbed = new List<ChunkWork>();
        foreach (var chunk in chunks)
        {
            if (existingRecords.TryGetValue(chunk.Id, out var existing)
                && string.Equals(existing.TextHash, chunk.TextHash, StringComparison.Ordinal))
            {
                toReuse.Add(new SchemaEmbeddingRecord
                {
                    Id = existing.Id,
                    Fingerprint = fingerprint,
                    Kind = existing.Kind,
                    Coordinate = existing.Coordinate,
                    Text = existing.Text,
                    TextHash = existing.TextHash,
                    Embedding = existing.Embedding,
                });
            }
            else
            {
                toEmbed.Add(chunk);
            }
        }

        if (toReuse.Count > 0)
        {
            await collection.UpsertAsync(toReuse, ct).ConfigureAwait(false);
        }

        if (toEmbed.Count > 0)
        {
            var semaphore = new SemaphoreSlim(options.MaxConcurrency);
            var tasks = new List<Task>();

            foreach (var batch in Chunk(toEmbed, options.BatchSize))
            {
                await semaphore.WaitAsync(ct).ConfigureAwait(false);

                tasks.Add(
                    Task.Run(
                        async () =>
                        {
                            try
                            {
                                var texts = batch.Select(c => c.Document.Text).ToList();
                                var embeddings = await _embeddingGenerator
                                    .GenerateAsync(texts, cancellationToken: ct)
                                    .ConfigureAwait(false);

                                var records = batch
                                    .Zip(
                                        embeddings,
                                        (chunk, emb) =>
                                            new SchemaEmbeddingRecord
                                            {
                                                Id = chunk.Id,
                                                Fingerprint = fingerprint,
                                                Kind = chunk.Document.Kind.ToString(),
                                                Coordinate = chunk.Document.Coordinate.ToString(),
                                                Text = chunk.Document.Text,
                                                TextHash = chunk.TextHash,
                                                Embedding = emb.Vector,
                                            }
                                    )
                                    .ToList();

                                await collection.UpsertAsync(records, ct).ConfigureAwait(false);
                            }
                            finally
                            {
                                semaphore.Release();
                            }
                        },
                        ct
                    )
                );
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        var liveIds = new HashSet<string>(chunks.Select(c => c.Id), StringComparer.Ordinal);
        var orphaned = new List<string>();
        await foreach (
            var record in collection
                .GetAsync(r => r.Fingerprint != fingerprint, int.MaxValue, cancellationToken: ct)
                .ConfigureAwait(false)
        )
        {
            if (!liveIds.Contains(record.Id))
            {
                orphaned.Add(record.Id);
            }
        }

        if (orphaned.Count > 0)
        {
            await collection.DeleteAsync(orphaned, ct).ConfigureAwait(false);
        }
    }

    public async ValueTask<IReadOnlyList<SchemaSearchResult>> SearchAsync(
        string query,
        int first,
        string? after,
        float? minScore,
        CancellationToken ct = default
    )
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(first);

        var snapshot =
            _snapshot
            ?? throw new InvalidOperationException(
                "Semantic search provider has not been initialized."
            );

        if (query.Length > snapshot.FrozenOptions.MaxQueryLength)
        {
            throw new SearchQueryTooLargeException();
        }

        if (after is { Length: 0 })
        {
            throw new ArgumentException("Cursor must not be empty.", nameof(after));
        }

        var queryEmbeddings = await _embeddingGenerator
            .GenerateAsync([query], cancellationToken: ct)
            .ConfigureAwait(false);
        var queryVector = queryEmbeddings[0].Vector;

        var offset = after is not null ? SearchCursor.Decode(after, int.MaxValue) : 0;
        var k = Math.Min(300, (offset + first) * 4 + 20);

        var fp = snapshot.Fingerprint;
        var searchOptions = new VectorSearchOptions<SchemaEmbeddingRecord>
        {
            Filter = r => r.Fingerprint == fp,
        };

        var bestByCoordinate = new Dictionary<string, float>(StringComparer.Ordinal);
        var ordered = new List<(string Coordinate, float Score)>();

        await foreach (
            var result in snapshot
                .Collection.SearchAsync(queryVector, k, searchOptions, ct)
                .ConfigureAwait(false)
        )
        {
            if (!result.Score.HasValue)
            {
                continue;
            }

            var score = Math.Max(0f, (float)result.Score.Value);
            var coord = result.Record.Coordinate;
            if (bestByCoordinate.TryGetValue(coord, out var existing))
            {
                if (score > existing)
                {
                    bestByCoordinate[coord] = score;
                }
                continue;
            }
            bestByCoordinate[coord] = score;
            ordered.Add((coord, score));
        }

        if (ordered.Count == 0)
        {
            return Array.Empty<SchemaSearchResult>();
        }

        var hits = ordered
            .Select(o => (o.Coordinate, Score: bestByCoordinate[o.Coordinate]))
            .OrderByDescending(o => o.Score)
            .ToList();

        switch (snapshot.FrozenOptions.ScoreNormalization)
        {
            case ScoreNormalization.TopRelative:
            {
                var maxScore = hits[0].Score;
                var results = new List<SchemaSearchResult>(Math.Min(first, hits.Count));

                for (var i = offset; i < hits.Count && results.Count < first; i++)
                {
                    var normalizedScore = maxScore > 0f ? hits[i].Score / maxScore : 0f;
                    if (minScore.HasValue && normalizedScore < minScore.Value)
                    {
                        break;
                    }
                    results.Add(
                        new SchemaSearchResult(
                            SchemaCoordinate.Parse(hits[i].Coordinate),
                            normalizedScore,
                            SearchCursor.Encode(i + 1)
                        )
                    );
                }
                return results;
            }

            case ScoreNormalization.CosineAbsolute:
            {
                var results = new List<SchemaSearchResult>(Math.Min(first, hits.Count));

                for (var i = offset; i < hits.Count && results.Count < first; i++)
                {
                    if (minScore.HasValue && hits[i].Score < minScore.Value)
                    {
                        continue;
                    }
                    results.Add(
                        new SchemaSearchResult(
                            SchemaCoordinate.Parse(hits[i].Coordinate),
                            hits[i].Score,
                            SearchCursor.Encode(i + 1)
                        )
                    );
                }
                return results;
            }

            default:
                return Array.Empty<SchemaSearchResult>();
        }
    }

    public ValueTask<IReadOnlyList<SchemaCoordinatePath>> GetPathsToRootAsync(
        SchemaCoordinate coordinate,
        CancellationToken ct = default
    )
    {
        var snapshot =
            _snapshot
            ?? throw new InvalidOperationException(
                "Semantic search provider has not been initialized."
            );

        var paths = snapshot.FindPathsToRoot(coordinate, MaxPaths, ct);
        return ValueTask.FromResult<IReadOnlyList<SchemaCoordinatePath>>(paths);
    }

    private static async Task DisposeAfterGraceAsync(SchemaIndexSnapshot snapshot, TimeSpan grace)
    {
        await Task.Delay(grace).ConfigureAwait(false);
        snapshot.Dispose();
    }

    private static IEnumerable<List<T>> Chunk<T>(List<T> source, int size)
    {
        for (var i = 0; i < source.Count; i += size)
        {
            yield return source.GetRange(i, Math.Min(size, source.Count - i));
        }
    }

    private static string BuildChunkId(IndexDocument doc)
        => $"{(int)doc.Kind}|{doc.Coordinate}";

    private readonly record struct ChunkWork(string Id, IndexDocument Document, string TextHash);
}
