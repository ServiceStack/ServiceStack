# Navigation Components

## PrimaryButton and SecondaryButton

They render a link when they have a `href`, otherwise a button:

```razor
<PrimaryButton onclick="() => count++">Clicked @count times</PrimaryButton>

<SecondaryButton href="/gallery" class="mx-2">Gallery</SecondaryButton>

@code {
    int count = 0;
}
```

Set `type="submit"` to submit a form. Use `Style` to change the color of a `PrimaryButton`:

```razor
<div class="flex flex-wrap gap-4">
    <PrimaryButton>Default</PrimaryButton>
    <PrimaryButton Style="ButtonStyle.Blue">Blue</PrimaryButton>
    <PrimaryButton Style="ButtonStyle.Purple">Purple</PrimaryButton>
    <PrimaryButton Style="ButtonStyle.Red">Red</PrimaryButton>
    <PrimaryButton Style="ButtonStyle.Green">Green</PrimaryButton>
    <PrimaryButton Style="ButtonStyle.Sky">Sky</PrimaryButton>
    <PrimaryButton Style="ButtonStyle.Cyan">Cyan</PrimaryButton>
</div>
```

## TextLink and HyperLink

```razor
<TextLink href="/gallery" class="text-xl">Component Gallery</TextLink>

<div class="mt-4 flex gap-4">
    <HyperLink href="/gallery">Default</HyperLink>
    <HyperLink href="/gallery" Style="LinkStyle.Blue">Blue</HyperLink>
    <HyperLink href="/gallery" Style="LinkStyle.Red">Red</HyperLink>
    <HyperLink href="/gallery" Style="LinkStyle.Green">Green</HyperLink>
    <HyperLink href="/gallery" Style="LinkStyle.Sky">Sky</HyperLink>
</div>
```

## Tabs

Shows the content of one tab at a time. The selected tab is kept in the URL, e.g. `?tab=RoomService`:

```razor
<Tabs Label="Booking">
    <Tab Name="Details">
        <TextInput @bind-Value="name" Id="name" Label="Guest" />
    </Tab>
    <Tab Name="RoomService">
        <p>Breakfast at 8:00 AM</p>
    </Tab>
    <Tab Name="Invoices" Title="Invoices (2)">
        <TextLink href="/invoices/1">March</TextLink>, <TextLink href="/invoices/2">April</TextLink>
    </Tab>
</Tabs>

@code {
    string? name = "First Booking!";
}
```

| Parameter | Description |
|---|---|
| `Param` | The query string parameter to use. Give each `Tabs` in a page its own. Default: `tab` |
| `Url` | Set to `false` to not use the URL |
| `ClearQuery` | Remove other query string parameters when changing tabs, e.g. when each tab has an `AutoQuerySchema` |
| `Selected`, `SelectedChanged` | The `Name` of the selected tab. Use `@bind-Selected` to read or change it |
| `Label` | Describes the tabs to screen readers |
| `TabClass`, `ActiveTabClass`, `InactiveTabClass`, `BodyClass` | Replace the classes of its elements |

Tabs are links, so they also work in pages with static rendering when using the URL. When they have focus, use the left and right arrow keys to change tabs.

## Breadcrumbs

```razor
<Breadcrumbs HomeHref="/">
    <Breadcrumb href="/gallery">gallery</Breadcrumb>
    <Breadcrumb href="/gallery/navigation">navigation</Breadcrumb>
    <Breadcrumb>Breadcrumbs</Breadcrumb>
</Breadcrumbs>
```

## NavList

A list of links with a description and an icon, which can be a Data Model's `Icon`, an SVG in `IconSvg` or an image in `IconSrc`:

```razor
<NavList Title="Booking APIs">
    <NavListItem Title="Bookings" href="/grid/bookings" Icon=@typeof(Booking).GetIcon()>
        Create and manage Bookings
    </NavListItem>
    <NavListItem Title="Coupons" href="/grid/coupons" Icon=@typeof(Coupon).GetIcon()>
        Create and manage discount Coupons
    </NavListItem>
</NavList>
```

## Icon

Renders an SVG, a Data Model's icon or an image:

```razor
<div class="flex items-center gap-6">
    <Icon class="h-10 w-10 text-indigo-600" Svg=@Icons.Booking />
    <Icon class="h-10 w-10" Image=@typeof(Contact).GetIcon() />
    <Icon class="h-10 w-10 rounded-full" Src="/profiles/1.jpg" Alt="Profile" />
</div>
```

## Headings

```razor
<Heading1>Heading 1</Heading1>
<Heading2>Heading 2</Heading2>
<Heading3>Heading 3</Heading3>
<Heading4>Heading 4</Heading4>
```

<!-- API reference, generated from the source by scripts/docs.mjs -->

## API Reference

### Tabs

Shows the content of one Tab at a time. The selected tab is kept in the URL, so it can be linked to

```csharp
RenderFragment ChildContent  // required
string Id  // default: "tabs". The prefix for the ids of its elements
string Param  // default: "tab". The query string param with the selected tab, use a different one for each Tabs in a page
bool Url  // default: true. Whether to keep the selected tab in the URL
bool ClearQuery  // Whether to remove other query string params when changing tabs, e.g. the filters of an AutoQuerySchema in each tab
string? Selected  // The Name of the selected tab. Default: the tab in the URL or the first tab
EventCallback<string> SelectedChanged
string? Label  // Describes the tabs to screen readers
string TabClass  // default: CssDefaults.Tabs.TabClass
string ActiveTabClass  // default: CssDefaults.Tabs.ActiveTabClass
string InactiveTabClass  // default: CssDefaults.Tabs.InactiveTabClass
string BodyClass  // default: CssDefaults.Tabs.BodyClass
```

### Tab

A tab in Tabs

```csharp
string Name  // required. Identifies the tab, e.g. in the URL
string? Title  // The text to show. Default: its Name in words
RenderFragment? ChildContent
```

### PrimaryButton

Render a Primary Tailwind Link or Button

```csharp
RenderFragment? ChildContent  // required
string type  // default: "button"
string? href
string? title
string? target
ButtonStyle Style  // default: ButtonStyle.Indigo
EventCallback<MouseEventArgs> onclick
```

Other attributes are added to its HTML element.

### SecondaryButton

Render a normal Tailwind Link or Button

```csharp
RenderFragment? ChildContent  // required
string type  // default: "button"
string? href
string? title
string? target
EventCallback<MouseEventArgs> onclick
```

Other attributes are added to its HTML element.

### TextLink

Render a tailwind hyper link

```csharp
string href
RenderFragment? ChildContent
string? title
string? target
EventCallback<MouseEventArgs> onclick
```

### HyperLink

```csharp
RenderFragment? ChildContent  // required
LinkStyle Style  // default: LinkStyle.Indigo
```

Other attributes are added to its HTML element.

### Breadcrumbs

Create a Tailwind Breadcrumb component

```csharp
string HomeHref  // default: "/"
string HomeLabel  // default: "Home"
RenderFragment ChildContent
```

### Breadcrumb

```csharp
string href
RenderFragment? ChildContent
string? title
```

### NavList

```csharp
string? Title
RenderFragment? ChildContent
```

### NavListItem

```csharp
string? Title  // required
string? href  // required
RenderFragment? ChildContent
ImageInfo? Icon
string? IconSvg
string? IconSrc
string? IconAlt
```

### Icon

Display Customizable Icon

```csharp
string? Svg
string? Src
string? Alt
ImageInfo? Image
```

### Heading1

```csharp
RenderFragment? ChildContent  // required
```

Other attributes are added to its HTML element.
