# TagInput Component

`TagInput` edits a list of strings, like tags or skills. Press enter or type a comma to add a tag:

```razor
<TagInput @bind-Value="skills" Id="skills" Label="Technology Skills" />

@code {
    List<string> skills = ["blazor", "c#", "servicestack"];
}
```

Use `Delimiters` to change which characters add a tag.

## Auto Forms

Use `[Input(Type="tag")]` to edit a property with a `TagInput` in [Auto Forms](autoform.md):

```csharp
public class UpdateContact : IPatchDb<Contact>, IReturn<Contact>
{
    public int Id { get; set; }

    [Input(Type = "tag"), FieldCss(Field = "col-span-12")]
    public List<string>? Skills { get; set; }
    //...
}
```

<!-- API reference, generated from the source by scripts/docs.mjs -->

## API Reference

### TagInput

```csharp
char[] Delimiters  // default: new[] { ',' }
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
