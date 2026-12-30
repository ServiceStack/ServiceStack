# FileInput Component

`FileInput` selects files to upload and previews the current ones. Use `Value` for the path of a single file or `Files` for a list:

```razor
<div class="space-y-8">
    <FileInput Id="photo" @bind-Value="photo" Accept="image/*" />
    <FileInput Id="attachments" Multiple="true" Files=@files />
</div>

@code {
    string? photo = "/profiles/1.jpg";

    List<UploadedFile> files = [
        new() { FileName = "profile.jpg", FilePath = "/profiles/2.jpg", ContentLength = 24_000 },
        new() { FileName = "hosting.md", FilePath = "/content/hosting.md", ContentLength = 3_500 },
    ];
}
```

| Parameter | Description |
|---|---|
| `Value`, `Values` | Path or paths of the current files |
| `File`, `Files` | Current files with their name, path and size |
| `Multiple` | Allow selecting more than one file |
| `Accept` | Types of files to allow, e.g. `image/*` |
| `OnInput` | Called when files are selected |

## Managed File Uploads

Auto Forms use `FileInput` for properties with `[Input(Type="file")]`. Add `[UploadTo]` to save the files with [Managed File Uploads](https://docs.servicestack.net/locode/files-overview), which populates the property with their path:

```csharp
public class UpdateJobApplication : IPatchDb<JobApplication>, IReturn<JobApplication>
{
    public int Id { get; set; }
    public int? JobId { get; set; }
    public int? ContactId { get; set; }

    [Input(Type = "file"), UploadTo("applications")]
    public List<JobApplicationAttachment>? Attachments { get; set; }
}
```

See [Upload files from Blazor](https://docs.servicestack.net/locode/files-blazor) to upload files from your own forms.

<!-- API reference, generated from the source by scripts/docs.mjs -->

## API Reference

### FileInput

File Input Control

```csharp
bool Multiple
string? Accept
string? Value
ICollection<string>? Values
UploadedFile? File
ICollection<UploadedFile>? Files
EventCallback<InputFileChangeEventArgs> OnInput
Expression<Func<string>>? ValueExpression  // Gets or sets an expression that identifies the bound value.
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
