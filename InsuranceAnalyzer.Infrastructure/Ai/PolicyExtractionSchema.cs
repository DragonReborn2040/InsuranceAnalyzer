using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InsuranceAnalyzer.Infrastructure.Ai;

// Generate the strict schema from the wire contract so property names and enum
// members cannot drift. All object properties are required; nullable values use
// an explicit union. Shared definitions keep nesting and size bounded.
public static class PolicyExtractionSchema
{
    public static string Create()
    {
        var definitions = new JsonObject();
        JsonNode Schema(Type type, bool nullable = false)
        {
            var underlying = Nullable.GetUnderlyingType(type);
            if (underlying is not null) return NullableSchema(Schema(underlying));
            JsonNode node;
            if (type == typeof(string) || type == typeof(DateOnly))
                node = new JsonObject { ["type"] = "string" };
            else if (type == typeof(int))
                node = new JsonObject { ["type"] = "integer" };
            else if (type == typeof(decimal))
                node = new JsonObject { ["type"] = "number" };
            else if (type.IsEnum)
                node = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(Enum.GetNames(type).Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()) };
            else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
                node = new JsonObject { ["type"] = "array", ["items"] = Schema(type.GenericTypeArguments[0]) };
            else
            {
                var name = DefinitionName(type);
                if (!definitions.ContainsKey(name))
                {
                    definitions[name] = new JsonObject();
                    definitions[name] = ObjectSchema(type);
                }
                node = new JsonObject { ["$ref"] = "#/$defs/" + name };
            }
            return nullable ? NullableSchema(node) : node;
        }
        JsonObject ObjectSchema(Type type)
        {
            var properties = new JsonObject();
            var required = new JsonArray();
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var name = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
                // Field values may be missing, confidence and source excerpts are optional.
                // Field containers and lists themselves are always present in wire output.
                var nullable = property.Name == "Value" && type.IsGenericType ||
                               property.Name == "Excerpt";
                properties[name] = Schema(property.PropertyType, nullable);
                required.Add(name);
            }
            return new JsonObject { ["type"] = "object", ["properties"] = properties,
                ["required"] = required, ["additionalProperties"] = false };
        }
        var root = ObjectSchema(typeof(PolicyExtractionPayload));
        root["$defs"] = definitions;
        return root.ToJsonString();
    }

    // Validate the exact generated subset locally as well: reject missing,
    // duplicate or unexpected members, even when the transport is simulated.
    public static void Validate(string json, string schema)
    {
        using var data = JsonDocument.Parse(json);
        using var specification = JsonDocument.Parse(schema);
        var root = specification.RootElement;
        if (!Matches(data.RootElement, root))
            throw new JsonException("Extraction response does not match the wire schema.");

        bool Matches(JsonElement value, JsonElement rule)
        {
            if (rule.TryGetProperty("$ref", out var reference))
                return Matches(value, root.GetProperty("$defs")
                    .GetProperty(reference.GetString()!["#/$defs/".Length..]));
            if (rule.TryGetProperty("anyOf", out var alternatives))
                return alternatives.EnumerateArray().Any(a => Matches(value, a));
            return rule.GetProperty("type").GetString() switch
            {
                "null" => value.ValueKind == JsonValueKind.Null,
                "string" => value.ValueKind == JsonValueKind.String &&
                    (!rule.TryGetProperty("enum", out var names) ||
                    names.EnumerateArray().Any(n => n.GetString() == value.GetString())),
                "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
                "number" => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out _),
                "array" => value.ValueKind == JsonValueKind.Array &&
                    value.EnumerateArray().All(item => Matches(item, rule.GetProperty("items"))),
                "object" => MatchObject(value, rule),
                _ => false
            };
        }

        bool MatchObject(JsonElement value, JsonElement rule)
        {
            if (value.ValueKind != JsonValueKind.Object) return false;
            var properties = rule.GetProperty("properties");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in value.EnumerateObject())
                if (!seen.Add(item.Name) ||
                    !properties.TryGetProperty(item.Name, out var propertyRule) ||
                    !Matches(item.Value, propertyRule)) return false;
            return rule.GetProperty("required").EnumerateArray()
                .All(name => seen.Contains(name.GetString()!));
        }
    }

    private static JsonObject NullableSchema(JsonNode node) => new()
    {
        ["anyOf"] = new JsonArray(node, new JsonObject { ["type"] = "null" })
    };

    private static string DefinitionName(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying is not null) return "Nullable_" + DefinitionName(underlying);
        return type.IsGenericType
            ? type.Name.Split('`')[0] + "_" + string.Join("_", type.GenericTypeArguments.Select(DefinitionName))
            : type.Name;
    }
}
