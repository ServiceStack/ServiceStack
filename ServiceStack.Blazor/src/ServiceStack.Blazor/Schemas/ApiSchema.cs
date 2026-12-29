using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ServiceStack.Blazor;

/// <summary>
/// The JSON Schema of an API's Request DTO or a Data Model, from /schema/{Request}.json and /auto/{Model}.json
/// </summary>
public class ApiSchema
{
    public JsonObject Json { get; }
    public List<SchemaProperty> Properties { get; }

    public ApiSchema(JsonObject json)
    {
        Json = json;
        var required = json.GetStrings("required");
        Properties = (json["properties"] as JsonObject).OrEmpty()
            .Where(x => x.Value is JsonObject)
            .Select(x => new SchemaProperty(x.Key, x.Value!.AsObject(), required.Contains(x.Key)))
            .ToList();
    }

    public static ApiSchema Parse(string json) => new(JsonNode.Parse(json)!.AsObject());

    /// <summary>
    /// Name of the Request DTO, null for Data Models
    /// </summary>
    public string? Request => Json.GetString("request");
    public string? Title => Json.GetString("title");
    /// <summary>
    /// The description, if it says more than the title does
    /// </summary>
    public string? Subtitle => Json.GetString("description") is { } description && description != Title ? description : null;
    /// <summary>
    /// The kind of AutoQuery API: Query, Create, Update, Patch, Delete or Save. Otherwise null
    /// </summary>
    public string? Operation => Json.GetString("operation");
    public string? SubmitLabel => (Json["ui"] as JsonObject).GetString("submitLabel");

    public SchemaProperty? Property(string? name) =>
        Properties.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));

    MetadataOperationType? operationType;
    /// <summary>
    /// Who can call this API
    /// </summary>
    public MetadataOperationType OperationType
    {
        get
        {
            if (operationType != null)
                return operationType;
            var auth = Json["auth"] as JsonObject;
            List<string>? Names(string name) => auth.GetStrings(name) is { Count: > 0 } names ? names : null;
            return operationType = new MetadataOperationType
            {
                Request = new() { Name = Request },
                RequiresAuth = auth?["requiresAuth"]?.GetValue<bool>() ?? false,
                RequiredRoles = Names("requiredRoles"),
                RequiresAnyRole = Names("requiresAnyRole"),
                RequiredPermissions = Names("requiredPermissions"),
                RequiresAnyPermission = Names("requiresAnyPermission"),
            };
        }
    }
}

/// <summary>
/// A property in the schema of a Request DTO or Data Model
/// </summary>
public class SchemaProperty
{
    public string Name { get; }
    public JsonObject Json { get; }
    public bool Required { get; }

    public SchemaProperty(string name, JsonObject json, bool required)
    {
        Name = name;
        Json = json;
        Required = required;
    }

    JsonObject? Ui => Json["ui"] as JsonObject;

    public string Type => Json.GetString("type") ?? "string";
    public string? Format => Json.GetString("format");
    public string Title => Json.GetString("title") ?? Name;
    public bool ReadOnly => Json["readOnly"]?.GetValue<bool>() == true;
    public List<string> Enum => Json.GetStrings("enum");
    public JsonObject? Items => Json["items"] as JsonObject;

    public string? Widget => Ui.GetString("widget")?.ToLowerInvariant();
    public string? Help => Ui.GetString("help");
    public string? Placeholder => Ui.GetString("placeholder");
    public string? Accept => Ui.GetString("accept");
    public string? FieldCss => Ui.GetString("fieldCss");
    public string? InputCss => Ui.GetString("inputCss");
    public string? LabelCss => Ui.GetString("labelCss");
    /// <summary>
    /// Whether new dates should be sent in UTC, see HostConfig.UtcDateTimes
    /// </summary>
    public bool Utc => Ui?["utc"]?.GetValue<bool>() == true;
    public bool Multiple => Type == "array" || Ui?["multiple"]?.GetValue<bool>() == true;

    public bool IsNumber => Type is "integer" or "number";
    public bool IsDateTime => Format == "date-time";
    public bool IsFile => Widget == Html.Input.Types.File;
    public bool IsHidden => Widget == Html.Input.Types.Hidden;
    /// <summary>
    /// Whether the property shouldn't be a column by default, e.g. references which are shown by their Id's column
    /// </summary>
    public bool IsHiddenColumn => (Ui?["format"] as JsonObject).GetString("method") == FormatMethods.Hidden;
    public bool IsTextarea => Widget is Html.Input.Types.Textarea or "markdowninput" || Type == "object";
    public bool IsLookup => Ref != null && Type != "object" && !IsFile;

    /// <summary>
    /// An object, or list of objects, that needs its own form
    /// </summary>
    public bool IsComplex =>
        (Type == "object" && (Json["properties"] is JsonObject || Json["additionalProperties"] is JsonObject))
        || (Type == "array" && Items.GetString("type") == "object" && Items!["properties"] is JsonObject);

    /// <summary>
    /// Whether the field should use the full width of the form
    /// </summary>
    public bool IsWide => IsTextarea || IsComplex || FieldCss?.Contains("col-span-12") == true;

    /// <summary>
    /// The values the user can choose from
    /// </summary>
    public List<KeyValuePair<string, string>> Entries
    {
        get
        {
            if (Ui?["allowableEntries"] is JsonArray entries)
                return entries.OfType<JsonObject>()
                    .Select(x => KeyValuePair.Create(x.GetString("key") ?? "", x.GetString("value") ?? "")).ToList();
            var descriptions = Ui?["enumDescriptions"] as JsonObject;
            return Enum.Select(x => KeyValuePair.Create(x, descriptions.GetString(x) ?? x)).ToList();
        }
    }

    RefInfo? refInfo;
    public RefInfo? Ref => refInfo ??= Ui?["ref"] is JsonObject to
        ? new RefInfo
        {
            Model = to.GetString("model"),
            SelfId = to.GetString("selfId"),
            RefId = to.GetString("refId"),
            RefLabel = to.GetString("refLabel"),
        }
        : null;

    public ImageInfo? RefIcon => (Ui?["ref"] as JsonObject)?["icon"] is JsonObject icon
        ? new ImageInfo { Svg = icon.GetString("svg"), Uri = icon.GetString("uri"), Alt = icon.GetString("alt"), Cls = icon.GetString("cls") }
        : null;
}

/// <summary>
/// The Schemas of a Data Model and its AutoQuery APIs that the current user can access, from /auto/{Model}.json
/// </summary>
public class AutoSchema
{
    public string Name { get; init; } = "";
    public string PrimaryKey { get; init; } = "Id";
    public ApiSchema? Model { get; init; }
    /// <summary>
    /// The rows returned by APIs that use a different type to the Data Model, e.g. IQueryDb&lt;From,Into&gt;
    /// </summary>
    public ApiSchema? ViewModel { get; init; }
    public ApiSchema? Query { get; set; }
    public ApiSchema? Create { get; set; }
    public ApiSchema? Update { get; set; }
    public ApiSchema? Delete { get; set; }

    public ApiSchema? Row => ViewModel ?? Model;

    public static AutoSchema Parse(string json)
    {
        var obj = JsonNode.Parse(json)!.AsObject();
        ApiSchema? Get(string name) => obj[name] is JsonObject schema ? new ApiSchema(schema) : null;
        return new AutoSchema
        {
            Name = obj.GetString("name") ?? "",
            PrimaryKey = obj.GetString("primaryKey") ?? "Id",
            Model = Get("model"),
            ViewModel = Get("viewModel"),
            Query = Get("query"),
            Create = Get("create"),
            Update = Get("update"),
            Delete = Get("delete"),
        };
    }

    /// <summary>
    /// Use these APIs instead of the first of each kind, for Data Models that have several
    /// </summary>
    public void UseApis(IEnumerable<ApiSchema> apis)
    {
        Query = Create = Update = Delete = null;
        foreach (var api in apis)
        {
            switch (api.Operation)
            {
                case "Query": Query = api; break;
                case "Create": Create = api; break;
                case "Patch": Update = api; break;
                case "Update": Update ??= api; break;
                case "Delete": Delete = api; break;
            }
        }
    }
}

public static class SchemaJson
{
    /// <summary>
    /// The options APIs use, so form values are the same as clients would send and receive
    /// </summary>
#if NET8_0_OR_GREATER
    public static JsonSerializerOptions Options => ServiceStack.Text.TextConfig.SystemJsonOptions;
#else
    public static JsonSerializerOptions Options { get; } = new() {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };
#endif

    internal static IEnumerable<KeyValuePair<string, JsonNode?>> OrEmpty(this JsonObject? obj) => obj ?? new JsonObject();

    public static string? GetString(this JsonObject? obj, string name) => ToText(obj?[name]);

    public static List<string> GetStrings(this JsonObject? obj, string name) => obj?[name] is JsonArray items
        ? items.Select(x => ToText(x) ?? "").ToList()
        : new();

    public static JsonNode? Clone(this JsonNode? node) => node == null ? null : JsonNode.Parse(node.ToJsonString());

    public static bool IsEmpty(this JsonNode? node) => node == null
        || node is JsonArray { Count: 0 }
        || (node is JsonValue && ToText(node) == "");

    /// <summary>
    /// The text of a value, or null if there's no value
    /// </summary>
    public static string? ToText(this JsonNode? node) => node switch
    {
        null => null,
        JsonValue value when value.TryGetValue<string>(out var str) => str,
        _ => node.ToJsonString(),
    };

    /// <summary>
    /// Change the names of properties to the ones the schema uses, which can have a different case
    /// </summary>
    public static JsonNode? ToSchemaCase(this JsonNode? node, JsonObject? schema)
    {
        if (node is JsonArray items)
        {
            var to = new JsonArray();
            foreach (var item in items) to.Add(item.ToSchemaCase(schema?["items"] as JsonObject));
            return to;
        }
        if (node is JsonObject obj)
        {
            var props = schema?["properties"] as JsonObject;
            var to = new JsonObject();
            foreach (var (key, value) in obj)
            {
                var name = props.OrEmpty().FirstOrDefault(x => x.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Key ?? key;
                to[name] = value.ToSchemaCase(props?[name] as JsonObject);
            }
            return to;
        }
        return node.Clone();
    }
}
