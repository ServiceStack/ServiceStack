# Autocomplete Component

`Autocomplete` searches a list of any type. Use `Match` to choose how it's searched and `<Item>` to render each option. More options are loaded as you scroll.

Bind to `Value` to select one item, or `Values` to select many:

```razor
@inherits AppAuthComponentBase

<div class="space-y-6">
    <Autocomplete T="Contact" Options="contacts" @bind-Value="contact" Id="contact" Label="Contact"
        Match="(x, value) => x!.DisplayName.Contains(value, StringComparison.OrdinalIgnoreCase)"
        placeholder="Select Contact">
        <Item>
            <div class="flex items-center">
                <Icon class="h-6 w-6 flex-shrink-0 rounded-full" Src=@context.ProfileUrl />
                <span class="ml-3 truncate">@context.DisplayName</span>
            </div>
        </Item>
    </Autocomplete>

    <Autocomplete Options="contacts" @bind-Values="selected" Id="contacts" Label="Contacts"
        Match="(x, value) => x!.DisplayName.Contains(value, StringComparison.OrdinalIgnoreCase)"
        placeholder="Select Contacts">
        <Item>
            <span class="block truncate">@context.DisplayName</span>
        </Item>
    </Autocomplete>
    <p>Selected: @(selected.Count > 0 ? string.Join(", ", selected.Select(x => x.DisplayName)) : "none")</p>
</div>

@code {
    List<Contact> contacts = new();
    Contact? contact;
    List<Contact> selected = new();

    protected override async Task OnInitializedAsync()
    {
        var api = await ApiAsync(new QueryContacts());
        contacts = api.Response?.Results ?? new();
    }
}
```

| Parameter | Description |
|---|---|
| `Options` | The items to choose from |
| `Match` | A function that returns whether an item matches the search text |
| `Item` | How to render each item |
| `Value`, `Values` | The selected item or items |

<!-- API reference, generated from the source by scripts/docs.mjs -->

## API Reference

### Autocomplete<T>

```csharp
Func<T, string, bool>? Match  // required
RenderFragment<T>? Item  // required
int ViewCount  // default: 100
int PageSize  // default: 8
bool Multiple
List<T> Options  // default: new()
List<T> Values  // default: new()
T? Value
Expression<Func<T?>> ValueExpression
EventCallback<T?> ValueChanged
Expression<Func<List<T>>>? ValuesExpression
EventCallback<List<T>> ValuesChanged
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
