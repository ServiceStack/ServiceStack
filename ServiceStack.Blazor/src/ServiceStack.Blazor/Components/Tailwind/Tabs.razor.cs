using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;

namespace ServiceStack.Blazor.Components.Tailwind;

/// <summary>
/// Shows the content of one Tab at a time. The selected tab is kept in the URL, so it can be linked to
/// </summary>
public partial class Tabs : UiComponentBase
{
    [Inject] public NavigationManager NavigationManager { get; set; } = default!;

    [Parameter, EditorRequired] public RenderFragment ChildContent { get; set; } = default!;
    /// <summary>
    /// The prefix for the ids of its elements
    /// </summary>
    [Parameter] public string Id { get; set; } = "tabs";
    /// <summary>
    /// The query string param with the selected tab, use a different one for each Tabs in a page
    /// </summary>
    [Parameter] public string Param { get; set; } = "tab";
    /// <summary>
    /// Whether to keep the selected tab in the URL
    /// </summary>
    [Parameter] public bool Url { get; set; } = true;
    /// <summary>
    /// Whether to remove other query string params when changing tabs, e.g. the filters of an AutoQuerySchema in each tab
    /// </summary>
    [Parameter] public bool ClearQuery { get; set; }
    /// <summary>
    /// The Name of the selected tab. Default: the tab in the URL or the first tab
    /// </summary>
    [Parameter] public string? Selected { get; set; }
    [Parameter] public EventCallback<string> SelectedChanged { get; set; }
    /// <summary>
    /// Describes the tabs to screen readers
    /// </summary>
    [Parameter] public string? Label { get; set; }
    [Parameter] public string TabClass { get; set; } = CssDefaults.Tabs.TabClass;
    [Parameter] public string ActiveTabClass { get; set; } = CssDefaults.Tabs.ActiveTabClass;
    [Parameter] public string InactiveTabClass { get; set; } = CssDefaults.Tabs.InactiveTabClass;
    [Parameter] public string BodyClass { get; set; } = CssDefaults.Tabs.BodyClass;

    readonly List<Tab> tabs = new();
    string? selectedName;
    string? lastSelected;
    string? path;

    static string PathOf(string uri) => uri.LeftPart('#').LeftPart('?');

    string PanelId => $"{Id}-panel";
    string TabId(Tab tab) => $"{Id}-{tab.Name}";
    Tab? Find(string? name) => name == null ? null : tabs.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    Tab? ActiveTab => Find(selectedName) ?? tabs.FirstOrDefault();

    // The first tab doesn't need to be in the URL
    string? HrefOf(Tab tab)
    {
        if (!Url)
            return null;
        var value = tab == tabs[0] ? null : tab.Name;
        return ClearQuery
            ? NavigationManager.GetUriWithQueryParameters(NavigationManager.Uri.LeftPart('?'), new Dictionary<string, object?> { [Param] = value })
            : NavigationManager.GetUriWithQueryParameter(Param, value);
    }

    string? NameInUrl() => Pcl.HttpUtility.ParseQueryString(new Uri(NavigationManager.Uri).Query)[Param];

    protected override void OnInitialized()
    {
        base.OnInitialized();
        if (!Url)
            return;
        selectedName = NameInUrl();
        path = PathOf(NavigationManager.Uri);
        NavigationManager.LocationChanged += OnLocationChanged;
    }

    protected override void OnParametersSet()
    {
        base.OnParametersSet();
        if (Selected == lastSelected)
            return;
        // The tab in the URL is used when the page is first opened
        if (lastSelected != null || selectedName == null)
            selectedName = Selected;
        lastSelected = Selected;
    }

    void OnLocationChanged(object? sender, LocationChangedEventArgs e) => InvokeAsync(async () =>
    {
        // The user is leaving the page
        if (PathOf(NavigationManager.Uri) != path)
            return;
        var name = NameInUrl() ?? tabs.FirstOrDefault()?.Name;
        if (Find(name) is not { } tab || tab == ActiveTab)
            return;
        await SetSelectedAsync(tab);
        StateHasChanged();
    });

    async Task SetSelectedAsync(Tab tab)
    {
        selectedName = lastSelected = tab.Name;
        await SelectedChanged.InvokeAsync(tab.Name);
    }

    /// <summary>
    /// Select a tab
    /// </summary>
    public async Task SelectAsync(Tab tab)
    {
        if (tab == ActiveTab)
            return;
        await SetSelectedAsync(tab);
        if (Url)
            NavigationManager.NavigateTo(HrefOf(tab)!);
    }

    async Task OnKeyDownAsync(KeyboardEventArgs e, Tab tab)
    {
        var move = e.Key switch { KeyCodes.ArrowLeft => -1, KeyCodes.ArrowRight => 1, _ => 0 };
        if (move == 0 || e.CtrlKey || e.AltKey || e.ShiftKey || e.MetaKey)
            return;
        var next = tabs[(tabs.IndexOf(tab) + move + tabs.Count) % tabs.Count];
        await SelectAsync(next);
        await next.Element.FocusAsync();
    }

    internal void AddTab(Tab tab)
    {
        tabs.Add(tab);
        // Required to render tabs when prerendering
        StateHasChanged();
    }

    internal void RemoveTab(Tab tab)
    {
        if (tabs.Remove(tab))
            StateHasChanged();
    }

    public void Dispose()
    {
        if (Url)
            NavigationManager.LocationChanged -= OnLocationChanged;
    }
}
