# Alert Components

## Alert

```razor
<div class="space-y-4">
    <Alert>Requires <b>Employee</b> Role</Alert>
    <Alert Type="AlertType.Information">Your trial ends in <b>7 days</b></Alert>
    <Alert Type="AlertType.Success">Your changes were saved</Alert>
    <Alert Type="AlertType.Error">Payment was declined</Alert>
</div>
```

Use `HtmlMessage` when the message is a string of HTML. It isn't encoded, so never include text from users in it:

```razor
<Alert HtmlMessage="Requires the <b>Employee</b> Role" />
```

## AlertSuccess

A message that users can dismiss:

```razor
<AlertSuccess Message="Order was received" />
```

## ErrorSummary

Shows an API's error:

```razor
<ErrorSummary Status=@status />

@code {
    ResponseStatus status = new() { ErrorCode = "Forbidden", Message = "Requires Employee Role" };
}
```

In a form, use `Except` to leave out the errors of fields that [show their own](form-inputs.md#validation).

## Loading

```razor
<Loading Message="Loading bookings..." />
```

<!-- API reference, generated from the source by scripts/docs.mjs -->

## API Reference

### Alert

Show Alert Message

```csharp
string HtmlMessage
RenderFragment? ChildContent
AlertType Type  // default: AlertType.Warning
```

Other attributes are added to its HTML element.

### AlertSuccess

Show Alert Success Message

```csharp
string Message
RenderFragment? ChildContent
ResponseStatus? Status  // Directly assing a Response Status to this component
ResponseStatus? ExplicitStatus  // Assign ResponseStatus to component and ignore CascadingStatus injected by CascadingValue
```

### ErrorSummary

Display Summary Error Message from failed API Response

```csharp
string[]? Except  // Do not show Field Error Messages for specified visible fields which will display them
ResponseStatus? Status  // Directly assing a Response Status to this component
ResponseStatus? ExplicitStatus  // Assign ResponseStatus to component and ignore CascadingStatus injected by CascadingValue
```

### Loading

Show Loading animation whilst waiting for a long operation to complete

```csharp
string Message  // default: "Loading..."
string ImageClass  // default: "w-6 h-6"
```
