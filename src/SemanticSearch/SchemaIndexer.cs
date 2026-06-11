using System.Text;
using HotChocolate.Types;

namespace HotChocolate.SemanticSearch;

internal static class SchemaIndexer
{
    public static SchemaIndexResult Index(ISchemaDefinition schema)
    {
        var documents = new List<IndexDocument>();
        var reverseMap = new Dictionary<string, List<SchemaCoordinate>>(StringComparer.Ordinal);
        var rootTypeNames = CollectRootTypeNames(schema);

        foreach (var type in schema.Types)
        {
            if (type.IsIntrospectionType)
            {
                continue;
            }

            documents.Add(BuildTypeChunk(type));

            switch (type)
            {
                case IComplexTypeDefinition complexType:
                    EmitComplexTypeChunks(complexType, rootTypeNames, documents, reverseMap);
                    break;

                case IInputObjectTypeDefinition inputType:
                    EmitInputObjectFieldChunks(inputType, documents);
                    break;
            }
        }

        return new SchemaIndexResult(documents, reverseMap);
    }

    private static HashSet<string> CollectRootTypeNames(ISchemaDefinition schema)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { schema.QueryType.Name };
        if (schema.MutationType is not null)
        {
            names.Add(schema.MutationType.Name);
        }
        if (schema.SubscriptionType is not null)
        {
            names.Add(schema.SubscriptionType.Name);
        }
        return names;
    }

    private static void EmitComplexTypeChunks(
        IComplexTypeDefinition complexType,
        HashSet<string> rootTypeNames,
        List<IndexDocument> documents,
        Dictionary<string, List<SchemaCoordinate>> reverseMap
    )
    {
        foreach (var field in complexType.Fields)
        {
            if (field.IsIntrospectionField)
            {
                continue;
            }

            documents.Add(BuildFieldChunk(field, rootTypeNames));

            var namedReturn = field.Type.NamedType();

            switch (namedReturn.Kind)
            {
                case TypeKind.Object:
                case TypeKind.Interface:
                case TypeKind.Union:
                    documents.Add(BuildEdgeChunk(field, namedReturn));
                    break;
            }

            if (!reverseMap.TryGetValue(namedReturn.Name, out var references))
            {
                references = [];
                reverseMap[namedReturn.Name] = references;
            }

            references.Add(field.Coordinate);
        }
    }

    private static void EmitInputObjectFieldChunks(
        IInputObjectTypeDefinition inputType,
        List<IndexDocument> documents
    )
    {
        foreach (var field in inputType.Fields)
        {
            documents.Add(BuildInputFieldChunk(field));
        }
    }

    private static IndexDocument BuildTypeChunk(ITypeDefinition type)
    {
        var text = SchemaChunkTextBuilder.BuildTypeText(type);
        return new IndexDocument(ChunkKind.Type, type.Coordinate, text);
    }

    private static IndexDocument BuildFieldChunk(
        IOutputFieldDefinition field,
        HashSet<string> rootTypeNames)
    {
        var text = SchemaChunkTextBuilder.BuildFieldText(field, rootTypeNames);
        return new IndexDocument(ChunkKind.Field, field.Coordinate, text);
    }

    private static IndexDocument BuildInputFieldChunk(IInputValueDefinition field)
    {
        var text = SchemaChunkTextBuilder.BuildInputFieldText(field);
        return new IndexDocument(ChunkKind.Field, field.Coordinate, text);
    }

    private static IndexDocument BuildEdgeChunk(
        IOutputFieldDefinition field,
        ITypeDefinition namedReturn
    )
    {
        var parent = field.DeclaringType;
        var coordinate = field.Coordinate;
        var relation = EdgeRelation(field, parent);
        var cardinality = EdgeCardinality(field.Type);

        var sb = new StringBuilder();
        sb.Append(parent.Name).Append(" → ").Append(namedReturn.Name)
            .Append(" via ").Append(parent.Name).Append('.').Append(field.Name).Append('\n');
        sb.Append(parent.Name).Append(' ').Append(relation).Append(' ').Append(namedReturn.Name)
            .Append(" through `").Append(field.Name).Append("`. ").Append(cardinality).Append('\n');
        sb.Append('\n').Append(parent.Name).Append(' ').Append(field.Name).Append(' ')
            .Append(namedReturn.Name);

        return new IndexDocument(ChunkKind.Edge, coordinate, sb.ToString());
    }

    private static string EdgeRelation(IOutputFieldDefinition field, IComplexTypeDefinition parent)
    {
        var isList = field.Type.IsListType();
        if (parent is IObjectTypeDefinition obj && IsRootType(obj))
        {
            return "exposes";
        }
        return isList ? "has many" : "references";
    }

    private static string EdgeCardinality(IType type)
    {
        var nonNull = type.IsNonNullType();
        var isList = type.IsListType();
        if (isList)
        {
            return nonNull ? "Non-null list." : "Optional list.";
        }
        return nonNull ? "Required." : "Optional.";
    }

    private static bool IsRootType(IObjectTypeDefinition obj)
        => obj.Name is "Query" or "Mutation" or "Subscription";

    public static string ComputeTextHash(string text)
        => SchemaChunkTextBuilder.ComputeTextHash(text);
}

internal enum ChunkKind
{
    Type = 0,
    Field = 1,
    Edge = 2,
}

internal readonly record struct SchemaIndexResult(
    List<IndexDocument> Documents,
    Dictionary<string, List<SchemaCoordinate>> ReverseMap
);

internal readonly record struct IndexDocument(
    ChunkKind Kind,
    SchemaCoordinate Coordinate,
    string Text
);
