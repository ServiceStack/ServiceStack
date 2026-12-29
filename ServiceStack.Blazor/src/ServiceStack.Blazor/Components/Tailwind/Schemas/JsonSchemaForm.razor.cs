using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;

namespace ServiceStack.Blazor.Components.Tailwind;

/// <summary>
/// Edit any JSON value with a form generated from its JSON Schema
/// </summary>
public partial class JsonSchemaForm : UiComponentBase
{
    [Parameter, EditorRequired] public JsonObject Schema { get; set; } = default!;
    [Parameter] public JsonNode? Value { get; set; }
    [Parameter] public EventCallback<JsonNode?> ValueChanged { get; set; }
    /// <summary>
    /// Show these errors, instead of the ones from Validate()
    /// </summary>
    [Parameter] public ResponseStatus? Status { get; set; }
    [Parameter] public bool ReadOnly { get; set; }
    [Parameter] public bool ShowTitle { get; set; } = true;
    /// <summary>
    /// Show the form in a panel that can be collapsed
    /// </summary>
    [Parameter] public bool Wrapper { get; set; }

    JsonNode? root;
    JsonNode? lastValue;
    JsonObject? lastSchema;
    ResponseStatus? validateStatus;
    internal Dictionary<string, int> Names { get; private set; } = new();
    internal ResponseStatus? UseStatus => Status ?? validateStatus;
    bool IsArray => JsonSchemas.TypeOf(Schema) == "array";

    protected override void OnParametersSet()
    {
        base.OnParametersSet();
        if (!ReferenceEquals(lastSchema, Schema))
        {
            lastSchema = Schema;
            Names = JsonSchemas.CountNames(Schema, Schema);
        }
        // Keep changes when the parent renders again without a new value
        if (!ReferenceEquals(lastValue, Value))
            root = lastValue = Value;
    }

    async Task OnChanged(JsonNode? value)
    {
        root = value;
        if (validateStatus != null)
            Validate();
        await ValueChanged.InvokeAsync(value);
    }

    /// <summary>
    /// Validate the value and show its errors. Returns null if it's valid
    /// </summary>
    public ResponseStatus? Validate()
    {
        var errors = JsonSchemas.Validate(Schema, root, Schema);
        validateStatus = errors.Count == 0 ? null : new ResponseStatus
        {
            ErrorCode = "ValidationException",
            Message = errors.Count == 1 ? errors[0].Message : $"{errors.Count} fields need attention",
            Errors = errors,
        };
        StateHasChanged();
        return validateStatus;
    }

    // Errors that no field will show
    string? Summary
    {
        get
        {
            if (UseStatus is not { } status) return null;
            if (!(status.Errors?.Count > 0)) return status.Message ?? status.ErrorCode;
            var other = status.Errors.FirstOrDefault(x => JsonSchemas.NormalizePath(x.FieldName).LastRightPart('.') is var name
                && name != "" && !int.TryParse(name, out _) && !Names.ContainsKey(name));
            return other?.Message ?? other?.ErrorCode;
        }
    }
}
