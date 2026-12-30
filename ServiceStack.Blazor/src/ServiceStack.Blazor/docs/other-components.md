# Other Components

### FileUpload<TReq>

A FileUpload UI component that integrates with the FileUploadFeature.

```csharp
TReq Request  // required
string FilePropertyName
EventCallback OnUploadStarted
EventCallback OnUploadComplete
```

### QueryPrefs

```csharp
ApiPrefs Prefs  // required. default: new()
List<MetadataPropertyType> Columns  // required. default: new()
bool Show  // required
string Id  // default: "query-prefs"
EventCallback Done
EventCallback<ApiPrefs> Save
```

### SchemaLookup

Choose the row that a property references

```csharp
SchemaProperty Property  // required
JsonObject Model  // required. The values being edited, which are updated when the user chooses a row
ResponseStatus? Status
string? Label
string? Help
```

### SchemaResults<Model>

A grid of results from an AutoQuery API with paging, sorting, filters and preferences, that's generated from its schema

```csharp
AutoSchema Schema  // required
Type QueryType  // required. The AutoQuery API to call
SchemaQuery Query  // default: new(). The filters, sort order and page to show
EventCallback<SchemaQuery> QueryChanged
int Take  // default: ApiPrefs.DefaultTake. Rows per page, until the user chooses their own in Query Preferences
string PrefsKey  // default: "auto:prefs:" + typeof(Model).Name. Where the user's Query Preferences are saved
bool ShowPreferences  // default: true
List<string>? SelectedColumns  // The columns to show, in order
RenderFragment? Columns  // Only show these columns
RenderFragment? Toolbar
bool ShowDownloadCsv  // Show a button to download all matching rows
bool ShowCopyApiUrl  // Show a button to copy the URL of the API request
string ToolbarButtonClass  // default: CssUtils.Tailwind.ToolbarButtonClass
EventCallback<Model> RowSelected
EventCallback<List<Model>> Loaded
TimeZoneInfo? UserTimeZone
List<AutoQueryConvention> FilterDefinitions  // default: BlazorConfig.Instance.DefaultFilters
Func<MouseEventArgs, DOMRect>? FiltersTopLeftResolver
```
