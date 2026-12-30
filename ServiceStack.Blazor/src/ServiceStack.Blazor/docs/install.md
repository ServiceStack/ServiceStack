# Install Blazor Components

[ServiceStack.Blazor](https://www.nuget.org/packages/ServiceStack.Blazor) is a library of Tailwind components for Blazor. They call your App's typed APIs, show their validation errors next to each field and support Dark Mode.

## New Projects

The [Blazor](https://docs.servicestack.net/templates/blazor-tailwind) project template is configured with everything on this page:

<div class="not-prose my-4">

```bash
npx create-net blazor MyApp
```

</div>

## Existing Projects

Add the package to your Blazor App:

```xml
<PackageReference Include="ServiceStack.Blazor" Version="10.*" />
```

Import its components in `_Imports.razor`:

```razor
@using ServiceStack
@using ServiceStack.Blazor
@using ServiceStack.Blazor.Components
@using ServiceStack.Blazor.Components.Tailwind
```

Register its API client and configure the components in `Program.cs`:

```csharp
services.AddBlazorServerIdentityApiClient(baseUrl);
services.AddLocalStorage();

//...
BlazorConfig.Set(new() {
    Services = app.Services,
    JSParseObject = JS.ParseObject,
    IsDevelopment = app.Environment.IsDevelopment(),
    EnableLogging = app.Environment.IsDevelopment(),
    EnableVerboseLogging = app.Environment.IsDevelopment(),
});
```

Then load its JavaScript library after Blazor's in `App.razor`:

```razor
<script src="_framework/blazor.web.js"></script>
<script src="js/servicestack-blazor.js"></script>
<script>JS.init()</script>
```

### Tailwind

Tailwind only generates the classes it finds, so your App needs a copy of the classes the components use. Save [tailwind.html](https://raw.githubusercontent.com/ServiceStack/ServiceStack/refs/heads/main/ServiceStack.Blazor/src/ServiceStack.Blazor/dist/tailwind.html) to `wwwroot/tailwind/ServiceStack.Blazor.html`, then rebuild your App's CSS:

```bash
npm run ui:build
```

The project templates download the latest copy each time `npm install` is run. Update it whenever you upgrade ServiceStack.Blazor, otherwise new components may be missing their styles.

## Interactive Components

Components that respond to users, like grids, forms and dialogs, need an interactive render mode:

```razor
@page "/bookings"
@rendermode RenderMode.InteractiveServer

<AutoQuerySchema Model="Booking" />
```

Components that only display content, like [Alerts](alerts.md), [Links](navigation.md) and [Formats](formats.md), can also be used in statically rendered pages.

## Calling APIs

Inherit `AppComponentBase` to call APIs with `ApiAsync`, or `AppAuthComponentBase` in components that need an authenticated user:

```razor
@inherits AppAuthComponentBase

@foreach (var booking in api.Response?.Results ?? [])
{
    <p>@booking.Name</p>
}

@code {
    ApiResult<QueryResponse<Booking>> api = new();

    protected override async Task OnInitializedAsync()
    {
        api = await ApiAsync(new QueryBookings());
    }
}
```

`ApiAsync` doesn't throw when an API fails. Its error is in `api.Error`, which can be used to show [validation errors](form-inputs.md#validation).
