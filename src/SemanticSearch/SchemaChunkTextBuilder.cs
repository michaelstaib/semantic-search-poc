using System.Globalization;
using System.IO.Hashing;
using System.Text;
using HotChocolate.Types;

namespace HotChocolate.SemanticSearch;

internal static class SchemaChunkTextBuilder
{
    internal const int DescriptionMaxChars = 180;
    internal const int TypeDescriptionMaxChars = 400;
    internal const int ArgDescriptionMaxChars = 100;

    public static string BuildTypeText(ITypeDefinition type)
    {
        var kindWord = TypeKindWord(type);
        var description = TruncateAtWordBoundary(type.Description, TypeDescriptionMaxChars);
        var oneLiner = SynthesizeTypeOneLiner(type);

        var sb = new StringBuilder();
        sb.Append(type.Name).Append(" (").Append(kindWord).Append(')').Append('\n');
        if (description is not null)
        {
            sb.Append(description).Append('\n');
        }
        sb.Append('\n').Append(oneLiner).Append('\n');

        AppendTypeMembers(sb, type);

        sb.Append('\n').Append(type.Name);

        return sb.ToString();
    }

    public static string BuildFieldText(
        IOutputFieldDefinition field,
        HashSet<string> rootTypeNames)
    {
        var parent = field.DeclaringType;
        var description = TruncateAtWordBoundary(field.Description, DescriptionMaxChars);

        var sb = new StringBuilder();
        sb.Append(parent.Name).Append('.').Append(field.Name);
        AppendArguments(sb, field.Arguments);
        sb.Append(": ").Append(field.Type.Print()).Append('\n');
        if (description is not null)
        {
            sb.Append(description).Append('\n');
        }

        if (field.Arguments.Count > 0)
        {
            sb.Append('\n').Append("Arguments:").Append('\n');
            foreach (var arg in field.Arguments)
            {
                AppendArgumentBlock(sb, arg);
            }
        }

        var namedReturn = field.Type.NamedType();
        AppendReturnBlock(sb, namedReturn);

        if (!rootTypeNames.Contains(parent.Name))
        {
            var parentGloss = Gloss(parent, DescriptionMaxChars);
            sb.Append('\n').Append("Parent: ").Append(parent.Name);
            if (parentGloss is not null)
            {
                sb.Append(" — ").Append(parentGloss);
            }
            sb.Append('\n');
        }

        if (field.IsDeprecated)
        {
            sb.Append('\n').Append("Deprecated: ")
                .Append(field.DeprecationReason ?? "no reason provided").Append('\n');
        }

        sb.Append('\n').Append(parent.Name).Append('.').Append(field.Name);

        return sb.ToString();
    }

    public static string BuildInputFieldText(IInputValueDefinition field)
    {
        var description = TruncateAtWordBoundary(field.Description, DescriptionMaxChars);

        var sb = new StringBuilder();
        sb.Append(field.Coordinate);
        sb.Append(": ").Append(field.Type.Print());
        AppendDefaultValue(sb, field.DefaultValue);
        sb.Append('\n');
        if (description is not null)
        {
            sb.Append(description).Append('\n');
        }

        var namedReturn = field.Type.NamedType();
        AppendReturnBlock(sb, namedReturn);

        if (field.IsDeprecated)
        {
            sb.Append('\n').Append("Deprecated: ")
                .Append(field.DeprecationReason ?? "no reason provided").Append('\n');
        }

        sb.Append('\n').Append(field.Coordinate);

        return sb.ToString();
    }

    // ---- Sub-element embedding texts (cosine-aware render compaction) ----
    // GraphQL coordinate WITH type, prefixed by an optional triple-quoted
    // description. These are the relevance axis for enum/input-object arguments,
    // optional input fields, and enum values (§7 enum-value propagation).

    public static string BuildArgumentElementText(
        string parentName,
        string fieldName,
        IInputValueDefinition arg)
        => DescriptionPrefix(arg.Description)
            + $"{parentName}.{fieldName}({arg.Name}: {arg.Type.Print()})";

    public static string BuildInputFieldElementText(IInputValueDefinition field)
        => DescriptionPrefix(field.Description)
            + $"{field.Coordinate}: {field.Type.Print()}";

    public static string BuildEnumValueElementText(string enumName, string valueName, string? description)
        => DescriptionPrefix(description) + $"{enumName}.{valueName}";

    private static string DescriptionPrefix(string? description)
    {
        var trimmed = TruncateAtWordBoundary(description, DescriptionMaxChars);
        return trimmed is null ? string.Empty : $"\"\"\"{trimmed}\"\"\"";
    }

    public static string ComputeTextHash(string text)
    {
        var bytes = XxHash64.Hash(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static string TypeKindWord(ITypeDefinition type)
        => type switch
        {
            IObjectTypeDefinition => "object",
            IInterfaceTypeDefinition => "interface",
            IUnionTypeDefinition => "union",
            IEnumTypeDefinition => "enum",
            IInputObjectTypeDefinition => "input",
            IScalarTypeDefinition => "scalar",
            _ => "type",
        };

    private static void AppendTypeMembers(StringBuilder sb, ITypeDefinition type)
    {
        switch (type)
        {
            case IObjectTypeDefinition obj:
                sb.Append('\n').Append("Fields: ");
                AppendCommaSeparated(sb, obj.Fields.Select(f => f.Name));
                sb.Append('\n');
                if (obj.Implements.Count > 0)
                {
                    sb.Append("Implements: ");
                    AppendCommaSeparated(sb, obj.Implements.Select(i => i.Name));
                    sb.Append('\n');
                }
                break;

            case IInterfaceTypeDefinition iface:
                sb.Append('\n').Append("Fields: ");
                AppendCommaSeparated(sb, iface.Fields.Select(f => f.Name));
                sb.Append('\n');
                break;

            case IUnionTypeDefinition union:
                sb.Append('\n').Append("Members: ");
                AppendCommaSeparated(sb, union.Types.Select(t => t.Name));
                sb.Append('\n');
                break;

            case IEnumTypeDefinition enumType:
                sb.Append('\n').Append("Values: ");
                AppendCommaSeparated(sb, enumType.Values.Select(v => v.Name));
                sb.Append('\n');
                AppendEnumValueDescriptions(sb, enumType);
                break;

            case IInputObjectTypeDefinition inputType:
                sb.Append('\n').Append("Fields: ");
                AppendCommaSeparated(
                    sb,
                    inputType.Fields.Select(f => $"{f.Name}: {f.Type.Print()}")
                );
                sb.Append('\n');
                break;
        }
    }

    private static void AppendEnumValueDescriptions(
        StringBuilder sb,
        IEnumTypeDefinition enumType)
    {
        var anyDescription = false;
        foreach (var value in enumType.Values)
        {
            if (!string.IsNullOrWhiteSpace(value.Description))
            {
                anyDescription = true;
                break;
            }
        }

        if (!anyDescription)
        {
            return;
        }

        foreach (var value in enumType.Values)
        {
            sb.Append("  - ").Append(value.Name);
            var desc = TruncateAtWordBoundary(value.Description, ArgDescriptionMaxChars);
            if (desc is not null)
            {
                sb.Append(" — ").Append(desc);
            }
            sb.Append('\n');
        }
    }

    private static void AppendArguments(
        StringBuilder sb,
        IReadOnlyFieldDefinitionCollection<IInputValueDefinition> arguments)
    {
        if (arguments.Count == 0)
        {
            return;
        }

        sb.Append('(');
        var first = true;
        foreach (var arg in arguments)
        {
            if (!first)
            {
                sb.Append(", ");
            }
            first = false;
            sb.Append(arg.Name).Append(": ").Append(arg.Type.Print());
            AppendDefaultValue(sb, arg.DefaultValue);
        }
        sb.Append(')');
    }

    private static void AppendArgumentBlock(StringBuilder sb, IInputValueDefinition arg)
    {
        sb.Append("- ").Append(arg.Name).Append(": ").Append(arg.Type.Print());
        AppendDefaultValue(sb, arg.DefaultValue);

        var argDescription = TruncateAtWordBoundary(arg.Description, ArgDescriptionMaxChars);
        if (argDescription is not null)
        {
            sb.Append(" — ").Append(argDescription);
        }
        sb.Append('\n');

        var named = arg.Type.NamedType();
        if (named is IInputObjectTypeDefinition input && input.Fields.Count > 0)
        {
            sb.Append("  Fields: ");
            AppendCommaSeparated(sb, input.Fields.Select(f => f.Name));
            sb.Append('\n');
        }
    }

    private static void AppendDefaultValue(StringBuilder sb, Language.IValueNode? defaultValue)
    {
        if (defaultValue is null)
        {
            return;
        }
        sb.Append(" = ").Append(defaultValue.ToString());
    }

    private static void AppendReturnBlock(StringBuilder sb, ITypeDefinition namedReturn)
    {
        switch (namedReturn)
        {
            case IEnumTypeDefinition enumType:
                sb.Append('\n').Append("Possible values:").Append('\n');
                foreach (var value in enumType.Values)
                {
                    sb.Append("  - ").Append(value.Name);
                    var desc = TruncateAtWordBoundary(value.Description, ArgDescriptionMaxChars);
                    if (desc is not null)
                    {
                        sb.Append(" — ").Append(desc);
                    }
                    sb.Append('\n');
                }
                break;

            case IUnionTypeDefinition union:
                sb.Append('\n').Append("Returns: ").Append(union.Name)
                    .Append(" (union) — Members: ");
                AppendCommaSeparated(sb, union.Types.Select(t => t.Name));
                sb.Append('\n');
                break;

            case IInterfaceTypeDefinition iface:
                sb.Append('\n').Append("Returns: ").Append(iface.Name)
                    .Append(" (interface)").Append('\n');
                break;

            case IObjectTypeDefinition obj:
                sb.Append('\n').Append("Returns: ").Append(obj.Name);
                var gloss = Gloss(obj, DescriptionMaxChars);
                if (gloss is not null)
                {
                    sb.Append(" — ").Append(gloss);
                }
                sb.Append('\n');
                break;

            case IInputObjectTypeDefinition input:
                sb.Append('\n').Append("Returns: ").Append(input.Name).Append(" (input) — Fields: ");
                AppendCommaSeparated(sb, input.Fields.Select(f => f.Name));
                sb.Append('\n');
                break;
        }
    }

    private static void AppendCommaSeparated(StringBuilder sb, IEnumerable<string> values)
    {
        var first = true;
        foreach (var value in values)
        {
            if (!first)
            {
                sb.Append(", ");
            }
            first = false;
            sb.Append(value);
        }
    }

    private static string? Gloss(ITypeDefinition type, int maxChars)
        => TruncateAtWordBoundary(type.Description, maxChars);

    private static string SynthesizeTypeOneLiner(ITypeDefinition type)
    {
        var description = type.Description;
        if (!string.IsNullOrWhiteSpace(description))
        {
            return FirstSentence(description!, DescriptionMaxChars);
        }

        return type switch
        {
            IObjectTypeDefinition obj
                => $"A GraphQL object type `{obj.Name}` with {obj.Fields.Count} field(s).",
            IInterfaceTypeDefinition iface
                => $"A GraphQL interface `{iface.Name}` defining {iface.Fields.Count} field(s).",
            IUnionTypeDefinition union
                => $"A GraphQL union `{union.Name}` of {union.Types.Count} member type(s).",
            IEnumTypeDefinition enumType
                => $"A GraphQL enum `{enumType.Name}` with {enumType.Values.Count} value(s).",
            IInputObjectTypeDefinition input
                => $"A GraphQL input object `{input.Name}` with {input.Fields.Count} field(s).",
            IScalarTypeDefinition scalar
                => $"A GraphQL scalar `{scalar.Name}`.",
            _ => $"A GraphQL type `{type.Name}`.",
        };
    }

    private static string FirstSentence(string text, int maxChars)
    {
        var trimmed = text.Trim();
        var stop = -1;
        for (var i = 0; i < trimmed.Length && i < maxChars; i++)
        {
            var ch = trimmed[i];
            if (ch is '.' or '!' or '?')
            {
                if (i + 1 >= trimmed.Length || char.IsWhiteSpace(trimmed[i + 1]))
                {
                    stop = i + 1;
                    break;
                }
            }
        }

        if (stop > 0)
        {
            return trimmed[..stop];
        }

        return TruncateAtWordBoundary(trimmed, maxChars) ?? trimmed;
    }

    private static string? TruncateAtWordBoundary(string? text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var normalized = NormalizeWhitespace(text!);
        if (normalized.Length <= maxChars)
        {
            return normalized;
        }

        var lastSpace = normalized.LastIndexOf(' ', maxChars);
        if (lastSpace < maxChars / 2)
        {
            lastSpace = maxChars;
        }
        return normalized[..lastSpace] + "…";
    }

    private static string NormalizeWhitespace(string text)
    {
        var sb = new StringBuilder(text.Length);
        var lastWasSpace = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                }
                lastWasSpace = true;
            }
            else
            {
                sb.Append(ch);
                lastWasSpace = false;
            }
        }
        if (sb.Length > 0 && sb[^1] == ' ')
        {
            sb.Length--;
        }
        return sb.ToString();
    }
}
