using System.IO.Hashing;
using System.Text;

namespace HotChocolate.SemanticSearch;

internal static class SchemaFingerprinter
{
    public static string ComputeFingerprint(ISchemaDefinition schema)
    {
        var sdl = schema.ToString();
        var hash = XxHash64.Hash(Encoding.UTF8.GetBytes(sdl));
        return $"v1:{Convert.ToHexString(hash).ToLowerInvariant()}";
    }
}
