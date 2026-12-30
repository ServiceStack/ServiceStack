# Modal Components

These components need an interactive render mode.

## ModalDialog

```razor
<PrimaryButton onclick="() => show = true">Open Dialog</PrimaryButton>

@if (show)
{
    <ModalDialog Id="hello" Show="true" Close="() => show = false" SizeClass="sm:max-w-md sm:w-full">
        <div class="p-8">
            <Heading3>Hello Blazor!</Heading3>
            <p>Close it with the button or by clicking outside of it.</p>
        </div>
    </ModalDialog>
}

@code {
    bool show;
}
```

Use `SizeClass` to change its size.

### Keyboard

`ModalDialog`, `SlideOver` and the dialogs of other components:

 - Move focus into the dialog when it's opened, to the element with `autofocus` if it has one
 - Keep `Tab` inside the dialog
 - Close the top dialog with `Escape`
 - Return focus to where it was when the dialog is closed

This needs the [servicestack-blazor.js](install.md) script.

### DialogFocus

Adds the same keyboard support to your own dialogs. Put it inside an element with `role="dialog"`:

```razor
@if (show)
{
    <div role="dialog" aria-modal="true" class="fixed inset-0 z-10 bg-white dark:bg-black">
        <DialogFocus Close="() => show = false" />
        <h2>Settings</h2>
        <SecondaryButton onclick="() => show = false">Close</SecondaryButton>
    </div>
}

@code {
    bool show;
}
```

## SlideOver

A panel on the right of the page, for longer content and forms:

```razor
<PrimaryButton onclick="() => show = true">Open Panel</PrimaryButton>

@if (show)
{
    <SlideOver Title="Booking" SubHeading="Details of this booking" Done="() => show = false">
        <div class="p-6 space-y-6">
            <TextInput @bind-Value="name" Id="name" />
            <SelectInput @bind-Value="room" Id="roomType" Options=@(Enum.GetValues<RoomType>()) />
        </div>
    </SlideOver>
}

@code {
    bool show;
    string? name = "First Booking!";
    RoomType room = RoomType.Queen;
}
```

| Parameter | Description |
|---|---|
| `Title`, `SubHeading` | Text to show at the top |
| `Done` | Called when it's closed |
| `ShowTitlebar`, `ShowCloseButton`, `ShowFooter` | Set to `false` to hide them |
| `SlideOverClass`, `PanelClass`, `FormClass` | Replace the classes of its elements |

## ConfirmDelete

A delete button that's only enabled after it's confirmed:

```razor
<ConfirmDelete OnDelete="() => deleted = true" />

@if (deleted)
{
    <p class="mt-4">Deleted!</p>
}

@code {
    bool deleted;
}
```

Use `Label` and `ConfirmLabel` to change its text.

## EnsureAccess

Tells users why they can't access something, and lets them sign in when they haven't yet:

```razor
<EnsureAccess Title="Bookings" HtmlMessage="Requires the <b>Employee</b> Role" />
```

<!-- API reference, generated from the source by scripts/docs.mjs -->

## API Reference

### ModalDialog

Display ChildContent in a Modal Dialog

```csharp
string Id  // required
bool Show  // required
RenderFragment ChildContent  // required
EventCallback Close
string SizeClass  // default: CssDefaults.Modal.SizeClass
```

### SlideOver

Display ChildContent in a Slide Over Dialog

```csharp
RenderFragment ChildContent  // required
string SlideOverClass  // default: CssDefaults.SlideOver.SlideOverClass
string DialogClass  // default: CssDefaults.SlideOver.DialogClass
string PanelClass  // default: CssDefaults.SlideOver.PanelClass
string FormClass  // default: CssDefaults.SlideOver.FormClass
string TitlebarClass  // default: CssDefaults.SlideOver.TitlebarClass
string HeadingClass  // default: CssDefaults.SlideOver.HeadingClass
string CloseButtonClass  // default: CssDefaults.SlideOver.CloseButtonClass
string? Title
string? SubHeading
bool ShowTitlebar  // default: true
bool ShowCloseButton  // default: true
bool ShowFooter  // default: true
EventCallback Done
```

### DialogFocus

Manages the keyboard for the element with role="dialog" it's inside of: moves focus into the dialog when it's opened, keeps it there, closes the top dialog with Escape and returns focus to where it was when it's closed

```csharp
bool Active  // default: true. Whether the dialog is open
EventCallback Close  // When the user closes the dialog with Escape
```

### ConfirmDelete

Require explicit confirmation before deleting

```csharp
EventCallback OnDelete  // required
string Label  // default: "Delete"
string ConfirmLabel  // default: "confirm"
RenderFragment? ChildContent
```

### EnsureAccess

Redirect to Sign In page if not authenticated or show access denied message if unauthorized

```csharp
string HtmlMessage  // required
EventCallback Done
string? Title
string? SubHeading
```
