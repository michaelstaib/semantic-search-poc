using System.Collections.Frozen;
using System.Runtime.InteropServices;
using Microsoft.Extensions.VectorData;

namespace HotChocolate.SemanticSearch;

internal sealed class SchemaIndexSnapshot(
    string fingerprint,
    FrozenDictionary<string, SchemaCoordinate[]> reverseMap,
    FrozenSet<string> rootTypeNames,
    VectorStoreCollection<string, SchemaEmbeddingRecord> collection,
    SemanticSchemaSearchOptions frozenOptions
) : IDisposable
{
    public string Fingerprint { get; } = fingerprint;
    public FrozenDictionary<string, SchemaCoordinate[]> ReverseMap { get; } = reverseMap;
    public FrozenSet<string> RootTypeNames { get; } = rootTypeNames;
    public VectorStoreCollection<string, SchemaEmbeddingRecord> Collection { get; } = collection;
    public SemanticSchemaSearchOptions FrozenOptions { get; } = frozenOptions;

    public List<SchemaCoordinatePath> FindPathsToRoot(
        SchemaCoordinate coordinate,
        int maxPaths,
        CancellationToken ct
    )
    {
        var startTypeName = coordinate.Name;
        var paths = new List<SchemaCoordinatePath>();

        if (RootTypeNames.Contains(startTypeName))
        {
            if (coordinate.MemberName is not null)
            {
                paths.Add(new SchemaCoordinatePath([coordinate]));
            }
            return paths;
        }

        var queue = new Queue<(string TypeName, List<SchemaCoordinate> Path)>();
        queue.Enqueue((startTypeName, []));
        var visited = new HashSet<string>(StringComparer.Ordinal) { startTypeName };

        while (queue.Count > 0 && paths.Count < maxPaths)
        {
            ct.ThrowIfCancellationRequested();
            var (currentType, currentPath) = queue.Dequeue();

            if (!ReverseMap.TryGetValue(currentType, out var references))
            {
                continue;
            }

            foreach (var reference in references)
            {
                if (!visited.Add(reference.Name))
                {
                    continue;
                }

                var newPath = new List<SchemaCoordinate>(currentPath.Count + 1) { reference };
                newPath.AddRange(currentPath);

                if (RootTypeNames.Contains(reference.Name))
                {
                    if (coordinate.MemberName is not null)
                    {
                        newPath.Add(coordinate);
                    }
                    paths.Add(new SchemaCoordinatePath(CollectionsMarshal.AsSpan(newPath)));
                    if (paths.Count >= maxPaths)
                    {
                        break;
                    }
                }
                else
                {
                    queue.Enqueue((reference.Name, newPath));
                }
            }
        }

        paths.Sort(static (a, b) => a.Count.CompareTo(b.Count));
        return paths;
    }

    public void Dispose() { }
}
