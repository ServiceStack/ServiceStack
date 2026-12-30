# Auto Form Components

`AutoCreateForm`, `AutoEditForm` and `AutoFormFields` create forms from [AutoQuery CRUD](https://docs.servicestack.net/autoquery/crud) Request DTOs using your App's metadata. To create a form for any API without loading the metadata use [AutoForm](json-schema.md#autoform).

## AutoCreateForm

```razor
<AutoCreateForm Model="Booking" ApiType="typeof(CreateBooking)" />
```

By default forms open in a panel:

Use `FormStyle.Card` to include it in the page instead:

```razor
<AutoCreateForm FormStyle="FormStyle.Card" Model="Booking" ApiType="typeof(CreateBooking)" />
```

## AutoEditForm

Updates a record, and deletes it when `DeleteApiType` is specified:

```razor
<AutoEditForm FormStyle="FormStyle.Card" Model="Booking" Edit="booking"
              ApiType="typeof(UpdateBooking)" DeleteApiType="typeof(DeleteBooking)" />

@code {
    Booking booking = Create.Booking("First Booking!", RoomType.Queen, 10, 100, "employee@email.com");
}
```

### Parameters

| Parameter | Description |
|---|---|
| `ApiType` | The Request DTO type |
| `NewModel` | Initial values of an `AutoCreateForm` |
| `Edit` | The record to edit with an `AutoEditForm` |
| `DeleteApiType` | The Request DTO type to delete the record |
| `Heading`, `SubHeading` | Text to show above the form |
| `Save`, `Delete`, `Error`, `Done` | Called when the record is saved, deleted, has an error or the form is closed |
| `ConfigureFormLayout` | A function to change the form's inputs |

## AutoFormFields

Renders only the fields and their validation errors, so you can create the rest of the form:

```razor
@inherits AppAuthComponentBase

<form @onsubmit="submit" @onsubmit:preventDefault class="shadow sm:rounded-md">
    <div class="space-y-6 py-6 px-4 sm:p-6 bg-white dark:bg-black">
        <Heading3>Edit Booking</Heading3>
        <AutoFormFields Type="typeof(Booking)" Api="api" FormLayout="formLayout" ModelDictionary="model" />
    </div>
    <div class="bg-gray-50 dark:bg-gray-800 px-4 py-3 text-right sm:px-6">
        <PrimaryButton type="submit">Save</PrimaryButton>
    </div>
</form>

@code {
    IHasErrorStatus? api;
    Dictionary<string, object> model = new();
    List<InputInfo>? formLayout;

    protected override void OnInitialized()
    {
        var booking = Create.Booking("First Booking!", RoomType.Queen, 10, 100, "employee@email.com");
        model = booking.ToModelDictionary();
        formLayout = typeof(UpdateBooking).ToMetadataType().CreateFormLayout<Booking>();
    }

    async Task submit()
    {
        api = await ApiAsync(model.FromModelDictionary<UpdateBooking>());
    }
}
```

## Customize Fields

Forms use the [description](https://docs.servicestack.net/locode/declarative#annotate-apis), [validation](https://docs.servicestack.net/locode/declarative#type-validation-attributes) and [Input attributes](https://docs.servicestack.net/locode/declarative#custom-fields-and-inputs) of the Request DTO:

```csharp
[Description("Update an existing Booking")]
[Route("/booking/{Id}", "PATCH")]
[ValidateHasRole("Employee")]
[AutoApply(Behavior.AuditModify)]
public class UpdateBooking : IPatchDb<Booking>, IReturn<IdResponse>
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public RoomType? RoomType { get; set; }
    [ValidateGreaterThan(0)]
    public int? RoomNumber { get; set; }
    [ValidateGreaterThan(0)]
    public decimal? Cost { get; set; }
    public DateTime? BookingStartDate { get; set; }
    public DateTime? BookingEndDate { get; set; }
    [Input(Type = "textarea")]
    public string? Notes { get; set; }
    public bool? Cancelled { get; set; }
}
```

## Dynamic Select Options

Use `EvalAllowableValues` or `EvalAllowableEntries` for options that aren't known until runtime. They're [#Script](https://sharpscript.net) expressions that can reference your App's .NET instances:

```csharp
public class CreateModifier : ICreateDb<Modifier>, IReturn<Modifier>
{
    [ValidateNotEmpty]
    public string Name { get; set; }

    [ValidateNotEmpty]
    [Input(Type="select", EvalAllowableValues = "AppData.Categories")]
    public string Category { get; set; }
}
```

Register the instance in your AppHost:

```csharp
using var db = container.Resolve<IDbConnectionFactory>().Open();
ScriptContext.Args[nameof(AppData)] = new AppData
{
    Categories = db.Column<string>(db.From<Category>().Select(x => x.Name))
};
```

<!-- API reference, generated from the source by scripts/docs.mjs -->

## API Reference

### AutoCreateForm<Model>

Auto UI for generating a Create Form from a Request DTO in a Slide Over component

```csharp
Type ApiType  // required
Model? NewModel
string? Heading
string? SubHeading
FormStyle FormStyle
string PanelClass  // default: CssDefaults.Form.GetPanelClass()
string FormClass  // default: CssDefaults.Form.GetFormClass()
string HeadingClass  // default: CssDefaults.Form.GetHeadingClass()
string SubHeadingClass  // default: CssDefaults.Form.GetSubHeadingClass()
string TitlebarClass  // default: CssDefaults.Form.SlideOver.TitlebarClass
string ButtonsClass  // default: CssDefaults.Form.ButtonsClass
bool AutoSave  // default: true
EventCallback Done
EventCallback<Model> Save
EventCallback<Model> Delete
EventCallback<ResponseStatus> Error
List<InputInfo>? FormLayout
Action<Model>? ConfigureModel
Action<List<InputInfo>>? ConfigureFormLayout
```

### AutoEditForm<Model>

Auto UI for generating a Edit Form from a Request DTO in a Slide Over component

```csharp
Model Edit  // required
Type ApiType  // required
Type? DeleteApiType
string? Heading
string? SubHeading
FormStyle FormStyle
string PanelClass  // default: CssDefaults.Form.GetPanelClass()
string FormClass  // default: CssDefaults.Form.GetFormClass()
string HeadingClass  // default: CssDefaults.Form.GetHeadingClass()
string SubHeadingClass  // default: CssDefaults.Form.GetSubHeadingClass()
string TitlebarClass  // default: CssDefaults.Form.SlideOver.TitlebarClass
string ButtonsClass  // default: CssDefaults.Form.ButtonsClass
bool AutoSave  // default: true
EventCallback Done
EventCallback<Model> Save
EventCallback<Model> Delete
EventCallback<ResponseStatus> Error
List<InputInfo>? FormLayout
Action<Model>? ConfigureModel
Action<List<InputInfo>>? ConfigureFormLayout
```

### AutoFormFields

Auto UI for generating a chromelss Form from a Request DTO that can be embedded in custom Form UIs

```csharp
Type Type  // required
IHasErrorStatus? Api  // required
Dictionary<string, object> ModelDictionary  // required. default: new()
List<InputInfo>? FormLayout
```
