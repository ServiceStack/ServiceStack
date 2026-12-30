using Microsoft.AspNetCore.Components;

namespace ServiceStack.Blazor.Components.Tailwind;

/// <summary>
/// A tab in Tabs
/// </summary>
public class Tab : ComponentBase, IDisposable
{
    [CascadingParameter] public Tabs? Tabs { get; set; }
    /// <summary>
    /// Identifies the tab, e.g. in the URL
    /// </summary>
    [Parameter, EditorRequired] public string Name { get; set; } = default!;
    /// <summary>
    /// The text to show. Default: its Name in words
    /// </summary>
    [Parameter] public string? Title { get; set; }
    [Parameter] public RenderFragment? ChildContent { get; set; }

    internal ElementReference Element;
    internal string Text => Title ?? TextUtils.Humanize(Name);
    bool added;

    protected override void OnParametersSet()
    {
        if (Tabs == null)
            throw new InvalidOperationException("<Tab> needs to be inside <Tabs>");
        if (added)
            return;
        added = true;
        Tabs.AddTab(this);
    }

    public void Dispose() => Tabs?.RemoveTab(this);
}
