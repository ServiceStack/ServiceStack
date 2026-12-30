using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;

namespace ServiceStack.Blazor.Components.Tailwind;

/// <summary>
/// The row and API that was used to save it
/// </summary>
/// <param name="IsNew">Whether the row was created</param>
/// <param name="Request">The Request DTO that was sent</param>
/// <param name="Response">The API Response</param>
/// <param name="Row">The row before it was updated, null for new rows</param>
public record SavedRow<Model>(bool IsNew, object Request, object? Response, Model? Row);

/// <summary>
/// A CRUD UI for a Data Model with only the AutoQuery APIs the user can access. Unlike AutoQueryGrid it uses the schema of
/// each Data Model, so doesn't need to load the App's metadata.
/// The filters, sort order, page and form that's open are kept in the URL, so they can be linked to
/// </summary>
/// <typeparam name="Model">The Data Model, or the type of the results for IQueryDb&lt;From,Into&gt; APIs</typeparam>
public partial class AutoQuerySchema<Model> : SchemaComponentBase, IDisposable
{
    [Inject] public NavigationManager NavigationManager { get; set; } = default!;

    /// <summary>
    /// The APIs to use, for Data Models with several of the same kind, e.g. Apis.AutoQuery&lt;QueryBookings,CreateBooking&gt;()
    /// </summary>
    [Parameter] public Apis? Apis { get; set; }
    /// <summary>
    /// Identifies the user's preferences for this grid
    /// </summary>
    [Parameter] public string Id { get; set; } = typeof(Model).Name;
    /// <summary>
    /// The names of the columns to show, in order
    /// </summary>
    [Parameter] public List<string>? SelectedColumns { get; set; }
    /// <summary>
    /// Only show these columns
    /// </summary>
    [Parameter] public RenderFragment? Columns { get; set; }
    [Parameter] public RenderFragment? ToolbarButtons { get; set; }
    /// <summary>
    /// Show a button to download all matching rows
    /// </summary>
    [Parameter] public bool ShowDownloadCsv { get; set; } = true;
    /// <summary>
    /// Show a button to copy the URL of the API request
    /// </summary>
    [Parameter] public bool ShowCopyApiUrl { get; set; } = true;
    /// <summary>
    /// Rows per page, until the user chooses their own in Query Preferences
    /// </summary>
    [Parameter] public int Take { get; set; } = ApiPrefs.DefaultTake;
    [Parameter] public string ModalSizeClass { get; set; } = "sm:max-w-3xl 3xl:max-w-6xl sm:w-full";
    [Parameter] public string FieldClass { get; set; } = SchemaFormFields.DefaultFieldClass;
    /// <summary>
    /// After a row is created or updated
    /// </summary>
    [Parameter] public EventCallback<SavedRow<Model>> Save { get; set; }
    /// <summary>
    /// After a row is deleted
    /// </summary>
    [Parameter] public EventCallback<Model> Delete { get; set; }

    class Form
    {
        public bool IsNew { get; init; }
        public ApiSchema Schema { get; init; } = default!;
        public Model? Row { get; init; }
        public string? Key { get; init; }
        JsonObject data = new();
        string initial = "";
        public JsonObject Data
        {
            get => data;
            set => (data, initial) = (value, StateOf(value));
        }
        public bool IsChanged => Files.Count > 0 || StateOf(data) != initial;
        /// Whether the user is being asked to discard their changes
        public bool ConfirmDiscard { get; set; }

        // Inputs can use different values when they're empty
        static string StateOf(JsonObject data) => string.Join('\n', data
            .Select(x => (x.Key, Value: x.Value is JsonValue value ? value.ToString() : x.Value?.ToJsonString()))
            .Where(x => x.Value is not (null or "" or "false" or "[]" or "{}"))
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => $"{x.Key}={x.Value}"));
        public Dictionary<string, InputFileChangeEventArgs> Files { get; } = new();
        public ResponseStatus? Status { get; set; }
    }

    // The query string params that aren't filters
    const string Skip = "skip", OrderBy = "orderBy", New = "new", Edit = "edit";

    AutoSchema? schema;
    Type? queryType;
    ResponseStatus? error;
    SchemaQuery query = new();
    SchemaResults<Model>? results;
    Form? form;
    bool saving;
    string? loadedKey;

    protected override void OnInitialized()
    {
        base.OnInitialized();
        NavigationManager.LocationChanged += OnLocationChanged;
    }

    public void Dispose() => NavigationManager.LocationChanged -= OnLocationChanged;

    void OnLocationChanged(object? sender, LocationChangedEventArgs e) => InvokeAsync(async () =>
    {
        // The user could be leaving the page
        if (schema == null || new Uri(e.Location).AbsolutePath != path)
            return;
        await ReadUrlAsync();
        StateHasChanged();
    });

    string? path;

    protected override async Task OnParametersSetAsync()
    {
        await base.OnParametersSetAsync();
        path ??= new Uri(NavigationManager.Uri).AbsolutePath;
        var key = $"{User.GetUserId()}|{string.Join(',', ApiTypes.Select(x => x.Name))}";
        if (key != loadedKey)
        {
            loadedKey = key;
            await LoadAsync();
        }
        if (schema != null && new Uri(NavigationManager.Uri).AbsolutePath == path)
            await ReadUrlAsync();
    }

    IEnumerable<Type> ApiTypes => new[] { Apis?.QueryInto ?? Apis?.Query, Apis?.Create, Apis?.Update, Apis?.Patch, Apis?.Delete }
        .Where(x => x != null).Select(x => x!);

    async Task LoadAsync()
    {
        Apis.Load(typeof(Model).Assembly);
        error = null;
        var api = await LoadAutoSchemaAsync((Apis?.QueryInto ?? Apis?.Query ?? typeof(Model)).Name);
        var loaded = api.Response;
        error = api.Error;
        if (loaded != null && Apis != null)
        {
            var apis = new List<ApiSchema>();
            foreach (var type in ApiTypes)
            {
                var apiSchema = await LoadApiSchemaAsync(type.Name);
                if (apiSchema.Error != null)
                    error = apiSchema.Error;
                else if (CanAccess(apiSchema.Response!.OperationType))
                    apis.Add(apiSchema.Response);
            }
            loaded.UseApis(apis);
        }

        queryType = loaded?.Query?.Request is { } name ? Apis.Find(name) : null;
        if (error == null && queryType == null)
            error = new ResponseStatus("NotFound", loaded?.Query == null
                ? $"You don't have access to an AutoQuery API for {typeof(Model).Name}"
                : $"Could not find {loaded.Query.Request} in {typeof(Model).Assembly.GetName().Name}");
        schema = error == null ? loaded : null;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);
        if (!firstRender || !await LoadTimeZoneAsync())
            return;
        if (form is { Row: not null })
            form.Data = SchemaForms.ToFormData(form.Schema, form.Row, TimeZone);
        StateHasChanged();
    }

    // --- URL ---

    async Task ReadUrlAsync()
    {
        var filters = new Dictionary<string, string>();
        var columns = schema!.Row?.Properties.Select(x => x.Name).ToList() ?? new();
        var requestProps = SchemaQuery.RequestProperties(queryType!).Select(x => x.Name).ToList();
        var queryString = NavigationManager.QueryString();
        foreach (var key in queryString.AllKeys)
        {
            // Pages can have their own params
            if (key != null && !string.IsNullOrEmpty(queryString[key]) && key is not (Skip or OrderBy or New or Edit)
                && (SchemaQuery.Describe(key, columns, BlazorConfig.Instance.DefaultFilters) != null || requestProps.Contains(key, StringComparer.OrdinalIgnoreCase)))
                filters[key] = queryString[key]!;
        }
        var next = new SchemaQuery
        {
            Filters = filters,
            OrderBy = queryString[OrderBy] ?? "",
            Skip = int.TryParse(queryString[Skip], out var skip) ? Math.Max(0, skip) : 0,
        };
        if (next.ToKey() != query.ToKey())
            query = next;

        await OpenFormAsync(queryString[New] != null, queryString[Edit]);
    }

    async Task OpenFormAsync(bool isNew, string? editKey)
    {
        if (isNew && schema!.Create != null)
        {
            // Don't lose what's been entered
            if (form is not { IsNew: true })
                form = new Form { IsNew = true, Schema = schema.Create, Data = SchemaForms.ToDefaults(schema.Create) };
        }
        else if (!isNew && editKey != null && schema!.Update != null)
        {
            if (form?.Key == editKey)
                return;
            var row = results != null ? results.Rows.FirstOrDefault(x => KeyOf(x) == editKey) : default;
            if (row == null)
                row = await LoadRowAsync(editKey);
            form = row == null ? null : new Form
            {
                Schema = schema.Update, Row = row, Key = editKey, Data = SchemaForms.ToFormData(schema.Update, row, TimeZone),
            };
        }
        else form = null;
    }

    async Task<Model?> LoadRowAsync(string key)
    {
        var request = queryType!.CreateInstance<QueryBase>();
        request.Take = 1;
        request.QueryParams = new() { [schema!.PrimaryKey] = key };
        var api = await ApiAsync((IReturn<QueryResponse<Model>>)request);
        var rows = api.Response?.Results;
        return rows is { Count: > 0 } && KeyOf(rows[0]) == key ? rows[0] : default;
    }

    string? KeyOf(Model? row) => row == null ? null
        : TypeProperties<Model>.GetAccessor(schema!.PrimaryKey)?.PublicGetter(row)?.ConvertTo<string>();

    void Navigate(params (string Name, object? Value)[] changes) =>
        NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameters(changes.ToDictionary(x => x.Name, x => x.Value)));

    void OnQueryChanged(SchemaQuery next)
    {
        var changes = query.Filters.Keys.ToDictionary(x => x, x => (object?)null, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in next.Filters)
            changes[key] = value;
        changes[OrderBy] = next.OrderBy == "" ? null : next.OrderBy;
        changes[Skip] = next.Skip == 0 ? null : next.Skip;
        NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameters(changes));
    }

    void OnRowSelected(Model row)
    {
        if (KeyOf(row) is { } key)
            Navigate((Edit, key), (New, null));
    }

    /// Ask before losing changes when the dialog is closed without using its buttons
    void TryCloseForm()
    {
        if (form is { IsChanged: true } f)
            f.ConfirmDiscard = true;
        else
            CloseForm();
    }

    void CloseForm()
    {
        form = null;
        Navigate((Edit, null), (New, null));
    }

    // --- APIs ---

    async Task SubmitAsync()
    {
        if (saving || form is not { } f)
            return;
        var values = SchemaForms.CreateRequest(f.Schema, f.Data, TimeZone, f.Row, schema!.PrimaryKey);
        // Files replace the existing path
        foreach (var name in f.Files.Keys)
            values.Body.Remove(name);

        await ExecuteAsync(f, f.Schema, values, f.Files, api =>
            Save.InvokeAsync(new SavedRow<Model>(f.IsNew, api.Request, api.Response, f.Row)));
    }

    async Task DeleteAsync()
    {
        if (saving || form is not { Row: not null } f)
            return;
        var values = new SchemaRequest(SchemaForms.ToValues(schema!.Delete!, f.Row), new());
        await ExecuteAsync(f, schema.Delete!, values, null, _ => Delete.InvokeAsync(f.Row));
    }

    async Task ExecuteAsync(Form f, ApiSchema api, SchemaRequest values, Dictionary<string, InputFileChangeEventArgs>? files,
        Func<(object Request, object? Response), Task> done)
    {
        object request;
        saving = true;
        f.Status = null;
        StateHasChanged();
        ApiResult<object> result;
        try
        {
            var requestType = Apis.Find(api.Request!) ?? throw new NotSupportedException($"Could not find {api.Request}");
            request = values.ToDto(requestType);
            result = await SendAsync(request, values, files);
        }
        catch (Exception e)
        {
            f.Status = SchemaForms.ToStatus(e);
            return;
        }
        finally
        {
            saving = false;
        }

        if (result.Error != null)
        {
            f.Status = result.Error;
            return;
        }
        CloseForm();
        if (results != null)
            await results.ReloadAsync();
        await done((request, result.Response));
    }
}
