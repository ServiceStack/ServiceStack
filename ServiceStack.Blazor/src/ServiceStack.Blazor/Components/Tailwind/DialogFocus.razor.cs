using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace ServiceStack.Blazor.Components.Tailwind;

/// <summary>
/// Manages the keyboard for the element with role="dialog" it's inside of: moves focus into the dialog when it's opened, 
/// keeps it there, closes the top dialog with Escape and returns focus to where it was when it's closed
/// </summary>
public partial class DialogFocus : UiComponentBase
{
    /// <summary>
    /// Whether the dialog is open
    /// </summary>
    [Parameter] public bool Active { get; set; } = true;
    /// <summary>
    /// When the user closes the dialog with Escape
    /// </summary>
    [Parameter] public EventCallback Close { get; set; }

    readonly string id = Guid.NewGuid().ToString("N");
    ElementReference marker;
    DotNetObjectReference<DialogFocus>? dotnetRef;
    bool opened;
    bool closing;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);
        if (Active == opened)
            return;
        opened = Active;
        if (opened)
            await InvokeJsAsync("JS.openDialog", id, marker, dotnetRef ??= DotNetObjectReference.Create(this));
        else
            await InvokeJsAsync("JS.closeDialog", id);
    }

    [JSInvokable]
    public async Task OnEscape()
    {
        // Dialogs can take a while to close when they're animated
        if (closing || !Active)
            return;
        closing = true;
        try
        {
            await InvokeAsync(() => Close.InvokeAsync());
        }
        finally
        {
            closing = false;
        }
    }

    async Task InvokeJsAsync(string fn, params object?[] args)
    {
        try
        {
            await JS.InvokeVoidAsync(fn, args);
        }
        // Dialogs can still be used with a mouse in Apps with an older servicestack-blazor.js, or after they're disconnected
        catch (Exception e) when (e is JSException or JSDisconnectedException or OperationCanceledException or ObjectDisposedException)
        {
            if (e is JSException)
                BlazorUtils.LogError(e, "{0} failed: {1}", fn, e.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (opened)
        {
            opened = false;
            await InvokeJsAsync("JS.closeDialog", id);
        }
        dotnetRef?.Dispose();
        GC.SuppressFinalize(this);
    }
}
