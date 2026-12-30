# AutoQueryGrid Component

`AutoQueryGrid` creates a data management UI from your [AutoQuery](https://docs.servicestack.net/autoquery/) APIs, with filtering, sorting, paging, column preferences and exporting to Excel. It uses your App's metadata and has more options than [AutoQuerySchema](json-schema.md#autoqueryschema), which doesn't load the metadata.

## Read Only

Only specify the Query API for a **read-only** grid:

```razor
<AutoQueryGrid Model="Booking" Apis="Apis.AutoQuery<QueryBookings>()" />
```

## CRUD

Add the other AutoQuery CRUD APIs to also create, update and delete records:

```razor
<AutoQueryGrid Model="Booking" Apis="Apis.AutoQuery<QueryBookings,CreateBooking,UpdateBooking,DeleteBooking>()" />
```

Selecting a row opens its [Auto Form](autoform.md) in a panel:

## Custom Columns

Use `<Columns>` to choose which columns to display, how they're formatted and which screen sizes they're visible from:

```razor
<AutoQueryGrid Model="Booking" Apis="Apis.AutoQuery<QueryBookings,CreateBooking,UpdateBooking,DeleteBooking>()">
    <Columns>
        <Column Field="(Booking x) => x.Id" class="text-gray-900" />
        <Column Field="(Booking x) => x.Name" VisibleFrom="Breakpoint.Large" />
        <Column Field="(Booking x) => x.RoomType">
            <Header>
                <span class="hidden lg:inline">Room </span>Type
            </Header>
        </Column>
        <Column Field="(Booking x) => x.Cost" Format="C" />
        <Column Field="(Booking x) => x.BookingStartDate" Formatter="FormatDate">
            <Header>
                Start<span class="hidden lg:inline"> Date</span>
            </Header>
        </Column>
        <Column Title="Voucher" Field="(Booking x) => x.Discount">
            <Template>
                @if (context.Discount != null)
                {
                    <TextLink href=@($"/grid/coupons?Id={context.Discount.Id}")>@context.Discount.Description</TextLink>
                }
            </Template>
        </Column>
    </Columns>
</AutoQueryGrid>

@code {
    string FormatDate(object o) => o is DateTime d ? d.ToShortDateString() : "";
}
```

On small screens the `Name` column is hidden and the headings are shorter:

Filtering and sorting are disabled for complex type columns. Disable them for other columns with `AllowFiltering`:

```razor
<Column Field="(Contact x) => x.Phone" AllowFiltering="false" />
```

## Declarative Customizations

Columns can also be customized with [Format attributes](https://docs.servicestack.net/locode/formatters) on the Data Model:

```csharp
public class Contact
{
    [AutoIncrement]
    public int Id { get; set; }

    [Format(FormatMethods.IconRounded)]
    public string ProfileUrl { get; set; }

    [Format(FormatMethods.Currency)]
    public int? SalaryExpectation { get; set; }

    [Format(FormatMethods.LinkEmail, Options = 
        @"{target:'_self',subject:'New Job Opportunity',
           body:'We have an exciting new opportunity...', cls:'text-green-600'}")]
    public string Email { get; set; }

    [Format(FormatMethods.LinkPhone)]
    public string Phone { get; set; }
    //...
}
```

Whilst the `[Input]` and `[FieldCss]` attributes on the CRUD Request DTOs customize their form:

```csharp
public class UpdateContact : IPatchDb<Contact>, IReturn<Contact>
{
    public int Id { get; set; }

    [ValidateNotEmpty]
    public string? FirstName { get; set; }

    [Input(Type = "file"), UploadTo("profiles")]
    public string? ProfileUrl { get; set; }

    [Input(Type = "tag"), FieldCss(Field = "col-span-12")]
    public List<string>? Skills { get; set; }

    [Input(Type = "textarea")]
    [FieldCss(Field = "col-span-12 text-center", Input = "h-48", Label = "text-xl text-indigo-700")]
    public string? About { get; set; }
    //...
}
```

## Toolbar Buttons

Add your own buttons to the toolbar with `<ToolbarButtons>`:

```razor
<AutoQueryGrid Model="Booking" Apis="Apis.AutoQuery<QueryBookings>()">
    <ToolbarButtons>
        <SecondaryButton href="/reports" class="ml-2">Reports</SecondaryButton>
    </ToolbarButtons>
</AutoQueryGrid>
```

Built-in features can be removed by setting any of these to `false`: `ShowToolbar`, `ShowPreferences`, `ShowPagingNav`, `ShowPagingInfo`, `ShowRefresh`, `ShowDownloadCsv`, `ShowCopyApiUrl`, `ShowResetPreferences`, `ShowFiltersView` and `ShowNewItem`.

## Custom Create and Edit Forms

Replace the default forms with `<CreateForm>` and `<EditForm>`. Use `ConfigureQuery` to change each query, e.g. to only show the records of a tenant. Users can still query other records, so enforce who can access them in your APIs:

```razor
<AutoQueryGrid @ref=@grid Model="Item" Apis="Apis.AutoQuery<QueryItems,NewItem,EditItem>()" ConfigureQuery="Configure">
    <CreateForm>
        <CustomCreateItem OnClose="grid!.OnEditDone" />
    </CreateForm>
    <EditForm>
        <CustomEditItem Item="context" OnClose="grid!.OnEditDone" />
    </EditForm>
</AutoQueryGrid>

@code {
    AutoQueryGrid<Item>? grid;
    [Parameter, SupplyParameterFromQuery] public int? TenantId { get; set; }

    void Configure(QueryBase query)
    {
        query.AddQueryParam("TenantId", TenantId);
    }
}
```

## Events

| Event | Description |
|---|---|
| `HeaderSelected` | Called with the column when its heading is selected |
| `RowSelected` | Called with the selected row, or `null` when it's deselected |
| `DataLoaded` | Called with the rows each time they're loaded |
| `Save` | Called with the row after it's created or updated |
| `Delete` | Called with the row that was deleted |

## Filters & Preferences

The user's selected columns and page size are saved in `localStorage`. Use `Prefs` to change their defaults:

```razor
<AutoQueryGrid Model="Contact" Apis="Apis.AutoQuery<QueryContacts>()"
               Prefs="ApiPrefs.Create(take:10)" />

<AutoQueryGrid Model="Contact" Apis="Apis.AutoQuery<QueryContacts>()"
               Prefs="ApiPrefs.Columns<Contact>(x => new { x.Id, x.LastName, x.Email })" />

<AutoQueryGrid Model="Contact" Apis="Apis.AutoQuery<QueryContacts>()"
               Prefs="ApiPrefs.Create(take:10, columns:new(){ nameof(Contact.Id), nameof(Contact.LastName) })" />
```

Use a reference to the grid to clear what users have changed:

| Method | Description |
|---|---|
| `grid.ClearFiltersAsync()` | Remove user-defined Filters |
| `grid.ResetPreferencesAsync()` | Remove user-defined Filters and Column Preferences |

## Change Defaults

Change the defaults of every `AutoQueryGrid` with [BlazorConfig](config.md):

```csharp
BlazorConfig.Set(new() {
    //...
    AutoQueryGridDefaults = new() {
        TableStyle = TableStyle.StripedRows | TableStyle.UppercaseHeadings,
        ShowCopyApiUrl = false,
    }
});
```

<!-- API reference, generated from the source by scripts/docs.mjs -->

## API Reference

### AutoQueryGrid<Model>

Auto UI for managing AutoQuery CRUD APIs

```csharp
string Id  // default: "AutoQueryGrid"
RenderFragment ChildContent
RenderFragment Columns
List<AutoQueryConvention> FilterDefinitions  // default: BlazorConfig.Instance.DefaultFilters
Apis? Apis
RenderFragment? Toolbar  // Replace entire Toolbar
RenderFragment? ToolbarButtons  // Add more Toolbar buttons
bool AllowSelection  // default: BlazorConfig.Instance.AutoQueryGridDefaults.AllowSelection
bool AllowFiltering  // default: BlazorConfig.Instance.AutoQueryGridDefaults.AllowFiltering
bool AllowQueryFilters  // default: BlazorConfig.Instance.AutoQueryGridDefaults.AllowQueryFilters
bool ShowToolbar  // default: BlazorConfig.Instance.AutoQueryGridDefaults.ShowToolbar
bool ShowPreferences  // default: BlazorConfig.Instance.AutoQueryGridDefaults.ShowPreferences
bool ShowPagingNav  // default: BlazorConfig.Instance.AutoQueryGridDefaults.ShowPagingNav
bool ShowPagingInfo  // default: BlazorConfig.Instance.AutoQueryGridDefaults.ShowPagingInfo
bool ShowDownloadCsv  // default: BlazorConfig.Instance.AutoQueryGridDefaults.ShowDownloadCsv
bool ShowRefresh  // default: BlazorConfig.Instance.AutoQueryGridDefaults.ShowRefresh
bool ShowCopyApiUrl  // default: BlazorConfig.Instance.AutoQueryGridDefaults.ShowCopyApiUrl
bool ShowResetPreferences  // default: BlazorConfig.Instance.AutoQueryGridDefaults.ShowResetPreferences
bool ShowFiltersView  // default: BlazorConfig.Instance.AutoQueryGridDefaults.ShowFiltersView
bool ShowNewItem  // default: BlazorConfig.Instance.AutoQueryGridDefaults.ShowNewItem
string ToolbarButtonClass  // default: BlazorConfig.Instance.AutoQueryGridDefaults.ToolbarButtonClass
int MaxFieldLength  // default: BlazorConfig.Instance.AutoQueryGridDefaults.MaxFieldLength
TableStyle TableStyle  // default: BlazorConfig.Instance.AutoQueryGridDefaults.TableStyle
string GridClass  // default: CssDefaults.Grid.GetGridClass(BlazorConfig.Instance.AutoQueryGridDefaults.TableStyle)
string Grid2Class  // default: CssDefaults.Grid.GetGrid2Class(BlazorConfig.Instance.AutoQueryGridDefaults.TableStyle)
string Grid3Class  // default: CssDefaults.Grid.GetGrid3Class(BlazorConfig.Instance.AutoQueryGridDefaults.TableStyle)
string Grid4Class  // default: CssDefaults.Grid.GetGrid4Class(BlazorConfig.Instance.AutoQueryGridDefaults.TableStyle)
string TableClass  // default: CssDefaults.Grid.GetTableClass(BlazorConfig.Instance.AutoQueryGridDefaults.TableStyle)
string TableHeadClass  // default: CssDefaults.Grid.GetTableHeadClass(BlazorConfig.Instance.AutoQueryGridDefaults.TableStyle)
string TableHeaderRowClass  // default: CssDefaults.Grid.GetTableHeaderRowClass(BlazorConfig.Instance.AutoQueryGridDefaults.TableStyle)
string TableHeaderCellClass  // default: CssDefaults.Grid.GetTableHeaderCellClass(BlazorConfig.Instance.AutoQueryGridDefaults.TableStyle)
string TableBodyClass  // default: CssDefaults.Grid.GetTableBodyClass(BlazorConfig.Instance.AutoQueryGridDefaults.TableStyle)
string ModelTitle  // default: TextUtils.Humanize(typeof(Model))
string NewButtonLabel  // default: $"New {TextUtils.Humanize(typeof(Model))}"
List<Model> Items  // default: new()
RenderFragment? CreateForm
RenderFragment<Model>? EditForm
Predicate<string>? DisableKeyBindings
EventCallback<Column<Model>> HeaderSelected
EventCallback<Model> RowSelected
EventCallback<List<Model>> DataLoaded
EventCallback<Model> Save  // After a row is created or updated
EventCallback<Model> Delete  // After a row is deleted
ApiPrefs? Prefs
bool MonitorNavigationChanges  // default: true
Action<QueryBase> ConfigureQuery
int Skip  // default: 0
bool? New
string? Edit
```
