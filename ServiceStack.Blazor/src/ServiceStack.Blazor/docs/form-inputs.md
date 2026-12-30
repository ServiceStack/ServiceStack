# Form Inputs Components

Inputs bind to a property with `@bind-Value`, which they use for their id, label and validation error.

## Validation

Put inputs in a `<CascadingValue>` with the API's error to show validation errors next to each field. `ErrorSummary` shows errors that don't belong to one of the `Except` fields:

```razor
@inherits AppAuthComponentBase

<form @onsubmit="submit" @onsubmit:preventDefault class="shadow sm:rounded-md bg-white dark:bg-black">
    <CascadingValue Value=@api.Error>
        <div class="px-4 py-5 sm:p-6">
            <ErrorSummary Except=@visibleFields class="mb-4" />
            <div class="grid grid-cols-6 gap-6">
                <div class="col-span-6 sm:col-span-3">
                    <TextInput @bind-Value="request.Name" placeholder="Name for this booking" />
                </div>
                <div class="col-span-6 sm:col-span-3">
                    <SelectInput @bind-Value="request.RoomType" Options=@(Enum.GetValues<RoomType>()) />
                </div>
                <div class="col-span-6 sm:col-span-3">
                    <TextInput type="number" @bind-Value="request.RoomNumber" min="0" />
                </div>
                <div class="col-span-6 sm:col-span-3">
                    <TextInput type="number" @bind-Value="request.Cost" min="0" />
                </div>
                <div class="col-span-6 sm:col-span-3">
                    <DateTimeInput @bind-Value="request.BookingStartDate" />
                </div>
                <div class="col-span-6">
                    <TextAreaInput @bind-Value="request.Notes" class="h-20" />
                </div>
            </div>
        </div>
        <div class="px-4 py-3 bg-gray-50 dark:bg-gray-900 text-right sm:px-6">
            <PrimaryButton type="submit">Create Booking</PrimaryButton>
        </div>
    </CascadingValue>
</form>

@code {
    CreateBooking request = new() { BookingStartDate = new DateTime(2027, 5, 1) };
    ApiResult<IdResponse> api = new();

    // Errors for these fields are shown next to their input
    string[] visibleFields => [
        nameof(request.Name), nameof(request.RoomType), nameof(request.RoomNumber),
        nameof(request.Cost), nameof(request.BookingStartDate), nameof(request.Notes),
    ];

    async Task submit()
    {
        api = await ApiAsync(request);
        if (api.Succeeded)
            request = new();
    }
}
```

[AutoForm](json-schema.md#autoform) creates forms like this for you.

## TextInput, DateTimeInput and TextAreaInput

Set `type` to any [HTML input type](https://developer.mozilla.org/en-US/docs/Web/HTML/Element/input#input_types). They need an `Id` when they're not bound to a property of a DTO:

```razor
<div class="grid grid-cols-2 gap-6">
    <TextInput @bind-Value="name" Id="name" placeholder="Your full name" />
    <TextInput @bind-Value="email" Id="email" type="email" Label="Email address" Help="We'll never share it" />
    <TextInput @bind-Value="password" Id="password" type="password" />
    <TextInput @bind-Value="age" Id="age" type="number" min="18" />
    <DateTimeInput @bind-Value="date" Id="startDate" />
    <TextInput @bind-Value="color" Id="color" type="color" class="h-9" />
</div>
<TextAreaInput @bind-Value="notes" Id="notes" FieldClass="mt-6" placeholder="Notes about this booking" />

@code {
    string? name;
    string? email = "user@email.com";
    string? password = "secret";
    int? age = 21;
    DateTime? date = new DateTime(2027, 5, 1);
    string? color = "#4f46e5";
    string? notes;
}
```

## SelectInput

Options can be an enum's values, a list of strings or key value pairs:

```razor
<div class="grid grid-cols-3 gap-6">
    <SelectInput @bind-Value="room" Id="roomType" Options=@(Enum.GetValues<RoomType>()) />
    <SelectInput @bind-Value="size" Id="size" Values=@(["Small", "Medium", "Large"]) />
    <SelectInput @bind-Value="country" Id="country" Entries=@countries />
</div>

@code {
    RoomType room = RoomType.Queen;
    string size = "Medium";
    string country = "AU";
    KeyValuePair<string, string>[] countries = [new("AU", "Australia"), new("JP", "Japan"), new("US", "United States")];
}
```

## CheckboxInput

```razor
<div class="space-y-4">
    <CheckboxInput @bind-Value="subscribe" Id="subscribe" Help="A summary of new features each month" />
    <CheckboxInput @bind-Value="terms" Id="terms" Label="I accept the Terms of Service" />
</div>

@code {
    bool subscribe = true;
    bool terms;
}
```

## LookupInput

Searches for a record in another table. It's added by [AutoQuerySchema](json-schema.md#autoqueryschema), [AutoQueryGrid](autoquerygrid.md) and Auto Forms for relationships in your Data Models:

```csharp
public class JobApplication
{
    [AutoIncrement]
    public int Id { get; set; }

    [References(typeof(Job))]
    public int JobId { get; set; }

    [References(typeof(Contact))]
    public int ContactId { get; set; }
    //...
}
```

Selecting it opens a searchable list of records:

## DynamicInput

Creates an input from an `InputInfo`, for forms that are only known at runtime:

```razor
<div class="grid grid-cols-2 gap-6">
    @foreach (var input in inputs)
    {
        <DynamicInput Input=@input Model=@model />
    }
</div>

@code {
    Dictionary<string, object?> model = new() { ["Name"] = "web1", ["Region"] = "Europe" };

    List<InputInfo> inputs = [
        new() { Id = "Name", Type = "text" },
        new() { Id = "Region", Type = "select", AllowableValues = ["Asia", "Europe", "US"] },
    ];
}
```

## Common Parameters

| Parameter | Description |
|---|---|
| `Id` | The input's id and name. Default: the name of the bound property |
| `Label` | Default: the `Id` in words. Use `""` to hide it |
| `Help` | Text shown below the input |
| `placeholder` | Default: the label |
| `class`, `LabelClass`, `FieldClass` | Classes to add to the input, its label and its container |

Other attributes, like `min` or `required`, are added to the HTML input.

## Other Inputs

 - [FileInput](fileinput.md)
 - [TagInput](taginput.md)
 - [Autocomplete](autocomplete.md)

<!-- API reference, generated from the source by scripts/docs.mjs -->

## API Reference

### TextInput<TValue>

Text Input Control

```csharp
TValue? Value  // Gets or sets the value of the input. This should be used with two-way binding.
EventCallback<TValue> ValueChanged  // Gets or sets a callback that updates the bound value.
Expression<Func<TValue>>? ValueExpression  // Gets or sets an expression that identifies the bound value.
string? Id
string Size  // default: "md"
string? placeholder
string? Help  // Additional help text for Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? Label  // Label assigned to the Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? LabelClass  // Class for Input Label
string? FieldClass  // Class for outer container element
string? type
ResponseStatus? Status  // Directly assing a Response Status to this component
ResponseStatus? ExplicitStatus  // Assign ResponseStatus to component and ignore CascadingStatus injected by CascadingValue
```

Other attributes are added to its HTML element.

### TextAreaInput<TValue>

TextArea Input Control

```csharp
TValue? Value  // Gets or sets the value of the input. This should be used with two-way binding.
EventCallback<TValue> ValueChanged  // Gets or sets a callback that updates the bound value.
Expression<Func<TValue>>? ValueExpression  // Gets or sets an expression that identifies the bound value.
string? Id
string Size  // default: "md"
string? placeholder
string? Help  // Additional help text for Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? Label  // Label assigned to the Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? LabelClass  // Class for Input Label
string? FieldClass  // Class for outer container element
string? type
ResponseStatus? Status  // Directly assing a Response Status to this component
ResponseStatus? ExplicitStatus  // Assign ResponseStatus to component and ignore CascadingStatus injected by CascadingValue
```

Other attributes are added to its HTML element.

### DateTimeInput<TValue>

Date Input Control

```csharp
TValue? Value  // Gets or sets the value of the input. This should be used with two-way binding.
EventCallback<TValue> ValueChanged  // Gets or sets a callback that updates the bound value.
Expression<Func<TValue>>? ValueExpression  // Gets or sets an expression that identifies the bound value.
string? Id
string Size  // default: "md"
string? placeholder
string? Help  // Additional help text for Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? Label  // Label assigned to the Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? LabelClass  // Class for Input Label
string? FieldClass  // Class for outer container element
string? type
ResponseStatus? Status  // Directly assing a Response Status to this component
ResponseStatus? ExplicitStatus  // Assign ResponseStatus to component and ignore CascadingStatus injected by CascadingValue
```

Other attributes are added to its HTML element.

### SelectInput<TValue>

Select Input Control

```csharp
IEnumerable<TValue>? Options
InputInfo? Input
string[]? Values
KeyValuePair<string, string>[]? Entries
RenderFragment? ChildContent
TValue? Value  // Gets or sets the value of the input. This should be used with two-way binding.
EventCallback<TValue> ValueChanged  // Gets or sets a callback that updates the bound value.
Expression<Func<TValue>>? ValueExpression  // Gets or sets an expression that identifies the bound value.
string? Id
string Size  // default: "md"
string? placeholder
string? Help  // Additional help text for Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? Label  // Label assigned to the Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? LabelClass  // Class for Input Label
string? FieldClass  // Class for outer container element
string? type
ResponseStatus? Status  // Directly assing a Response Status to this component
ResponseStatus? ExplicitStatus  // Assign ResponseStatus to component and ignore CascadingStatus injected by CascadingValue
```

Other attributes are added to its HTML element.

### CheckboxInput<TValue>

Checkbox Input Control

```csharp
TValue? Value  // Gets or sets the value of the input. This should be used with two-way binding.
EventCallback<TValue> ValueChanged  // Gets or sets a callback that updates the bound value.
Expression<Func<TValue>>? ValueExpression  // Gets or sets an expression that identifies the bound value.
string? Id
string Size  // default: "md"
string? placeholder
string? Help  // Additional help text for Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? Label  // Label assigned to the Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? LabelClass  // Class for Input Label
string? FieldClass  // Class for outer container element
string? type
ResponseStatus? Status  // Directly assing a Response Status to this component
ResponseStatus? ExplicitStatus  // Assign ResponseStatus to component and ignore CascadingStatus injected by CascadingValue
```

Other attributes are added to its HTML element.

### DynamicInput

Dynamically render Input controls from FormLayout definition

```csharp
Dictionary<string, object?> Model  // required. default: new()
InputInfo? Input  // required
string? Id
string Size  // default: "md"
string? placeholder
string? Help  // Additional help text for Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? Label  // Label assigned to the Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? LabelClass  // Class for Input Label
string? FieldClass  // Class for outer container element
string? type
ResponseStatus? Status  // Directly assing a Response Status to this component
ResponseStatus? ExplicitStatus  // Assign ResponseStatus to component and ignore CascadingStatus injected by CascadingValue
```

Other attributes are added to its HTML element.

### LookupInput

UX Friendly Input for selecting referential Data using Modal Lookup

```csharp
InputInfo Input  // required
MetadataType? MetadataType  // required
Dictionary<string, object?> Model  // required
string? Id
EventCallback Change
string Size  // default: "md"
string? placeholder
string? Help  // Additional help text for Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? Label  // Label assigned to the Input Control, defaults to split Pascal Case Id. Set to empty string "" to hide
string? LabelClass  // Class for Input Label
string? FieldClass  // Class for outer container element
string? type
ResponseStatus? Status  // Directly assing a Response Status to this component
ResponseStatus? ExplicitStatus  // Assign ResponseStatus to component and ignore CascadingStatus injected by CascadingValue
```

Other attributes are added to its HTML element.
