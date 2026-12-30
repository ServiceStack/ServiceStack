# DataGrid Component

`DataGrid` renders any typed collection:

```razor
<DataGrid Model="Track" Items=@Track.Results />
```

## Table Styles

Combine `TableStyle` flags to change its appearance:

```razor
<DataGrid Model="Track" Items=@Track.Results TableStyle="TableStyle.VerticalLines" />

<DataGrid Model="Track" Items=@Track.Results TableStyle="TableStyle.WhiteBackground" />

<DataGrid Model="Track" Items=@Track.Results
          TableStyle="TableStyle.UppercaseHeadings | TableStyle.FullWidth | TableStyle.VerticalLines" />
```

| Style | Description |
|---|---|
| `StripedRows` | Alternate the background of each row (default) |
| `VerticalLines` | Lines between columns |
| `WhiteBackground` | No background |
| `UppercaseHeadings` | Uppercase headings |
| `FullWidth` | Without a border or rounded corners |
| `Simple` | No styles |

## Custom Columns

Use `<Column>` to choose which columns to display, in order, with their title and format:

```razor
<DataGrid Items=@forecasts class="max-w-screen-md" TableStyle="TableStyle.StripedRows | TableStyle.UppercaseHeadings">
    <Column Field="(WeatherForecast x) => x.Date" Format="dd/MM/yyyy" />
    <Column Title="Temp. (C)" Field="(WeatherForecast x) => x.TemperatureC" />
    <Column Title="Temp. (F)" Field="(WeatherForecast x) => x.TemperatureF" />
    <Column Field="(WeatherForecast x) => x.Summary" />
</DataGrid>

@code {
    List<WeatherForecast> forecasts = [
        new() { Date = new DateTime(2027, 5, 6), TemperatureC = 1, Summary = "Freezing" },
        new() { Date = new DateTime(2027, 5, 7), TemperatureC = 14, Summary = "Bracing" },
        new() { Date = new DateTime(2027, 5, 8), TemperatureC = 23, Summary = "Balmy" },
        new() { Date = new DateTime(2027, 5, 9), TemperatureC = -2, Summary = "Chilly" },
    ];
}
```

## Templates and Selection

Use `<Template>` to render a cell and `<Header>` its heading. `AllowSelection` lets users select a row:

```razor
<DataGrid Model="Track" Items=@Track.Results AllowSelection="true" RowSelected="x => selected = x">
    <Column Field="(Track x) => x.Name" />
    <Column Field="(Track x) => x.Artist" />
    <Column Field="(Track x) => x.Album">
        <Template>
            <i>@context.Album</i>
        </Template>
    </Column>
    <Column Field="(Track x) => x.Year" VisibleFrom="Breakpoint.Medium" />
</DataGrid>

<p class="mt-4">Selected: @(selected?.Name ?? "none")</p>

@code {
    Track? selected;
}
```

### Column Parameters

| Parameter | Description |
|---|---|
| `Field` | The property to display |
| `Title` | The column's heading |
| `Format` | A .NET format string, e.g. `C` or `dd/MM/yyyy` |
| `Formatter` | A function that converts the value to a string |
| `Template`, `Header` | Content of the cell and heading |
| `VisibleFrom` | The smallest screen size it's visible from, e.g. `Breakpoint.Large` |
| `AllowFiltering` | Set to `false` to disable filtering and sorting |
| `class`, `HeaderClass` | Classes to add to the cell and heading |

### DataGrid Parameters

| Parameter | Description |
|---|---|
| `Items` | The rows |
| `SelectedColumns` | Names of the columns to show |
| `AllowSelection`, `RowSelected` | Let users select a row, and handle the selected row |
| `AllowFiltering`, `FiltersChanged` | Show filters in each heading, and handle their changes |
| `HeaderSelected` | Called with the column when its heading is selected |
| `RowClass` | A function that returns the classes of a row |
| `MaxFieldLength` | Truncate values longer than this |

### Keyboard

| Key | Action |
|---|---|
| `Tab` | Move between headings and rows |
| `Enter` or `Space` on a heading | Open its sort and filter options |
| `Enter` on a row | Select it |

## AutoQueryGrid

To query, create, update and delete data from your APIs use [AutoQuerySchema](json-schema.md#autoqueryschema) or [AutoQueryGrid](autoquerygrid.md).

<!-- API reference, generated from the source by scripts/docs.mjs -->

## API Reference

### DataGrid<Model>

Display a typed .NET Collection

```csharp
string Id  // default: "DataGrid." + typeof(Model).Name
RenderFragment<Column<Model>> Columns
List<AutoQueryConvention> FilterDefinitions  // default: BlazorConfig.Instance.DefaultFilters
ICollection<Model> Items  // default: new List<Model>()
RenderFragment ChildContent
Func<Model, int, string> RowClass
bool AllowSelection
bool AllowFiltering
EventCallback<Column<Model>> HeaderSelected
EventCallback<Model?> RowSelected
TableStyle TableStyle
string GridClass  // default: CssDefaults.Grid.GetGridClass()
string Grid2Class  // default: CssDefaults.Grid.GetGrid2Class()
string Grid3Class  // default: CssDefaults.Grid.GetGrid3Class()
string Grid4Class  // default: CssDefaults.Grid.GetGrid4Class()
string TableClass  // default: CssDefaults.Grid.GetTableClass()
string TableHeadClass  // default: CssDefaults.Grid.GetTableHeadClass()
string TableHeaderRowClass  // default: CssDefaults.Grid.GetTableHeaderRowClass()
string TableHeaderCellClass  // default: CssDefaults.Grid.GetTableHeaderCellClass()
string TableBodyClass  // default: CssDefaults.Grid.GetTableBodyClass()
List<string>? SelectedColumns
Func<MouseEventArgs, DOMRect>? FiltersTopLeftResolver
int MaxFieldLength  // default: BlazorConfig.Instance.MaxFieldLength
Func<Column<Model>, ColumnSettings>? ColumnSettings  // Get the filters and sort order of columns from here, instead of saving them in Local Storage
EventCallback<Column<Model>> ColumnSettingsChanged  // When the user changes the filters or sort order of a column, when using ColumnSettings
Func<object, FormatInfo?, string?>? ValueFormatter  // Format the values of columns without their own Format. Return null to use the default format
EventCallback StateChanged
EventCallback<string> PropertyChanged
EventCallback<List<Filter>> FiltersChanged
```

### Column<Model>

```csharp
Expression<Func<Model, object>>? Field
string? FieldName
string? HeaderClass
Breakpoint? HeaderBreakpoint
string? CellClass
string? Title
string? Format
bool AllowFiltering  // default: true
Func<object, string>? Formatter
Breakpoint? VisibleFrom
ColumnSettings Settings  // default: new()
RenderFragment? Header
RenderFragment<Model>? Template
```
