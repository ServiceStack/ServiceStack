using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace ServiceStack.Blazor.Components.Tailwind;

/// <summary>
/// A form to call any API, that's generated from the schema of its Request DTO
/// </summary>
public partial class AutoForm<Request, Response> : SchemaComponentBase where Request : class
{
    /// <summary>
    /// The initial values of the form
    /// </summary>
    [Parameter] public Request? Model { get; set; }
    /// <summary>
    /// After the API was called successfully
    /// </summary>
    [Parameter] public EventCallback<Response> Success { get; set; }
    /// <summary>
    /// After the API failed. The errors are also shown in the form
    /// </summary>
    [Parameter] public EventCallback<ResponseStatus> Error { get; set; }
    [Parameter] public bool ShowTitle { get; set; } = true;
    [Parameter] public string? Title { get; set; }
    [Parameter] public string? SubmitLabel { get; set; }
    /// <summary>
    /// Clear the form after the API was called successfully
    /// </summary>
    [Parameter] public bool ResetOnSuccess { get; set; }
    /// <summary>
    /// Buttons to show before the submit button
    /// </summary>
    [Parameter] public RenderFragment? Buttons { get; set; }
    [Parameter] public string FormClass { get; set; } = "bg-white dark:bg-black shadow sm:rounded-lg border border-gray-200 dark:border-gray-700";
    [Parameter] public string FieldClass { get; set; } = SchemaFormFields.DefaultFieldClass;

    ApiSchema? schema;
    JsonObject data = new();
    Dictionary<string, InputFileChangeEventArgs> files = new();
    ResponseStatus? loadError;
    ResponseStatus? status;
    bool saving;

    protected override async Task OnInitializedAsync()
    {
        await base.OnInitializedAsync();
        if (typeof(IComponent).IsAssignableFrom(typeof(Request)))
        {
            loadError = new ResponseStatus("InvalidRequest", $"{typeof(Request).FullName} is a component, not a Request DTO. " +
                "Rename the page or use the full name of the Request DTO, e.g. Request=\"MyApp.ServiceModel." + typeof(Request).Name + "\"");
            return;
        }
        Apis.Load(typeof(Request).Assembly);
        var api = await LoadApiSchemaAsync(typeof(Request).Name);
        loadError = api.Error;
        schema = api.Response;
        Reset();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);
        if (firstRender && await LoadTimeZoneAsync() && Model != null)
        {
            Reset();
            StateHasChanged();
        }
    }

    /// <summary>
    /// Change the form back to its initial values
    /// </summary>
    public void Reset()
    {
        if (schema == null)
            return;
        data = SchemaForms.ToDefaults(schema);
        foreach (var (name, value) in SchemaForms.ToFormData(schema, Model, TimeZone))
            data[name] = value.Clone();
        files = new();
        status = null;
    }

    async Task SubmitAsync()
    {
        if (saving)
            return;
        saving = true;
        status = null;
        ApiResult<Response> api;
        try
        {
            var values = SchemaForms.CreateRequest(schema!, data, TimeZone, Model);
            foreach (var name in files.Keys)
                values.Body.Remove(name);
            api = await SendAsync<Response>(values.ToDto(typeof(Request)), values, files);
        }
        catch (Exception e)
        {
            api = ApiResult.CreateError<Response>(SchemaForms.ToStatus(e));
        }
        finally
        {
            saving = false;
        }

        if (api.Error != null)
        {
            status = api.Error;
            await Error.InvokeAsync(api.Error);
            return;
        }
        if (ResetOnSuccess)
            Reset();
        await Success.InvokeAsync(api.Response);
    }
}
