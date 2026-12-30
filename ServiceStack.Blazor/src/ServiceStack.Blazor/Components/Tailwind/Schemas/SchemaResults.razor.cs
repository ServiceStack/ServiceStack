using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace ServiceStack.Blazor.Components.Tailwind;

/// <summary>
/// A grid of results from an AutoQuery API with paging, sorting, filters and preferences, that's generated from its schema
/// </summary>
/// <typeparam name="Model">The type of the results</typeparam>
public partial class SchemaResults<Model> : SchemaComponentBase
{
    [Inject] public LocalStorage LocalStorage { get; set; } = default!;
    [Inject] public NavigationManager NavigationManager { get; set; } = default!;

    [Parameter, EditorRequired] public AutoSchema Schema { get; set; } = default!;
    /// <summary>
    /// The AutoQuery API to call
    /// </summary>
    [Parameter, EditorRequired] public Type QueryType { get; set; } = default!;
    /// <summary>
    /// The filters, sort order and page to show
    /// </summary>
    [Parameter] public SchemaQuery Query { get; set; } = new();
    [Parameter] public EventCallback<SchemaQuery> QueryChanged { get; set; }
    /// <summary>
    /// Rows per page, until the user chooses their own in Query Preferences
    /// </summary>
    [Parameter] public int Take { get; set; } = ApiPrefs.DefaultTake;
    /// <summary>
    /// Where the user's Query Preferences are saved
    /// </summary>
    [Parameter] public string PrefsKey { get; set; } = "auto:prefs:" + typeof(Model).Name;
    [Parameter] public bool ShowPreferences { get; set; } = true;
    /// <summary>
    /// The columns to show, in order
    /// </summary>
    [Parameter] public List<string>? SelectedColumns { get; set; }
    /// <summary>
    /// Only show these columns
    /// </summary>
    [Parameter] public RenderFragment? Columns { get; set; }
    [Parameter] public RenderFragment? Toolbar { get; set; }
    /// <summary>
    /// Show a button to download all matching rows
    /// </summary>
    [Parameter] public bool ShowDownloadCsv { get; set; }
    /// <summary>
    /// Show a button to copy the URL of the API request
    /// </summary>
    [Parameter] public bool ShowCopyApiUrl { get; set; }
    [Parameter] public string ToolbarButtonClass { get; set; } = CssUtils.Tailwind.ToolbarButtonClass;
    [Parameter] public EventCallback<Model> RowSelected { get; set; }
    [Parameter] public EventCallback<List<Model>> Loaded { get; set; }
    [Parameter] public TimeZoneInfo? UserTimeZone { get; set; }
    [Parameter] public List<AutoQueryConvention> FilterDefinitions { get; set; } = BlazorConfig.Instance.DefaultFilters;
    [Parameter] public Func<MouseEventArgs, DOMRect>? FiltersTopLeftResolver { get; set; }

    public List<Model> Rows { get; private set; } = new();

    DataGrid<Model>? grid;
    ApiPrefs prefs = new() { Take = 0 };
    List<string> columnNames = new();
    ResponseStatus? error;
    int total;
    bool loaded;
    bool showPrefs;
    bool copied;
    string? lastQuery;

    int take => prefs.Take > 0 ? prefs.Take : Take;
    bool canPrev => Query.Skip > 0;
    bool canNext => Query.Skip + take < total;

    static string ButtonClass(bool enabled) => "px-0.5 " + (enabled
        ? "text-gray-700 dark:text-gray-300 hover:text-indigo-600 dark:hover:text-indigo-400"
        : "text-gray-400 dark:text-gray-500 cursor-not-allowed");

    string TitleOf(string column) => Schema.Row?.Property(column)?.Title ?? column;
    bool IsValueless(string rule) => FilterDefinitions.Any(x => x.Name == rule && x.ValueType == "none");
    string? FormatValue(object value, FormatInfo? format) => SchemaFormats.Format(value, format, UserTimeZone ?? TimeZone);

    List<MetadataPropertyType> PrefsColumns => (grid?.GetColumns().Select(x => x.Name) ?? columnNames)
        .Select(x => new MetadataPropertyType { Name = x }).ToList();

    protected override async Task OnParametersSetAsync()
    {
        await base.OnParametersSetAsync();
        columnNames = GetColumnNames();
        if (lastQuery != Query.ToKey())
            await ReloadAsync();
    }

    List<string> GetColumnNames()
    {
        var properties = TypeProperties<Model>.Instance.PublicPropertyInfos;
        string? PropertyName(string name) => properties.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Name;
        // Columns are always given to filter with, even when the grid has its own
        var names = SelectedColumns?.Count > 0 && Columns == null
            ? SelectedColumns
            : Schema.Row?.Properties.Where(x => !x.IsHiddenColumn).Select(x => x.Name) ?? properties.Select(x => x.Name);
        // IQueryDb<From,Into> results can have properties that aren't in the schema of its table
        if (names != SelectedColumns && Schema.Row != null && Schema.ViewModel == null && !typeof(Model).Name.Equals(Schema.Name, StringComparison.OrdinalIgnoreCase))
            names = names.Concat(properties.Where(x => Schema.Row.Property(x.Name) == null).Select(x => x.Name));
        return names.Select(PropertyName).Where(x => x != null).Select(x => x!).ToList();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);
        if (!firstRender)
            return;
        // Local Storage and the user's timezone aren't available when prerendering
        var saved = await LocalStorage.GetItemAsync<ApiPrefs>(PrefsKey);
        var reload = saved != null && saved.Take != take;
        if (saved != null)
            prefs = saved;
        if (UserTimeZone == null)
            await LoadTimeZoneAsync();
        if (reload)
            await ReloadAsync();
        StateHasChanged();
    }

    async Task SavePrefs(ApiPrefs value)
    {
        showPrefs = false;
        prefs = value;
        await LocalStorage.SetItemAsync(PrefsKey, prefs);
        // The page that was open may not start at the same row
        if (Query.Skip % take != 0)
            await SkipTo(Query.Skip / take * take);
        else
            await ReloadAsync();
    }

    /// <summary>
    /// Refresh the rows, e.g. after they've been changed
    /// </summary>
    public async Task ReloadAsync()
    {
        var query = lastQuery = Query.ToKey();
        var api = await QueryAsync(Query, take);
        // The user has since moved to a different page
        if (query != lastQuery)
            return;
        error = api.Error;
        Rows = api.Response?.Results ?? new();
        total = Math.Max(api.Response?.Total ?? 0, Rows.Count > 0 ? Query.Skip + Rows.Count : 0);
        loaded = true;
        await Loaded.InvokeAsync(Rows);
        StateHasChanged();
    }

    /// <summary>
    /// Call the AutoQuery API
    /// </summary>
    public async Task<ApiResult<QueryResponse<Model>>> QueryAsync(SchemaQuery query, int take)
    {
        try
        {
            var request = QueryType.CreateInstance<QueryBase>();
            request.Skip = query.Skip;
            request.Take = take;
            request.Include = "Total";
            if (query.OrderBy != "")
                request.OrderBy = query.OrderBy;

            var queryParams = new Dictionary<string, string>();
            var requestProps = SchemaQuery.RequestProperties(QueryType);
            foreach (var (key, value) in query.Filters)
            {
                var prop = requestProps.FirstOrDefault(x => x.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
                if (prop != null)
                    prop.SetValue(request, value.ConvertTo(prop.PropertyType));
                else
                    queryParams[key] = value;
            }
            if (queryParams.Count > 0)
                request.QueryParams = queryParams;
            return await ApiAsync((IReturn<QueryResponse<Model>>)request);
        }
        catch (Exception e)
        {
            return ApiResult.CreateError<QueryResponse<Model>>(e);
        }
    }

    /// <summary>
    /// The URL to call the AutoQuery API with the current filters and sort order, for the current page or for all rows in CSV
    /// </summary>
    public string CreateApiUrl(bool csv = false)
    {
        // In process APIs are in the same App
        var baseUrl = UseGateway && !OperatingSystem.IsBrowser() ? NavigationManager.BaseUri : Client.BaseUri;
        var url = baseUrl.CombineWith(QueryType.ToApiUrl());
        foreach (var (key, value) in Query.Filters)
            url = url.AddQueryParam(key, value);
        if (Query.OrderBy != "")
            url = url.AddQueryParam("orderBy", Query.OrderBy);
        return csv
            ? url.AddQueryParam("format", "csv")
            : url.AddQueryParam("skip", Query.Skip).AddQueryParam("take", take).AddQueryParam("include", "total");
    }

    async Task CopyApiUrlAsync()
    {
        try
        {
            await JS.InvokeVoidAsync("navigator.clipboard.writeText", CreateApiUrl());
        }
        catch (JSException e)
        {
            // Browsers only allow it on secure pages
            BlazorUtils.LogError(e, "Could not copy API URL: {0}", e.Message);
            return;
        }
        copied = true;
        StateHasChanged();
        await Task.Delay(3000);
        copied = false;
    }

    async Task SetQuery(SchemaQuery query)
    {
        Query = query;
        if (QueryChanged.HasDelegate)
            await QueryChanged.InvokeAsync(query);
        else
            await ReloadAsync();
    }

    Task SkipTo(int skip) => SetQuery(new() { Filters = Query.Filters, OrderBy = Query.OrderBy, Skip = Math.Max(0, skip) });
    Task ClearFilters() => SetQuery(new() { OrderBy = Query.OrderBy });
    Task RemoveFilter(string key) => SetQuery(new()
    {
        Filters = Query.Filters.Where(x => x.Key != key).ToDictionary(x => x.Key, x => x.Value),
        OrderBy = Query.OrderBy,
    });

    ColumnSettings GetSettings(Column<Model> column) => Query.GetSettings(column.Name, column.FieldType.IsEnum, FilterDefinitions);
    Task OnSettingsChanged(Column<Model> column) => SetQuery(Query.WithSettings(column.Name, column.Settings, FilterDefinitions));

    async Task OnRowSelected(Model? row)
    {
        if (row == null)
            return;
        // Rows are opened, not left selected
        await grid!.SetSelectedItem(default);
        await RowSelected.InvokeAsync(row);
    }
}
