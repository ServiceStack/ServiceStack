using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ServiceStack.Blazor;

/// <summary>
/// Converts between typed DTOs and the values edited in a schema form
/// </summary>
public static class SchemaForms
{
    /// <summary>
    /// The values of a row to edit. Dates with a timezone are changed to the user's local time
    /// </summary>
    public static JsonObject ToFormData(ApiSchema schema, object? row, TimeZoneInfo timeZone)
    {
        var values = ToValues(schema, row);
        foreach (var prop in schema.Properties.Where(x => x.IsDateTime))
        {
            if (values[prop.Name].ToText() is { } value)
                values[prop.Name] = ToLocalDateTime(value, timeZone);
        }
        foreach (var prop in schema.Properties.Where(x => x.Format == "time"))
        {
            if (values[prop.Name].ToText() is { } value)
                values[prop.Name] = ToTime(value);
        }
        return values;
    }

    /// <summary>
    /// The values a DTO has for the properties in a schema
    /// </summary>
    public static JsonObject ToValues(ApiSchema schema, object? row)
    {
        var to = new JsonObject();
        if (row == null)
            return to;
        var values = JsonSerializer.SerializeToNode(row, row.GetType(), SchemaJson.Options).ToSchemaCase(schema.Json)!.AsObject();
        foreach (var prop in schema.Properties)
        {
            if (values[prop.Name] is { } value)
                to[prop.Name] = value.Clone();
        }
        return to;
    }

    /// <summary>
    /// The values to send to an API. Patch APIs are only sent what changed, with the fields that were emptied in Reset
    /// </summary>
    public static SchemaRequest CreateRequest(ApiSchema schema, JsonObject data, TimeZoneInfo timeZone,
        object? original = null, string? primaryKey = null)
    {
        var values = original != null ? ToValues(schema, original) : null;
        var isPatch = schema.Operation == "Patch" && values != null;
        var body = new JsonObject();
        var reset = new List<string>();

        foreach (var prop in schema.Properties)
        {
            var was = values?[prop.Name];
            var value = data[prop.Name];
            if (prop.IsDateTime && value.ToText() is { } date)
                value = FromLocalDateTime(date, was.ToText(), prop.Utc, timeZone);

            // Keep times that weren't changed
            if (prop.Format == "time" && value.ToText() is { } time && was.ToText() is { } wasTime && time == ToTime(wasTime))
                value = was;

            if (!value.IsEmpty())
            {
                var isKey = prop.Name.Equals(primaryKey, StringComparison.OrdinalIgnoreCase);
                if (!isPatch || isKey || value!.ToJsonString() != was?.ToJsonString())
                    body[prop.Name] = value.Clone();
            }
            else if (isPatch && !was.IsEmpty())
            {
                reset.Add(prop.Name);
            }
        }
        return new SchemaRequest(body, reset);
    }

    /// <summary>
    /// The default values of a new form
    /// </summary>
    public static JsonObject ToDefaults(ApiSchema schema)
    {
        var to = new JsonObject();
        foreach (var prop in schema.Properties)
        {
            if (prop.Json["default"] is { } value)
                to[prop.Name] = value.Clone();
            // Required lists show their first value as selected
            else if (prop.Required && !prop.Multiple && prop.Entries.Count > 0)
                to[prop.Name] = prop.Entries[0].Key;
        }
        return to;
    }

    /// <summary>
    /// The error to show when a form's values can't be sent, with the field that has the invalid value
    /// </summary>
    public static ResponseStatus ToStatus(Exception e)
    {
        if (e is JsonException { Path: { } path } && path.TrimStart('$', '.') is { Length: > 0 } field)
        {
            var name = field.LeftPart('.').LeftPart('[');
            var message = $"{TextUtils.Humanize(name)} is not valid";
            return new ResponseStatus(ErrorUtils.FieldErrorCode, message)
            {
                Errors = new() { new() { ErrorCode = "Invalid", FieldName = field, Message = message } },
            };
        }
        return ErrorUtils.CreateError(e);
    }

    static readonly Regex UnzonedDate = new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d+)?)?$");
    static readonly Regex ZonedDate = new(@"^\d{4}-\d{2}-\d{2}T.*(Z|[+-]\d{2}:?\d{2})$", RegexOptions.IgnoreCase);
    // Dates saved as midnight UTC don't have a time, so need to be the same day in every timezone
    static readonly Regex CalendarDate = new(@"^\d{4}-\d{2}-\d{2}([T ]00:00(:00(\.0+)?)?(Z|[+-]00:00))?$");

    // APIs return times as durations, e.g. PT4H5M is 04:05
    static string ToTime(string value)
    {
        if (!value.StartsWith('P'))
            return value;
        var time = System.Xml.XmlConvert.ToTimeSpan(value);
        return time.ToString(time.Seconds == 0 && time.Milliseconds == 0 ? @"hh\:mm" : @"hh\:mm\:ss\.FFFFFFF", CultureInfo.InvariantCulture).TrimEnd('.');
    }

    /// <summary>
    /// Change a date that has a timezone to the user's local time. Other dates are returned as they are
    /// </summary>
    public static string ToLocalDateTime(string value, TimeZoneInfo timeZone)
    {
        if (!ZonedDate.IsMatch(value)
            || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return value;
        var local = CalendarDate.IsMatch(value) ? date.UtcDateTime : TimeZoneInfo.ConvertTime(date, timeZone).DateTime;
        return local.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Change the local time entered in a form to what's sent to the API. It's only changed to UTC when the date it
    /// replaces has a timezone or, if there isn't one, when the App uses UTC dates.
    /// Returns the original date if it wasn't changed, so that saving a form doesn't modify it
    /// </summary>
    public static string FromLocalDateTime(string value, string? original, bool utc, TimeZoneInfo timeZone)
    {
        if (!string.IsNullOrEmpty(original) && SameLocalTime(value, ToLocalDateTime(original, timeZone)))
            return original;
        if (!UnzonedDate.IsMatch(value) || (string.IsNullOrEmpty(original) ? !utc : !ZonedDate.IsMatch(original)))
            return value;
        if (!DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return value;
        // Times skipped when clocks go forward are moved forward, as browsers do
        if (timeZone.IsInvalidTime(local))
            local = local.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(local, timeZone).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
    }

    // Inputs only have minutes
    static bool SameLocalTime(string value, string original) => value == original
        || (value.Length == 16 && original.StartsWith(value, StringComparison.Ordinal));
}

/// <summary>
/// The values to send to an API
/// </summary>
public class SchemaRequest
{
    public JsonObject Body { get; }
    public List<string> Reset { get; }

    public SchemaRequest(JsonObject body, List<string> reset)
    {
        Body = body;
        Reset = reset;
    }

    public object ToDto(Type requestType) => Body.Deserialize(requestType, SchemaJson.Options)!;
}
