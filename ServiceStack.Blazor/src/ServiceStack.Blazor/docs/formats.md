# Format Components

## PreviewFormat

Formats a value for display:

```razor
<div class="space-y-4">
    <div><PreviewFormat Value="50" Format=Formats.Currency /></div>
    <div><PreviewFormat Value="1000000" Format=Formats.Bytes /></div>
    <div><PreviewFormat Value=@("/profiles/1.jpg") Format=Formats.Icon IconClass="w-20 h-20" /></div>
    <div><PreviewFormat Value=@("/profiles/1.jpg") Format=Formats.Icon IconClass="w-20 h-20 rounded-full" /></div>
    <div><PreviewFormat Value=@("/profiles/1.jpg") Format=Formats.Attachment /></div>
    <div><PreviewFormat Value=@("/content/hosting.md") Format=Formats.Attachment /></div>
    <div><PreviewFormat Value=@("https://servicestack.net/blazor") Format=Formats.Link /></div>
    <div><PreviewFormat Value=@("user@email.com") Format=Formats.LinkEmail /></div>
    <div><PreviewFormat Value=@("555 123 4567") Format=Formats.LinkPhone /></div>
</div>
```

## HtmlFormat

Renders any object as HTML:

```razor
<HtmlFormat Value=@Track.Results[0] />
```

Lists are rendered in a table:

```razor
<HtmlFormat Value=@Track.Results />
```

Including any nested objects and lists:

```razor
<HtmlFormat Value=@Create.Players />
```

<!-- API reference, generated from the source by scripts/docs.mjs -->

## API Reference

### PreviewFormat

Customize how Table Cell data are rendered into different UX-Friendly formats

```csharp
object? Value
string? IconClass  // default: CssDefaults.PreviewFormat.IconClass
string? IconRoundedClass  // default: CssDefaults.PreviewFormat.IconRoundedClass
string? ValueIconClass  // default: CssDefaults.PreviewFormat.ValueIconClass
FormatInfo? Format
bool IncludeIcon  // default: true
bool IncludeCount  // default: true
int MaxFieldLength  // default: BlazorConfig.Instance.MaxFieldLength
int MaxNestedFields  // default: BlazorConfig.Instance.MaxNestedFields
int MaxNestedFieldLength  // default: BlazorConfig.Instance.MaxNestedFieldLength
```

### HtmlFormat

Formats any Serializable object in a human-friendly HTML Format

```csharp
object? Value  // required
```

### CellFormat

```csharp
MetadataType Type  // required
MetadataPropertyType PropType  // required
object ModelValue  // required
object Value  // required
```
