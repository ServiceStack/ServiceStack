using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;

namespace ServiceStack.Blazor.Components.Tailwind;

/// <summary>
/// Renders a value in a JsonSchemaForm
/// </summary>
public partial class JsonSchemaNode : UiComponentBase
{
    [CascadingParameter] public JsonSchemaForm Form { get; set; } = default!;
    [Parameter, EditorRequired] public JsonObject Schema { get; set; } = default!;
    [Parameter] public JsonNode? Value { get; set; }
    [Parameter] public EventCallback<JsonNode?> ValueChanged { get; set; }
    [Parameter] public string Path { get; set; } = "";
    [Parameter] public string Label { get; set; } = "";
    [Parameter] public bool Required { get; set; }
    /// <summary>
    /// Show the fields of an object without a panel
    /// </summary>
    [Parameter] public bool Bare { get; set; }

    record Property(string Key, JsonObject Schema, JsonNode? Value, string Label, bool Wide, bool Required, bool Removable);

    JsonObject Root => Form.Schema;
    JsonObject schema = new();
    List<JsonObject>? variants;
    int variant;
    bool initialized;
    bool expanded;
    string widget = "input";
    string newProperty = "";
    List<JsonSchemas.Choice> choices = new();
    List<JsonSchemas.Choice>? itemChoices;
    List<JsonNode?> items = new();
    List<JsonNode?> prefixItems = new();

    string Id => "f-" + (Path == "" ? "root" : JsonSchemas.NormalizePath(Path).Replace('.', '-'));
    string Heading => Label != "" ? Label : schema.GetString("title") ?? "";
    bool IsReadOnly => Form.ReadOnly || schema.GetString("readOnly") == "true";
    string? Error => JsonSchemas.FieldError(Form.UseStatus, Path, Form.Names);
    int Limit(string name, int defaultValue) => int.TryParse(schema.GetString(name), out var limit) ? limit : defaultValue;

    protected override void OnParametersSet()
    {
        base.OnParametersSet();
        schema = JsonSchemas.Resolve(Schema, Root);
        variants = JsonSchemas.VariantsOf(schema);
        if (variants != null)
        {
            if (!initialized || Value != null)
                variant = JsonSchemas.BestVariant(variants, Value, Root);
            var merged = schema.Clone()!.AsObject();
            merged.Remove("oneOf");
            merged.Remove("anyOf");
            foreach (var (key, value) in JsonSchemas.Resolve(variants[variant], Root))
                merged[key] = value.Clone();
            schema = merged;
        }

        choices = JsonSchemas.ChoicesOf(schema) ?? new();
        widget = JsonSchemas.WidgetOf(schema, Value);
        itemChoices = widget == "array" && schema["items"] is JsonObject item && schema.GetString("x-widget") != "list"
            ? JsonSchemas.ChoicesOf(JsonSchemas.Resolve(item, Root))
            : null;
        if (itemChoices != null)
            widget = "checklist";
        items = (Value as JsonArray)?.ToList() ?? new();
        prefixItems = (schema["prefixItems"] as JsonArray)?.ToList() ?? new();

        if (!initialized)
        {
            initialized = true;
            // Values that don't exist are collapsed, as a schema can contain itself
            expanded = Value != null && schema.GetString("x-collapsed") != "true";
        }
    }

    Task SetValue(JsonNode? value)
    {
        Value = value;
        return ValueChanged.InvokeAsync(value);
    }

    string Text => Value.ToText() is { } text
        ? schema.GetString("format") == "date-time" && text.Length > 16 ? text[..16] : text
        : "";
    string InputType => widget == "number" ? "number" : JsonSchemas.InputTypes.GetValueOrDefault(schema.GetString("format") ?? "", "text");

    Task SetText(object? value)
    {
        var text = value?.ToString() ?? "";
        if (widget == "number")
            return SetValue(decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var number) ? JsonValue.Create(number) : null);
        // Dates can't be converted from empty text
        return SetValue(text == "" && InputType is not "text" ? null : JsonValue.Create(text));
    }

    Task SetChoice(string key) => SetValue(choices.FirstOrDefault(x => x.Key == key)?.Value.Clone());

    async Task Toggle()
    {
        expanded = !expanded;
        if (expanded && Value == null)
            await SetValue(JsonSchemas.BlankFor(schema, Root));
    }

    // JSON nodes can only have one parent, so changes are made to a copy
    Task SetItems(IEnumerable<JsonNode?> values)
    {
        expanded = true;
        return SetValue(new JsonArray(values.Select(x => x.Clone()).ToArray()));
    }

    Task AddItem() => SetItems(items.Concat(new[] { JsonSchemas.BlankFor(schema["items"], Root) }));
    Task RemoveItem(int index) => SetItems(items.Where((_, i) => i != index));
    Task SetItem(int index, JsonNode? value) => SetItems(items.Select((x, i) => i == index ? value : x));
    Task MoveItem(int index, int by)
    {
        var to = items.ToList();
        (to[index], to[index + by]) = (to[index + by], to[index]);
        return SetItems(to);
    }

    Task ToggleChoice(JsonSchemas.Choice choice, bool add)
    {
        var others = items.Where(x => JsonSchemas.Choice.KeyOf(x) != choice.Key);
        return SetItems(add ? others.Concat(new[] { choice.Value }) : others);
    }

    string ItemLabel(int index)
    {
        var itemSchema = JsonSchemas.Resolve(index < prefixItems.Count ? prefixItems[index] : schema["items"], Root);
        var item = items[index] as JsonObject;
        if (itemSchema.GetString("x-titleKey") is { } key && item.GetString(key) is { Length: > 0 } title)
            return $"{index + 1}. {title}";
        return itemSchema.GetString("title") is { } name ? $"{name} {index + 1}"
            : JsonSchemas.TypeOf(itemSchema) == "object" ? $"{(Label != "" ? Label : "Item")} {index + 1}" : "";
    }

    JsonObject CloneObject() => Value is JsonObject obj ? obj.Clone()!.AsObject() : new JsonObject();

    Task SetProperty(string key, JsonNode? value)
    {
        var to = CloneObject();
        to[key] = value.Clone();
        return SetValue(to);
    }

    Task RemoveProperty(string key)
    {
        var to = CloneObject();
        to.Remove(key);
        return SetValue(to);
    }

    async Task AddProperty()
    {
        var key = newProperty.Trim();
        newProperty = "";
        if (key != "" && (Value as JsonObject)?.ContainsKey(key) != true)
            await SetProperty(key, schema["additionalProperties"] is JsonObject extra ? JsonSchemas.BlankFor(extra, Root) : "");
    }

    bool AllowsNewProperties => schema["additionalProperties"] is JsonObject
        || (schema["additionalProperties"] == null ? schema["properties"] == null : schema.GetString("additionalProperties") == "true");

    IEnumerable<Property> Properties
    {
        get
        {
            var obj = Value as JsonObject;
            var declared = schema["properties"] as JsonObject;
            var required = schema.GetStrings("required");
            var extra = obj.OrEmpty().Where(x => declared?.ContainsKey(x.Key) != true)
                .Select(x => KeyValuePair.Create(x.Key, schema["additionalProperties"] as JsonObject as JsonNode ?? new JsonObject()));
            return declared.OrEmpty().Concat(extra!)
                .Select(x => (x.Key, Raw: x.Value as JsonObject ?? new JsonObject(), Schema: JsonSchemas.Resolve(x.Value, Root)))
                .Where(x => x.Schema.GetString("x-widget") != "hidden")
                .OrderBy(x => int.TryParse(x.Schema.GetString("x-order"), out var order) ? order : 0)
                .Select(x => new Property(x.Key, x.Raw, obj?[x.Key],
                    x.Schema.GetString("title") ?? (declared?.ContainsKey(x.Key) == true ? TextUtils.Humanize(x.Key) : x.Key),
                    JsonSchemas.WidgetOf(x.Schema, obj?[x.Key]) is "object" or "array" or "textarea",
                    required.Contains(x.Key), declared?.ContainsKey(x.Key) != true));
        }
    }

    Task SetVariant(int index)
    {
        variant = index;
        var next = JsonSchemas.Resolve(variants![index], Root);
        var to = JsonSchemas.BlankFor(next, Root);
        // Keep the values that both variants have
        if (to is JsonObject obj && Value is JsonObject current)
        {
            foreach (var key in obj.Select(x => x.Key).ToList())
            {
                if (JsonSchemas.Resolve(next["properties"]?[key], Root)["const"] == null && current[key] != null)
                    obj[key] = current[key].Clone();
            }
        }
        return SetValue(to);
    }
}
