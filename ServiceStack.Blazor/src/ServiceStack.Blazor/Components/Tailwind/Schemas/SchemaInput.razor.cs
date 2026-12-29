using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace ServiceStack.Blazor.Components.Tailwind;

/// <summary>
/// Renders the Input for a property in a schema
/// </summary>
public partial class SchemaInput : UiComponentBase
{
    [Parameter, EditorRequired] public SchemaProperty Property { get; set; } = default!;
    /// <summary>
    /// The values being edited, which are updated as the user changes them
    /// </summary>
    [Parameter, EditorRequired] public JsonObject Model { get; set; } = default!;
    [Parameter] public Dictionary<string, InputFileChangeEventArgs> Files { get; set; } = new();
    [Parameter] public ResponseStatus? Status { get; set; }
    [Parameter] public bool ReadOnly { get; set; }

    string Label => Property.Title + (Property.Required ? " *" : "");
    string Help => Property.Help ?? "";
    bool IsReadOnly => ReadOnly || Property.ReadOnly;

    List<KeyValuePair<string, string>> entries = new();
    List<UploadedFile>? uploadedFiles;
    JsonNode? complexValue;
    ResponseStatus? complexStatus;

    protected override void OnParametersSet()
    {
        base.OnParametersSet();
        entries = Property.Entries;
        uploadedFiles = Property.IsFile && Property.Multiple && Model[Property.Name] is JsonArray files
            ? files.Deserialize<List<UploadedFile>>(SchemaJson.Options)
            : null;

        if (Property.IsComplex || Property.Type == "array")
        {
            // Edits a copy, as opening the form adds empty values that shouldn't be saved unless the user changes it
            complexValue = Model[Property.Name].Clone();
            var errors = Status?.Errors?
                .Where(x => x.FieldName?.StartsWith(Property.Name, StringComparison.OrdinalIgnoreCase) == true)
                .Select(x => new ResponseError { ErrorCode = x.ErrorCode, FieldName = x.FieldName[Property.Name.Length..].TrimStart('.'), Message = x.Message })
                .ToList();
            complexStatus = errors?.Count > 0 ? new ResponseStatus { Errors = errors } : null;
        }
    }

    void OnComplexChanged(JsonNode? value)
    {
        complexValue = value;
        Model[Property.Name] = value.Clone();
    }

    // An empty value is needed to not choose anything
    KeyValuePair<string, string>[] SelectEntries => Property.Required && Text != ""
        ? entries.ToArray()
        : new[] { KeyValuePair.Create("", "") }.Concat(entries).ToArray();

    string InputType => Property switch
    {
        { IsNumber: true } => Html.Input.Types.Number,
        { IsTextarea: true } => Html.Input.Types.Textarea,
        { IsDateTime: true } => Html.Input.Types.DatetimeLocal,
        { Format: "date" } => Html.Input.Types.Date,
        { Format: "time" } => Html.Input.Types.Time,
        { Format: "email" } => Html.Input.Types.Email,
        { Format: "uri" } => Html.Input.Types.Url,
        { Widget: "password" or "color" or "tel" or "search" or "month" or "week" or "range" } => Property.Widget,
        _ => Html.Input.Types.Text,
    };

    string Text
    {
        get
        {
            var value = Model[Property.Name].ToText() ?? "";
            // Inputs without seconds are easier to use
            return Property.IsDateTime && value.Length > 16 ? value[..16] : value;
        }
        set => Model[Property.Name] = ToValue(value);
    }

    JsonNode? ToValue(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        if (Property.Type == "integer" && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
            return JsonValue.Create(integer);
        if (Property.IsNumber && decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var number))
            return JsonValue.Create(number);
        return JsonValue.Create(value);
    }

    bool Checked
    {
        get => Model[Property.Name].ToText() == "true";
        set => Model[Property.Name] = value;
    }

    // Tags are stored in a list or a string with commas
    List<string> Tags
    {
        get => Model[Property.Name] switch
        {
            JsonArray items => items.Select(x => x.ToText() ?? "").ToList(),
            { } value => value.ToText()!.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList(),
            null => new(),
        };
        set
        {
            if (Property.Type != "array")
            {
                Model[Property.Name] = value.Count > 0 ? string.Join(',', value) : null;
                return;
            }
            var isNumber = Property.Items.GetString("type") is "integer" or "number";
            Model[Property.Name] = new JsonArray(value
                .Select(x => isNumber && decimal.TryParse(x, NumberStyles.Any, CultureInfo.InvariantCulture, out var number)
                    ? (JsonNode?)JsonValue.Create(number)
                    : JsonValue.Create(x)).ToArray());
        }
    }

    Dictionary<string, object> Attributes
    {
        get
        {
            var to = new Dictionary<string, object>();
            foreach (var (name, attr) in new[] { ("minimum", "min"), ("maximum", "max"), ("minLength", "minlength"), ("maxLength", "maxlength"), ("pattern", "pattern") })
            {
                if (Property.Json.GetString(name) is { } value)
                    to[attr] = value;
            }
            if (Property.Json["ui"] is JsonObject ui)
            {
                foreach (var name in new[] { "min", "max", "step", "title", "size", "autocomplete" })
                {
                    if (ui.GetString(name) is { } value)
                        to[name] = value;
                }
                if (ui.GetString("disabled") == "true")
                    to["disabled"] = true;
            }
            if (Property.Type == "number")
                to.TryAdd("step", "any");
            if (IsReadOnly)
            {
                // Browsers ignore readonly in these inputs
                to[entries.Count > 0 || Property.Type == "boolean" ? "disabled" : "readonly"] = true;
            }
            // A required checkbox can only be submitted when it's checked
            if (Property.Required && Property.Type != "boolean")
                to["required"] = true;
            return to;
        }
    }
}
