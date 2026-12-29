using System.Collections;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;

namespace ServiceStack.Blazor.Components.Tailwind;

/// <summary>
/// Choose the row that a property references
/// </summary>
public partial class SchemaLookup : SchemaComponentBase
{
    [CascadingParameter] public SchemaModals? Modals { get; set; }
    [Parameter, EditorRequired] public SchemaProperty Property { get; set; } = default!;
    /// <summary>
    /// The values being edited, which are updated when the user chooses a row
    /// </summary>
    [Parameter, EditorRequired] public JsonObject Model { get; set; } = default!;
    [Parameter] public ResponseStatus? Status { get; set; }
    [Parameter] public string? Label { get; set; }
    [Parameter] public string? Help { get; set; }

    string? label;
    string? labelValue;
    string? loadError;
    AutoSchema? schema;
    Type? queryType;
    string value => Model[Property.Name].ToText() ?? "";

    protected override async Task OnParametersSetAsync()
    {
        await base.OnParametersSetAsync();
        if (labelValue == value)
            return;
        labelValue = value;
        label = null;
        if (value != "" && Property.Ref is { RefId: { } refId, RefLabel: { } refLabel })
            label = await LoadLabelAsync(refId, refLabel);
    }

    async Task<string?> LoadLabelAsync(string refId, string refLabel)
    {
        // The Id is shown if the user can't access what it references
        if (!await LoadSchemaAsync())
            return null;
        var request = queryType!.CreateInstance<QueryBase>();
        request.Take = 1;
        request.QueryParams = new() { [refId] = value };
        var api = await SendAsync(request, new SchemaRequest(new(), new()));
        var rows = api.Response?.ToObjectDictionary().GetIgnoreCase("Results") as IEnumerable;
        return rows?.Cast<object>().FirstOrDefault() is { } row ? GetValue(row, refLabel) : null;
    }

    async Task<bool> LoadSchemaAsync()
    {
        if (queryType != null)
            return true;
        var api = await LoadAutoSchemaAsync(Property.Ref!.Model);
        schema = api.Response;
        queryType = schema?.Query?.Request is { } name ? Apis.Find(name) : null;
        return queryType != null;
    }

    async Task Open()
    {
        loadError = null;
        var modelType = await LoadSchemaAsync()
            ? queryType!.GetTypeWithGenericInterfaceOf(typeof(IReturn<>))?.GetGenericArguments()[0].GetGenericArguments().FirstOrDefault()
            : null;
        if (modelType == null || Modals == null)
        {
            loadError = $"You don't have access to {Property.Ref!.Model}";
            return;
        }

        // Start with the Id and label that identifies the row
        var names = schema!.Row?.Properties.Where(x => !x.IsHiddenColumn).Select(x => x.Name).ToList() ?? new();
        var first = new[] { Property.Ref!.RefId, Property.Ref.RefLabel }.Where(x => names.Contains(x)).ToList();
        var parameters = new Dictionary<string, object>
        {
            [nameof(SchemaLookupPicker<object>.Schema)] = schema,
            [nameof(SchemaLookupPicker<object>.QueryType)] = queryType!,
            [nameof(SchemaLookupPicker<object>.SelectedColumns)] = first.Union(names).ToList(),
            [nameof(SchemaLookupPicker<object>.Selected)] = (Func<object, Task>)(row => InvokeAsync(() => Select(row))),
        };
        Modals.Open($"Select {Property.Ref.Model}", builder =>
        {
            builder.OpenComponent<DynamicComponent>(0);
            builder.AddAttribute(1, nameof(DynamicComponent.Type), typeof(SchemaLookupPicker<>).MakeGenericType(modelType));
            builder.AddAttribute(2, nameof(DynamicComponent.Parameters), parameters);
            builder.CloseComponent();
        });
    }

    void Select(object row)
    {
        var refInfo = Property.Ref!;
        var id = row.ToObjectDictionary().GetIgnoreCase(refInfo.RefId);
        Model[Property.Name] = Property.IsNumber ? JsonNode.Parse(id.ConvertTo<string>()) : JsonValue.Create(id.ConvertTo<string>());
        labelValue = value;
        label = GetValue(row, refInfo.RefLabel);
        Modals!.Close();
        StateHasChanged();
    }

    static string? GetValue(object row, string? name) => name == null ? null : row.ToObjectDictionary().GetIgnoreCase(name)?.ConvertTo<string>();

    void Clear()
    {
        Model[Property.Name] = null;
        labelValue = "";
        label = null;
    }
}
