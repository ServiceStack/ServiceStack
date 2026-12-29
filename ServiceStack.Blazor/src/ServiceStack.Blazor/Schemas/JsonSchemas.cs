using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ServiceStack.Blazor;

/// <summary>
/// Resolves and validates the JSON Schemas rendered by JsonSchemaForm
/// </summary>
public static class JsonSchemas
{
    public class Choice
    {
        public JsonNode? Value { get; init; }
        public string Label { get; init; } = "";
        /// <summary>
        /// Identifies the choice in HTML inputs
        /// </summary>
        public string Key => KeyOf(Value);
        public static string KeyOf(JsonNode? value) => value.ToText() ?? "null";
    }

    /// <summary>
    /// Get the schema with its $ref and allOf replaced by the schemas they use
    /// </summary>
    public static JsonObject Resolve(JsonNode? schema, JsonObject root)
    {
        if (schema is not JsonObject obj)
            return new JsonObject();
        if (!obj.ContainsKey("$ref") && !obj.ContainsKey("allOf") && !obj.ContainsKey("nullable"))
            return obj;

        var to = obj.Clone()!.AsObject();
        // A $ref can be to another $ref
        var seen = new HashSet<string>();
        while (to.GetString("$ref") is { } reference)
        {
            to.Remove("$ref");
            if (!seen.Add(reference) || FindRef(reference, root) is not JsonObject target)
                break;
            var merged = target.Clone()!.AsObject();
            foreach (var (key, value) in to)
                merged[key] = value.Clone();
            to = merged;
        }

        if (to["allOf"] is JsonArray parts)
        {
            to.Remove("allOf");
            foreach (var part in parts)
            {
                foreach (var (key, value) in Resolve(part, root))
                {
                    if (key == "properties" && to[key] is JsonObject props)
                    {
                        foreach (var (name, prop) in value!.AsObject()) props[name] = prop.Clone();
                    }
                    else if (key == "required" && to[key] is JsonArray)
                    {
                        to[key] = new JsonArray(to.GetStrings(key).Union((value as JsonArray)!.Select(x => x.ToText() ?? ""))
                            .Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
                    }
                    else to[key] = value.Clone();
                }
            }
        }

        if (to.GetString("nullable") == "true" && to["type"] is JsonValue type)
            to["type"] = new JsonArray(type.Clone(), "null");
        return to;
    }

    static JsonNode? FindRef(string reference, JsonObject root)
    {
        if (!reference.StartsWith('#'))
            return null;
        JsonNode? to = root;
        foreach (var part in reference.TrimStart('#').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = Uri.UnescapeDataString(part.Replace("~1", "/").Replace("~0", "~"));
            to = to switch
            {
                JsonObject obj => obj[name],
                JsonArray items when int.TryParse(name, out var i) && i >= 0 && i < items.Count => items[i],
                _ => null,
            };
        }
        return to;
    }

    public static string TypeOf(JsonObject schema, JsonNode? value = null)
    {
        var declared = schema["type"] is JsonArray types
            ? types.Select(x => x.ToText()).FirstOrDefault(x => x != "null")
            : schema.GetString("type");
        if (declared != null) return declared;
        if (schema["properties"] != null || schema["additionalProperties"] is JsonObject) return "object";
        if (schema["items"] != null || schema["prefixItems"] != null) return "array";
        return TypeOfValue(schema["const"] ?? value);
    }

    static string TypeOfValue(JsonNode? value) => value switch
    {
        JsonArray => "array",
        JsonObject => "object",
        JsonValue v when v.TryGetValue<string>(out _) => "string",
        JsonValue v when v.ToJsonString() is "true" or "false" => "boolean",
        JsonValue => "number",
        _ => "string",
    };

    public static bool IsNullable(JsonObject schema) => schema.GetStrings("type").Contains("null");

    /// <summary>
    /// The choices of a schema that only allows some values, otherwise null
    /// </summary>
    public static List<Choice>? ChoicesOf(JsonObject schema)
    {
        if (schema["enum"] is JsonArray values)
        {
            var names = schema.GetStrings(schema.ContainsKey("x-enumNames") ? "x-enumNames" : "enumNames");
            return values.Select((x, i) => new Choice { Value = x, Label = i < names.Count ? names[i] : Choice.KeyOf(x) }).ToList();
        }
        if (schema["const"] is { } constant)
            return new() { new Choice { Value = constant, Label = Choice.KeyOf(constant) } };
        var branches = Branches(schema);
        return branches.Count > 0 && branches.All(x => x["const"] != null)
            ? branches.Select(x => new Choice { Value = x["const"], Label = x.GetString("title") ?? Choice.KeyOf(x["const"]) }).ToList()
            : null;
    }

    static List<JsonObject> Branches(JsonObject schema) =>
        ((schema["oneOf"] ?? schema["anyOf"]) as JsonArray)?.OfType<JsonObject>().ToList() ?? new();

    /// <summary>
    /// The different schemas a value can have
    /// </summary>
    public static List<JsonObject>? VariantsOf(JsonObject schema)
    {
        var branches = Branches(schema);
        return branches.Count == 0 || branches.All(x => x["const"] != null) ? null : branches;
    }

    /// <summary>
    /// The variant that's most like the value
    /// </summary>
    public static int BestVariant(List<JsonObject> variants, JsonNode? value, JsonObject root)
    {
        int best = 0, bestScore = -1;
        for (var i = 0; i < variants.Count; i++)
        {
            var schema = Resolve(variants[i], root);
            var score = 0;
            if (value is JsonObject obj)
            {
                foreach (var (key, prop) in (schema["properties"] as JsonObject).OrEmpty())
                {
                    if (!obj.ContainsKey(key)) continue;
                    score++;
                    if ((prop as JsonObject)?["const"] is { } constant && constant.ToJsonString() == obj[key]?.ToJsonString()) score += 10;
                }
                score += schema.GetStrings("required").Count(obj.ContainsKey) * 2;
            }
            else if (value != null && TypeOf(schema) == TypeOfValue(value)) score++;
            if (score > bestScore) (best, bestScore) = (i, score);
        }
        return best;
    }

    /// <summary>
    /// A new value for a schema
    /// </summary>
    public static JsonNode? BlankFor(JsonNode? schema, JsonObject root, int depth = 0)
    {
        var s = Resolve(schema, root);
        if (s["default"] is { } defaultValue) return defaultValue.Clone();
        if (s["const"] is { } constant) return constant.Clone();
        if (ChoicesOf(s) is { Count: > 0 } choices) return choices[0].Value.Clone();
        if (VariantsOf(s) is { } variants) return depth > 8 ? null : BlankFor(variants[0], root, depth + 1);
        switch (TypeOf(s))
        {
            case "object":
                // Schemas can contain themselves
                if (depth > 3) return null;
                var to = new JsonObject();
                foreach (var (key, prop) in (s["properties"] as JsonObject).OrEmpty())
                    to[key] = BlankFor(prop, root, depth + 1);
                return to;
            case "array":
                return new JsonArray((s["prefixItems"] as JsonArray)?.Select(x => BlankFor(x, root, depth + 1)).ToArray() ?? Array.Empty<JsonNode?>());
            case "integer" or "number": return 0;
            case "boolean": return false;
            case "null": return null;
            default: return "";
        }
    }

    public static string WidgetOf(JsonObject schema, JsonNode? value)
    {
        if (schema.GetString("x-widget") is { } widget and not "list") return widget;
        if (ChoicesOf(schema) != null) return "select";
        var text = value.ToText();
        return TypeOf(schema, value) switch
        {
            "object" => "object",
            "array" => "array",
            "boolean" => "checkbox",
            "integer" or "number" => "number",
            _ when schema.GetString("format") == "textarea" => "textarea",
            _ when InputTypes.ContainsKey(schema.GetString("format") ?? "") => "input",
            _ when text?.Length > 80 || text?.Contains('\n') == true => "textarea",
            _ => "input",
        };
    }

    public static Dictionary<string, string> InputTypes { get; } = new()
    {
        ["date"] = "date", ["date-time"] = "datetime-local", ["time"] = "time", ["month"] = "month", ["week"] = "week",
        ["email"] = "email", ["uri"] = "url", ["url"] = "url", ["password"] = "password", ["color"] = "color",
        ["tel"] = "tel", ["search"] = "search", ["uuid"] = "text",
    };

    /// <summary>
    /// Use the same path for different notations, e.g. items[0].qty and items.0.Qty
    /// </summary>
    public static string NormalizePath(string? path) =>
        Regex.Replace(path ?? "", @"\[(\d+)\]", ".$1").TrimStart('.').ToLowerInvariant();

    /// <summary>
    /// The error of a field. Errors with only a name are used when a single field has that name
    /// </summary>
    public static string? FieldError(ResponseStatus? status, string path, Dictionary<string, int> names)
    {
        if (status?.Errors == null || path == "") return null;
        var full = NormalizePath(path);
        var last = full.LastRightPart('.');
        var error = status.Errors.FirstOrDefault(x =>
        {
            var name = NormalizePath(x.FieldName);
            return name == full || (!name.Contains('.') && name == last && names.TryGetValue(last, out var count) && count == 1);
        });
        return error?.Message ?? error?.ErrorCode;
    }

    /// <summary>
    /// How many fields have each name
    /// </summary>
    public static Dictionary<string, int> CountNames(JsonNode? schema, JsonObject root, Dictionary<string, int>? to = null, int depth = 0)
    {
        to ??= new();
        if (schema == null || depth > 6) return to;
        var s = Resolve(schema, root);
        foreach (var (key, prop) in (s["properties"] as JsonObject).OrEmpty())
        {
            var name = key.ToLowerInvariant();
            to[name] = to.GetValueOrDefault(name) + 1;
            CountNames(prop, root, to, depth + 1);
        }
        foreach (var branch in Branches(s)) CountNames(branch, root, to, depth + 1);
        CountNames(s["items"], root, to, depth + 1);
        foreach (var item in s["prefixItems"] as JsonArray ?? new()) CountNames(item, root, to, depth + 1);
        return to;
    }

    static decimal? Number(JsonNode? value) =>
        decimal.TryParse(value.ToText(), NumberStyles.Any, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>
    /// Validate a value with the keywords that the form renders, with errors that match the paths of its fields
    /// </summary>
    public static List<ResponseError> Validate(JsonNode? schema, JsonNode? value, JsonObject root, string path = "", string label = "")
    {
        var to = new List<ResponseError>();
        var s = Resolve(schema, root);
        var name = label != "" ? label : path != "" ? path.LastRightPart('.') : "value";
        void Add(string code, string message, string? field = null) =>
            to.Add(new() { ErrorCode = code, FieldName = field ?? path, Message = message });

        if (s["const"] is { } constant && value?.ToJsonString() != constant.ToJsonString())
            Add("Const", $"{name} must be {constant.ToText()}");
        else if (ChoicesOf(s) is { } choices && !value.IsEmpty() && choices.All(x => x.Value?.ToJsonString() != value!.ToJsonString()))
            Add("Enum", $"{name} must be one of {string.Join(", ", choices.Select(x => x.Label))}");

        if (value is JsonObject obj)
        {
            var props = s["properties"] as JsonObject;
            foreach (var key in s.GetStrings("required").Where(x => obj[x].IsEmpty()))
                Add("NotEmpty", $"{LabelOf(key)} is required", path == "" ? key : $"{path}.{key}");
            foreach (var (key, prop) in props.OrEmpty().Where(x => obj[x.Key] != null))
                to.AddRange(Validate(prop, obj[key], root, path == "" ? key : $"{path}.{key}", LabelOf(key)));
            string LabelOf(string key) => Resolve(props?[key], root).GetString("title") ?? TextUtils.Humanize(key);
        }
        else if (value is JsonArray items)
        {
            if (Number(s["minItems"]) is { } minItems && items.Count < minItems) Add("MinItems", $"{name} needs at least {minItems}");
            if (Number(s["maxItems"]) is { } maxItems && items.Count > maxItems) Add("MaxItems", $"{name} allows at most {maxItems}");
            if (s.GetString("uniqueItems") == "true" && items.Select(x => x?.ToJsonString()).Distinct().Count() != items.Count)
                Add("UniqueItems", $"{name} must not contain duplicates");
            for (var i = 0; i < items.Count; i++)
            {
                var itemSchema = s["prefixItems"] is JsonArray prefix && i < prefix.Count ? prefix[i] : s["items"];
                if (itemSchema != null) to.AddRange(Validate(itemSchema, items[i], root, $"{path}[{i}]", $"{name} {i + 1}"));
            }
        }
        else if (!value.IsEmpty() && TypeOf(s, value) == "string")
        {
            var text = value.ToText()!;
            if (Number(s["minLength"]) is { } min && text.Length < min) Add("MinLength", $"{name} must be at least {min} characters");
            if (Number(s["maxLength"]) is { } max && text.Length > max) Add("MaxLength", $"{name} must be at most {max} characters");
            if (s.GetString("pattern") is { } pattern && !Regex.IsMatch(text, pattern, RegexOptions.None, TimeSpan.FromSeconds(1)))
                Add("Pattern", $"{name} is not in the expected format");
        }
        else if (TypeOf(s, value) is "integer" or "number" && Number(value) is { } number)
        {
            if (TypeOf(s) == "integer" && number % 1 != 0) Add("Integer", $"{name} must be a whole number");
            if (Number(s["minimum"]) is { } min && number < min) Add("Minimum", $"{name} must be {min} or more");
            if (Number(s["maximum"]) is { } max && number > max) Add("Maximum", $"{name} must be {max} or less");
            if (Number(s["exclusiveMinimum"]) is { } above && number <= above) Add("ExclusiveMinimum", $"{name} must be greater than {above}");
            if (Number(s["exclusiveMaximum"]) is { } below && number >= below) Add("ExclusiveMaximum", $"{name} must be less than {below}");
            if (Number(s["multipleOf"]) is { } multiple && multiple != 0 && number % multiple != 0) Add("MultipleOf", $"{name} must be a multiple of {multiple}");
        }
        return to;
    }
}
