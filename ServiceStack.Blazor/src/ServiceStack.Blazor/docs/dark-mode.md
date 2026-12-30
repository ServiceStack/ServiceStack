# Dark Mode

All components support Dark Mode:

## DarkModeToggle

Lets users choose, and remembers their choice in `localStorage`:

```razor
<DarkModeToggle />
```

It adds or removes the `dark` class on the `<html>` element, so you can use Tailwind's `dark:` modifier in your own components:

```razor
<div class="bg-white dark:bg-black text-gray-900 dark:text-gray-100"></div>
```

## Default Color Scheme

By default Apps use the color scheme of the user's device, until they choose one. Use `JS.init()` in `App.razor` to always use the same one:

```razor
<script>JS.init({ colorScheme:'dark' })</script>
```

Or `JS.init({ colorScheme:false })` to manage it yourself.

Add `?dark` or `?light` to a page's URL to open it in that color scheme.

<!-- API reference, generated from the source by scripts/docs.mjs -->

## API Reference

### DarkModeToggle

Button to Toggle BlazorConfig.HtmlClass to dark mode

No parameters.

### DarkModeToggleLite

No parameters.
