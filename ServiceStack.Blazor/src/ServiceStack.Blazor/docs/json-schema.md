# Schema Components

`AutoQuerySchema`, `AutoForm` and `JsonSchemaForm` create complete UIs from the [JSON Schema of your APIs](https://docs.servicestack.net/api-schema). They load the schema of each API they use, and don't need your App's metadata.

They need an interactive render mode, like `@rendermode RenderMode.InteractiveServer`.

They're made from smaller components, which you can use to create your own UI:

- [`AutoQuerySchema`](#autoqueryschema) - Manage the rows of a table
  - [`SchemaResults`](#schemaresults) - The grid
  - [`SchemaFormFields`](#schemainput) - The fields of the create and edit forms
    - [`SchemaInput`](#schemainput) - The input for a property
      - [`SchemaLookup`](#schemainput) - Choose the row of a related table
- [`AutoForm`](#autoform) - Call any API
  - [`SchemaFormFields`](#schemainput) - The fields of the form
    - [`SchemaInput`](#schemainput) - The input for a property
      - [`SchemaLookup`](#schemainput) - Choose the row of a related table
- [`JsonSchemaForm`](#jsonschemaform) - Edit any JSON value

## AutoQuerySchema

Creates a CRUD UI for a Data Model:

```razor
<AutoQuerySchema Model="Booking" />
```

It only includes the [AutoQuery](https://docs.servicestack.net/autoquery/) APIs the signed in user can access. Without a `CreateBooking` API there's no **Create** button, and rows can only be edited or deleted when there are update and delete APIs.

Selecting a row opens a form to edit it:

Filters, sort order, page and open form are kept in the page's URL, so they can be bookmarked and shared. Only use one `AutoQuerySchema` on each page.

### Choose which columns to show

```razor
<AutoQuerySchema Model="Booking" Id="BookingsList" SelectedColumns='["Id","Name","RoomType","RoomNumber","BookingStartDate","Cost"]' />
```

### Customize columns

Use `<Columns>` to change how each column is displayed, in the same way as [DataGrid](datagrid.md#custom-columns):

```razor
<AutoQuerySchema Model="Contact" Id="ContactsList" Take="5">
    <ToolbarButtons>
        <SecondaryButton href="/grid/jobs">Jobs</SecondaryButton>
    </ToolbarButtons>
    <Columns>
        <Column Title="Name" Field="(Contact x) => x.DisplayName">
            <Template>
                <div class="flex items-center">
                    <Icon class="h-8 w-8 rounded-full" Src=@context.ProfileUrl />
                    <span class="ml-3">@context.DisplayName</span>
                </div>
            </Template>
        </Column>
        <Column Field="(Contact x) => x.JobType" />
        <Column Title="Salary" Field="(Contact x) => x.SalaryExpectation" Format="C0" />
        <Column Field="(Contact x) => x.Email" VisibleFrom="Breakpoint.Large" />
    </Columns>
</AutoQuerySchema>
```

### Discarding changes

Closing a form that's been edited with `Escape`, its close button or by clicking outside of it asks the user to confirm. **Cancel** closes it straight away.

### Choose which APIs to use

When a Data Model has several APIs of the same kind, name the ones to use with `Apis`. Give each grid its own `Id` to save its preferences:

```razor
<AutoQuerySchema Model="Booking" Id="MyBookings" 
                 Apis="Apis.AutoQuery<QueryMyBookings,CreateBooking,UpdateBooking>()" />
```

### Parameters

| Parameter | Description |
|---|---|
| `Model` | The Data Model |
| `Apis` | The AutoQuery APIs to use. Default: the first of each kind the user can access |
| `Id` | Identifies the user's preferences for the grid. Default: the name of the Data Model |
| `SelectedColumns` | Names of the columns to show, in order |
| `Columns` | Custom columns |
| `ToolbarButtons` | Content to add to the toolbar |
| `ShowDownloadCsv` | Set to `false` to hide the **Excel** button, which downloads all matching rows |
| `ShowCopyApiUrl` | Set to `false` to hide the **Copy URL** button, which copies the URL of the API request |
| `Take` | Rows per page, until the user chooses their own |
| `Save` | Called with a `SavedRow` after a row is created or updated |
| `Delete` | Called with the row that was deleted |

## AutoForm

Creates a form to call any API:

```razor
<AutoForm Request="CreateBooking" Response="IdResponse" Success="x => id = x.Id" />

@if (id != null)
{
    <p class="mt-4">Created Booking @id</p>
}

@code {
    string? id;
}
```

Each input is chosen from the property's type and its [Input attributes](https://docs.servicestack.net/locode/declarative#custom-fields-and-inputs), e.g. enums use a select, `DateTime` a date picker and related records a [lookup](form-inputs.md#lookupinput). Validation errors are shown next to their field:

UTC dates are edited in the user's local time when [UtcDateTimes](https://docs.servicestack.net/autoquery/crud#utc-dates-in-forms) is enabled.

### Customize the form

```razor
<AutoForm Request="CreateCoupon" Response="IdResponse" Model=@model Title="Add a Coupon" SubmitLabel="Add" ResetOnSuccess="true">
    <Buttons>
        <SecondaryButton href="/grid/coupons">Cancel</SecondaryButton>
    </Buttons>
</AutoForm>

@code {
    CreateCoupon model = new() { Discount = 10, ExpiryDate = new DateTime(2027, 12, 31) };
}
```

### Parameters

| Parameter | Description |
|---|---|
| `Request`, `Response` | The Request and Response DTO types |
| `Model` | A Request DTO with the initial values |
| `Success` | Called with the Response DTO |
| `Error` | Called with the `ResponseStatus` when the API fails |
| `ResetOnSuccess` | Clear the form after it's successfully submitted |
| `Title`, `ShowTitle`, `SubmitLabel` | Change or hide the title, and change the text of the submit button |
| `Buttons` | Buttons to add before the submit button |

If a page has the same name as the Request DTO, use its full name, e.g. `Request="MyApp.ServiceModel.Hello"`.

## JsonSchemaForm

Edits any JSON value with a form created from its JSON Schema, including nested objects and lists. It's useful for data that doesn't have a C# class, like settings or AI tool arguments:

```razor
@using System.Text.Json.Nodes

<JsonSchemaForm @ref="form" Schema=@schema @bind-Value="value" />

<PrimaryButton class="mt-4" onclick="Save">Save</PrimaryButton>

@code {
    JsonSchemaForm? form;

    JsonObject schema = JsonNode.Parse("""
    {
      "title": "Server",
      "type": "object",
      "required": ["name", "region"],
      "properties": {
        "name": { "type": "string", "description": "Lower case letters and numbers" },
        "region": { "type": "string", "enum": ["Asia", "Europe", "US"] },
        "autoScale": { "type": "boolean" },
        "ports": { "type": "array", "items": { "type": "integer" } }
      }
    }
    """)!.AsObject();

    JsonNode? value = JsonNode.Parse("""{ "name": "web1", "region": "Europe", "autoScale": true, "ports": [80, 443] }""");

    void Save()
    {
        if (form!.Validate() == null)
        {
            // value is valid
        }
    }
}
```

Call `Validate()` to check the value and show its errors. It returns `null` when the value is valid:

| Parameter | Description |
|---|---|
| `Schema` | The JSON Schema |
| `Value` | The value to edit |
| `Status` | Show these errors, instead of the ones from `Validate()` |
| `ReadOnly` | Show the value without being able to change it |
| `ShowTitle` | Whether to show the schema's title |
| `Wrapper` | Show the form in a panel that can be collapsed |

## SchemaResults

The grid used by `AutoQuerySchema`, with paging, sorting, filters and preferences but without its forms. Use it to choose what happens when a row is selected. Pages and components that inherit `SchemaComponentBase` can load schemas with `LoadAutoSchemaAsync`:

```razor
@inherits SchemaComponentBase

<ErrorSummary ExplicitStatus=@error />

@if (schema != null)
{
    <SchemaResults Model="Booking" Schema=@schema QueryType="typeof(QueryBookings)" PrefsKey="booking-picker" Take="10"
                   SelectedColumns=@columns ShowDownloadCsv="true" RowSelected="row => selected = row" />
}

<p class="mt-4">Selected: @(selected?.Name ?? "none")</p>

@code {
    AutoSchema? schema;
    ResponseStatus? error;
    Booking? selected;
    List<string> columns = new() { "Id", "Name", "RoomType", "Cost" };

    protected override async Task OnInitializedAsync()
    {
        await base.OnInitializedAsync();
        var api = await LoadAutoSchemaAsync(nameof(Booking));
        schema = api.Response;
        error = api.Error;
    }
}
```

| Parameter | Description |
|---|---|
| `Model` | The Data Model |
| `Schema` | The `AutoSchema` of the Data Model |
| `QueryType` | The AutoQuery API to call |
| `Query`, `QueryChanged` | The `SchemaQuery` with the filters, sort order and page to show |
| `Take` | Rows per page, until the user chooses their own |
| `PrefsKey` | Where the user's preferences are saved |
| `ShowPreferences` | Set to `false` to hide the preferences button |
| `SelectedColumns`, `Columns` | The columns to show, see [AutoQuerySchema](#customize-columns) |
| `Toolbar` | Content to add to the toolbar |
| `ShowDownloadCsv`, `ShowCopyApiUrl` | Show the **Excel** and **Copy URL** buttons |
| `RowSelected` | Called with the row when it's selected |
| `Loaded` | Called with the rows after they're loaded |

Call its `ReloadAsync()` method to refresh the rows.

## SchemaInput

Renders the input for one property of an API, to create a form with your own layout:

```razor
@using System.Text.Json.Nodes
@inherits SchemaComponentBase

@if (schema != null)
{
    <SchemaModals>
        <form @onsubmit="SubmitAsync">
            <ErrorSummary ExplicitStatus=@status Except=@FieldsWithErrors(schema, status) class="mb-4" />
            <div class="flex gap-4">
                <SchemaInput Property=@(schema.Property("Name")!) Model=@data Status=@status />
                <SchemaInput Property=@(schema.Property("RoomNumber")!) Model=@data Status=@status />
            </div>
            <div class="mt-4 rounded-lg bg-gray-50 dark:bg-gray-900 p-4">
                <SchemaInput Property=@(schema.Property("CouponId")!) Model=@data Status=@status />
            </div>
            <PrimaryButton type="submit" class="mt-4">Save</PrimaryButton>
        </form>
    </SchemaModals>
}

@code {
    ApiSchema? schema;
    JsonObject data = new() { ["Id"] = 1, ["Name"] = "First Booking!", ["RoomNumber"] = 10 };
    ResponseStatus? status;

    protected override async Task OnInitializedAsync()
    {
        await base.OnInitializedAsync();
        schema = (await LoadApiSchemaAsync(nameof(UpdateBooking))).Response;
    }

    async Task SubmitAsync()
    {
        var values = SchemaForms.CreateRequest(schema!, data, TimeZone);
        var api = await SendAsync<IdResponse>(values.ToDto(typeof(UpdateBooking)), values);
        status = api.Error;
    }
}
```

| Parameter | Description |
|---|---|
| `Property` | The property in the API's schema |
| `Model` | The `JsonObject` with the values being edited, which is updated as the user changes them |
| `Files` | The files that were selected, pass them to `SendAsync` to upload them |
| `Status` | The API's `ResponseStatus`, to show the property's validation error |
| `ReadOnly` | Show the value without being able to change it |

These components are used with it:

| Component | Description |
|---|---|
| `SchemaFormFields` | Renders a `SchemaInput` for every property in a `Schema`. Use `FieldClass` to change its layout and `ReadOnlyField` for the name of a property that can't be changed |
| `SchemaLookup` | Used by `SchemaInput` to choose the row of a related table |
| `SchemaModals` | Add it around a form so its lookups can open their dialog |

<!-- API reference, generated from the source by scripts/docs.mjs -->

## API Reference

### AutoQuerySchema<Model>

A CRUD UI for a Data Model with only the AutoQuery APIs the user can access. Unlike AutoQueryGrid it uses the schema of each Data Model, so doesn't need to load the App's metadata. The filters, sort order, page and form that's open are kept in the URL, so they can be linked to

```csharp
Apis? Apis  // The APIs to use, for Data Models with several of the same kind, e.g. Apis.AutoQuery<QueryBookings,CreateBooking>()
string Id  // default: typeof(Model).Name. Identifies the user's preferences for this grid
List<string>? SelectedColumns  // The names of the columns to show, in order
RenderFragment? Columns  // Only show these columns
RenderFragment? ToolbarButtons
bool ShowDownloadCsv  // default: true. Show a button to download all matching rows
bool ShowCopyApiUrl  // default: true. Show a button to copy the URL of the API request
int Take  // default: ApiPrefs.DefaultTake. Rows per page, until the user chooses their own in Query Preferences
string ModalSizeClass  // default: "sm:max-w-3xl 3xl:max-w-6xl sm:w-full"
string FieldClass  // default: SchemaFormFields.DefaultFieldClass
EventCallback<SavedRow<Model>> Save  // After a row is created or updated
EventCallback<Model> Delete  // After a row is deleted
```

### AutoForm<Request, Response>

A form to call any API, that's generated from the schema of its Request DTO

```csharp
Request? Model  // The initial values of the form
EventCallback<Response> Success  // After the API was called successfully
EventCallback<ResponseStatus> Error  // After the API failed. The errors are also shown in the form
bool ShowTitle  // default: true
string? Title
string? SubmitLabel
bool ResetOnSuccess  // Clear the form after the API was called successfully
RenderFragment? Buttons  // Buttons to show before the submit button
string FormClass  // default: "bg-white dark:bg-black shadow sm:rounded-lg border border-gray-200 dark:border-gray-700"
string FieldClass  // default: SchemaFormFields.DefaultFieldClass
```

### JsonSchemaForm

Edit any JSON value with a form generated from its JSON Schema

```csharp
JsonObject Schema  // required
JsonNode? Value
EventCallback<JsonNode?> ValueChanged
ResponseStatus? Status  // Show these errors, instead of the ones from Validate()
bool ReadOnly
bool ShowTitle  // default: true
bool Wrapper  // Show the form in a panel that can be collapsed
```

### SchemaFormFields

```csharp
ApiSchema Schema  // required. The schema of the API to render the fields of
JsonObject Model  // required. The values being edited, which are updated as the user changes them
Dictionary<string, InputFileChangeEventArgs> Files  // default: new(). The files that were selected for each field
ResponseStatus? Status
string? ReadOnlyField
string FieldClass  // default: DefaultFieldClass
```

### SchemaInput

Renders the Input for a property in a schema

```csharp
SchemaProperty Property  // required
JsonObject Model  // required. The values being edited, which are updated as the user changes them
Dictionary<string, InputFileChangeEventArgs> Files  // default: new()
ResponseStatus? Status
bool ReadOnly
```
