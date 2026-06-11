using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.VectorData;

namespace HotChocolate.SemanticSearch.InMemory;

/// <summary>
/// An in-memory implementation of <see cref="VectorStore"/> for demo and testing purposes.
/// </summary>
public sealed class InMemoryVectorStore : VectorStore
{
    private readonly ConcurrentDictionary<string, object> _collections = new();

    /// <inheritdoc />
    public override VectorStoreCollection<TKey, TRecord> GetCollection<TKey, TRecord>(
        string name,
        VectorStoreCollectionDefinition? definition = null
    )
    {
        var collection = _collections.GetOrAdd(
            name,
            _ => new InMemoryVectorStoreCollection<TKey, TRecord>(name)
        );
        return (VectorStoreCollection<TKey, TRecord>)collection;
    }

    /// <inheritdoc />
    public override VectorStoreCollection<object, Dictionary<string, object?>> GetDynamicCollection(
        string name,
        VectorStoreCollectionDefinition definition
    )
    {
        var collection = _collections.GetOrAdd(
            name,
            _ => new InMemoryVectorStoreCollection<object, Dictionary<string, object?>>(name)
        );
        return (VectorStoreCollection<object, Dictionary<string, object?>>)collection;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<string> ListCollectionNamesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        foreach (var key in _collections.Keys)
        {
            yield return key;
        }

        await Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task<bool> CollectionExistsAsync(
        string name,
        CancellationToken cancellationToken = default
    )
    {
        return Task.FromResult(_collections.ContainsKey(name));
    }

    /// <inheritdoc />
    public override Task EnsureCollectionDeletedAsync(
        string name,
        CancellationToken cancellationToken = default
    )
    {
        _collections.TryRemove(name, out _);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        return null;
    }
}

internal sealed class InMemoryVectorStoreCollection<TKey, TRecord>
    : VectorStoreCollection<TKey, TRecord>
    where TKey : notnull
    where TRecord : class
{
    private readonly ConcurrentDictionary<TKey, TRecord> _records = new();

    public InMemoryVectorStoreCollection(string name)
    {
        Name = name;
    }

    /// <inheritdoc />
    public override string Name { get; }

    /// <inheritdoc />
    public override Task<bool> CollectionExistsAsync(
        CancellationToken cancellationToken = default
    ) => Task.FromResult(true);

    /// <inheritdoc />
    public override Task EnsureCollectionExistsAsync(
        CancellationToken cancellationToken = default
    ) => Task.CompletedTask;

    /// <inheritdoc />
    public override Task EnsureCollectionDeletedAsync(CancellationToken cancellationToken = default)
    {
        _records.Clear();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task<TRecord?> GetAsync(
        TKey key,
        RecordRetrievalOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        _records.TryGetValue(key, out var record);
        return Task.FromResult(record);
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<TRecord> GetAsync(
        IEnumerable<TKey> keys,
        RecordRetrievalOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        foreach (var key in keys)
        {
            if (_records.TryGetValue(key, out var record))
            {
                yield return record;
            }
        }

        await Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<TRecord> GetAsync(
        Expression<Func<TRecord, bool>> filter,
        int top,
        FilteredRecordRetrievalOptions<TRecord>? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var compiled = filter.Compile();
        var results = _records.Values.Where(compiled).Take(top);

        foreach (var record in results)
        {
            yield return record;
        }

        await Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task DeleteAsync(TKey key, CancellationToken cancellationToken = default)
    {
        _records.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task DeleteAsync(
        IEnumerable<TKey> keys,
        CancellationToken cancellationToken = default
    )
    {
        foreach (var key in keys)
        {
            _records.TryRemove(key, out _);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task UpsertAsync(TRecord record, CancellationToken cancellationToken = default)
    {
        var key = GetKey(record);
        _records[key] = record;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task UpsertAsync(
        IEnumerable<TRecord> records,
        CancellationToken cancellationToken = default
    )
    {
        foreach (var record in records)
        {
            var key = GetKey(record);
            _records[key] = record;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<VectorSearchResult<TRecord>> SearchAsync<TInput>(
        TInput searchValue,
        int top,
        VectorSearchOptions<TRecord>? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        if (searchValue is not ReadOnlyMemory<float> vector)
        {
            throw new NotSupportedException(
                $"InMemoryVectorStoreCollection only supports searching with ReadOnlyMemory<float>. Got: {typeof(TInput).Name}"
            );
        }

        var records = _records.Values.AsEnumerable();

        if (options?.Filter is { } filterExpr)
        {
            var filter = filterExpr.Compile();
            records = records.Where(filter);
        }

        var scored = records
            .Select(r => (Record: r, Score: CosineSimilarity(vector.Span, GetEmbedding(r).Span)))
            .OrderByDescending(x => x.Score)
            .Take(top);

        foreach (var (record, score) in scored)
        {
            yield return new VectorSearchResult<TRecord>(record, score);
        }

        await Task.CompletedTask;
    }

    /// <inheritdoc />
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        return null;
    }

    private static TKey GetKey(TRecord record)
    {
        var keyProp = typeof(TRecord)
            .GetProperties()
            .First(p => p.GetCustomAttributes(typeof(VectorStoreKeyAttribute), false).Length > 0);
        return (TKey)keyProp.GetValue(record)!;
    }

    private static ReadOnlyMemory<float> GetEmbedding(TRecord record)
    {
        var embProp = typeof(TRecord)
            .GetProperties()
            .First(p =>
                p.GetCustomAttributes(typeof(VectorStoreVectorAttribute), false).Length > 0
            );
        return (ReadOnlyMemory<float>)embProp.GetValue(record)!;
    }

    private static float CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length)
        {
            return 0f;
        }

        float dot = 0,
            magA = 0,
            magB = 0;

        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            magA += a[i] * a[i];
            magB += b[i] * b[i];
        }

        var magnitude = MathF.Sqrt(magA) * MathF.Sqrt(magB);
        return magnitude > 0 ? dot / magnitude : 0f;
    }
}
