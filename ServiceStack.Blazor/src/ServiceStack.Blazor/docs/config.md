# BlazorConfig

Change the defaults of all components with `BlazorConfig` in `Program.cs`:

```csharp
BlazorConfig.Set(new() {
    Services = app.Services,
    JSParseObject = JS.ParseObject,
    IsDevelopment = app.Environment.IsDevelopment(),
    EnableLogging = app.Environment.IsDevelopment(),
    EnableVerboseLogging = app.Environment.IsDevelopment(),
    RedirectSignIn = "/Account/Login",
    AutoQueryGridDefaults = new() {
        ShowCopyApiUrl = false,
    }
});
```

| Property | Description |
|---|---|
| `Services` | Used to resolve your App's dependencies |
| `IsWasm` | Set to `true` in Blazor WASM Apps |
| `RedirectSignIn` | The page to sign in with. Default: `/signin` |
| `MaxFieldLength` | Truncate formatted values longer than this. Default: `150` |
| `MaxNestedFields`, `MaxNestedFieldLength` | Limits for formatted objects. Default: `2` fields of `30` characters |
| `DefaultProfileUrl` | Image to use for users without one |
| `AutoQueryGridDefaults` | Default options of each [AutoQueryGrid](autoquerygrid.md) |

## Asset Paths

Use these when images and uploaded files aren't served by your Blazor App:

| Property | Description |
|---|---|
| `AssetsBasePath` | Prefix to add to relative URLs, e.g. of a CDN |
| `FallbackAssetsBasePath` | Prefix to use when the image can't be loaded, e.g. when it hasn't been copied to the CDN yet |
| `AssetsPathResolver`, `FallbackPathResolver` | Functions to use instead |

## Change Styles

The classes of many components are static properties you can change for your whole App in `Program.cs`:

```csharp
Heading1.Classes = "mb-4 text-3xl font-bold text-gray-900 dark:text-gray-50";
ErrorSummary.Classes = "bg-red-50 dark:bg-red-200 rounded-md p-4";
```
