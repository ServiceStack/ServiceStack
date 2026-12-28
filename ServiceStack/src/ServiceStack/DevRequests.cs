#if NET8_0_OR_GREATER
#nullable enable

using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using ServiceStack.Text;
using ServiceStack.Web;
using JsonObject = System.Text.Json.Nodes.JsonObject;
using JsonValue = System.Text.Json.Nodes.JsonValue;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace ServiceStack;

/// <summary>
/// The latest failed requests with their input and the SQL that failed, for /_dev/requests.
/// Only kept in memory. What Agents read is sent to their model provider, so this hides more than it needs to.
/// </summary>
internal sealed class DevRequests(DevFeature feature) : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private const string Hidden = "(hidden)";
    private const int MaxStringLength = 200;
    private const int MaxItems = 10;
    private const int MaxSqlLength = 4000;
    private const int MaxDepth = 32;

    private record FailedSql(string Sql, List<KeyValuePair<string, object?>> Params);

    private readonly ConditionalWeakTable<Exception, FailedSql> failedSql = new();
    private readonly ConditionalWeakTable<Exception, DevRequest> recorded = new();
    private readonly List<DevRequest> requests = [];
    private readonly List<IDisposable> subscriptions = [];
    private int lastId;

    /// <summary>
    /// Add the failed request, or update the last one if it's the same failure
    /// </summary>
    public DevRequest Add(IRequest req, object? dto, Exception ex, string? at)
    {
        lock (requests)
        {
            // The same Exception can be reported by both the Service and the Request
            if (recorded.TryGetValue(ex, out var existing))
                return existing;
        }

        var status = ex.ToResponseStatus();
        var secrets = new Secrets();
        var entry = new DevRequest {
            LastSeen = DateTime.UtcNow,
            Count = 1,
            Request = $"{req.Verb} {req.PathInfo}",
            Status = ex.ToStatusCode(),
            RequestType = dto?.GetType().Name,
            Input = GetInput(req, dto, secrets),
            At = at,
        };
        entry.Error = Truncate(secrets.Remove($"{ex.GetType().Name}: {ex.Message}"), MaxSqlLength);
        if (status?.Errors?.Count > 0)
        {
            entry.Errors = status.Errors.Take(MaxItems).Select(x => new DevRequestError(
                x.FieldName, x.ErrorCode, Truncate(secrets.Remove(x.Message ?? ""), MaxStringLength))).ToList();
        }

        if (FindSql(ex) is {} sql)
        {
            entry.Sql = Truncate(secrets.Remove(sql.Sql), MaxSqlLength);
            if (sql.Params.Count > 0)
            {
                entry.SqlParams = new();
                foreach (var param in sql.Params)
                    entry.SqlParams[param.Key] = secrets.ToParamValue(param.Value);
            }
        }

        lock (requests)
        {
            var same = requests.FirstOrDefault(x => x.Request == entry.Request && x.Error == entry.Error && x.At == entry.At);
            entry.Id = same?.Id ?? ++lastId;
            entry.Count += same?.Count ?? 0;
            if (same != null)
                requests.Remove(same);
            requests.Add(entry);

            // Expected errors never replace unexpected ones
            var expected = requests.Where(x => x.Status < 500).ToList();
            if (expected.Count > feature.MaxRequests / 2 || (expected.Count > 0 && requests.Count > feature.MaxRequests))
                requests.Remove(expected[0]);
            else if (requests.Count > feature.MaxRequests)
                requests.RemoveAt(0);

            recorded.AddOrUpdate(ex, entry);
        }
        return entry;
    }

    /// <summary>
    /// Latest first
    /// </summary>
    public List<DevRequest> GetAll()
    {
        lock (requests)
            return Enumerable.Reverse(requests).ToList();
    }

    private object? GetInput(IRequest req, object? dto, Secrets secrets)
    {
        var requestType = dto?.GetType();
        if (requestType != null && GetHiddenTypes().Any(x => x.IsAssignableFrom(requestType)))
        {
            secrets.HideAll = true;
            return Hidden;
        }

        // Find what's secret first, as other properties can contain the same value
        GetVisibleInput(req, dto, secrets);
        return GetVisibleInput(req, dto, secrets);
    }

    private object? GetVisibleInput(IRequest req, object? dto, Secrets secrets)
    {
        secrets.ClearShown();
        var to = new JsonObject();
        if (dto != null)
        {
            try
            {
                var options = TextConfig.SystemJsonOptions;
                if (JsonSerializer.SerializeToNode(dto, dto.GetType(), options) is JsonObject json)
                    to = (JsonObject)Redact(json, dto.GetType(), options, secrets, 0)!;
            }
            catch (Exception e)
            {
                secrets.HideAll = true; // unknown what's in it
                return $"(could not be read: {e.GetType().Name})";
            }
        }

        // e.g. AutoQuery filters that aren't properties of the Request DTO
        foreach (var name in req.QueryString.AllKeys)
        {
            if (string.IsNullOrEmpty(name) || to.Any(x => x.Key.Equals(name, StringComparison.OrdinalIgnoreCase)))
                continue;
            var value = req.QueryString[name] ?? "";
            to[name] = IsSecret(name) || name.StartsWith("ss-", StringComparison.OrdinalIgnoreCase)
                ? secrets.Hide(value)
                : secrets.Show(value);
        }
        return to.Count > 0 ? to : null;
    }

    private static List<Type> GetHiddenTypes() => 
        HostContext.GetPlugin<RequestLogsFeature>()?.HideRequestBodyForRequestDtoTypes is {} types
            ? [..types, typeof(Authenticate), typeof(Register)]
            : [typeof(Authenticate), typeof(Register)];

    private bool IsSecret(string name)
    {
        name = name.Replace("_", "").Replace("-", "");
        return feature.HidePropertiesContaining.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase));
    }

    private JsonNode? Redact(JsonNode? node, Type? type, JsonSerializerOptions options, Secrets secrets, int depth)
    {
        if (depth > MaxDepth)
            return "(too deep)";

        switch (node)
        {
            case JsonObject obj:
            {
                var typeInfo = type != null ? options.GetTypeInfo(type) : null;
                var props = typeInfo?.Kind == JsonTypeInfoKind.Object ? typeInfo.Properties : null;
                var valueType = typeInfo?.Kind == JsonTypeInfoKind.Dictionary
                    ? DevFeature.GetGenericArgument(type!, typeof(IDictionary<,>), 1)
                    : null;
                var hiddenFields = type?.GetCustomAttributes<FieldAttribute>(true)
                    .Where(x => IsPassword(x) && x.Name != null).Select(x => x.Name!).ToList();
                var to = new JsonObject();
                foreach (var entry in obj)
                {
                    if (to.Count >= MaxItems && props == null)
                    {
                        to["..."] = $"({obj.Count - MaxItems} more)";
                        secrets.HideRest = true;
                        break;
                    }
                    var prop = props?.FirstOrDefault(x => x.Name == entry.Key);
                    var member = prop?.AttributeProvider as MemberInfo;
                    var isSecret = IsSecret(entry.Key)
                        || (member != null && (IsSecret(member.Name)
                            || member.GetCustomAttributes<InputAttributeBase>(true).Any(IsPassword)
                            || hiddenFields!.Contains(member.Name, StringComparer.OrdinalIgnoreCase)));
                    to[entry.Key] = isSecret
                        ? HideNode(entry.Value, secrets)
                        : Redact(entry.Value, prop?.PropertyType ?? valueType, options, secrets, depth + 1);
                }
                return to;
            }
            case JsonArray array:
            {
                var elementType = type == null ? null
                    : type.IsArray ? type.GetElementType()
                    : DevFeature.GetGenericArgument(type, typeof(IEnumerable<>), 0);
                var to = new JsonArray();
                foreach (var item in array.Take(MaxItems))
                    to.Add(Redact(item, elementType, options, secrets, depth + 1));
                if (array.Count > MaxItems)
                {
                    to.Add($"({array.Count - MaxItems} more)");
                    secrets.HideRest = true;
                }
                return to;
            }
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                return secrets.Show(value.GetValue<string>());
            default:
                return node?.DeepClone();
        }
    }

    private static bool IsPassword(InputAttributeBase attr) => "password".Equals(attr.Type, StringComparison.OrdinalIgnoreCase);

    private static JsonNode? HideNode(JsonNode? node, Secrets secrets)
    {
        switch (node)
        {
            case null:
                return null; // that it's missing isn't a secret
            case JsonObject obj:
                foreach (var entry in obj)
                    HideNode(entry.Value, secrets);
                break;
            case JsonArray array:
                foreach (var item in array)
                    HideNode(item, secrets);
                break;
            default:
                secrets.Hide(node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString());
                break;
        }
        return Hidden;
    }

    private static string Truncate(string value, int length) => value.Length <= length
        ? value
        : $"{value[..length]}... ({value.Length} chars)";

    /// <summary>
    /// Which values of the request can be shown, to use the same rules for SQL, whose params have names like @0
    /// </summary>
    private class Secrets
    {
        private readonly HashSet<string> shown = new();
        private readonly HashSet<string> hidden = new();
        /// <summary>
        /// All the input was hidden, so don't show any values
        /// </summary>
        public bool HideAll { get; set; }
        /// <summary>
        /// Some of the input wasn't looked at, so it's not known if other values are secret
        /// </summary>
        public bool HideRest { get; set; }

        public void ClearShown() => shown.Clear();

        public string Show(string value)
        {
            shown.Add(value);
            return Truncate(Remove(value), MaxStringLength);
        }

        public string Hide(string value)
        {
            if (value.Length > 0)
                hidden.Add(value);
            return Hidden;
        }

        /// <summary>
        /// Remove hidden values from text, except short ones which are likely to be a part of something else
        /// </summary>
        public string Remove(string text)
        {
            foreach (var value in hidden.Where(x => x.Length >= 4).OrderByDescending(x => x.Length))
                text = text.Replace(value, Hidden);
            return text;
        }

        public object? ToParamValue(object? value)
        {
            if (value is null or DBNull)
                return null;

            var isString = value is string;
            var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            if (hidden.Contains(text) || hidden.Contains(text.Trim('%')))
                return Hidden;
            if (value is bool)
                return value;
            if (!HideAll && !HideRest && value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal
                or DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan)
                // NaN and Infinity aren't valid in JSON
                return value is double.NaN or double.PositiveInfinity or double.NegativeInfinity 
                    or float.NaN or float.PositiveInfinity or float.NegativeInfinity ? text : value;
            if (isString && text.Length == 0)
                return "";
            // e.g. LIKE params are the value with wildcards
            if (!HideAll && (shown.Contains(text) || shown.Contains(text.Trim('%'))))
                return Truncate(Remove(text), MaxStringLength);
            return isString ? $"(string, {text.Length} chars)" : $"({value.GetType().Name})";
        }
    }

    /* The SQL that failed. OrmLite disposes the command after the event, so what's needed is copied from it. */

    private FailedSql? FindSql(Exception ex)
    {
        for (Exception? e = ex; e != null; e = e.InnerException)
        {
            if (failedSql.TryGetValue(e, out var sql))
                return sql;
            if (e is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    if (FindSql(inner) is {} found)
                        return found;
                }
            }
        }
        return null;
    }

    public void Subscribe()
    {
        var subscription = DiagnosticListener.AllListeners.Subscribe(this);
        lock (subscriptions)
            subscriptions.Add(subscription);
    }

    public void Dispose()
    {
        lock (subscriptions)
        {
            subscriptions.ForEach(x => x.Dispose());
            subscriptions.Clear();
        }
    }

    void IObserver<DiagnosticListener>.OnNext(DiagnosticListener listener)
    {
        if (listener.Name != Diagnostics.Listeners.OrmLite)
            return;
        // Other events aren't created unless something else is using them
        var subscription = listener.Subscribe(this, name => name == Diagnostics.Events.OrmLite.WriteCommandError);
        lock (subscriptions)
            subscriptions.Add(subscription);
    }

    void IObserver<KeyValuePair<string, object?>>.OnNext(KeyValuePair<string, object?> kvp)
    {
        if (kvp.Key != Diagnostics.Events.OrmLite.WriteCommandError
            || kvp.Value is not OrmLiteDiagnosticEvent { Command: {} command, Exception: {} ex })
            return;
        try
        {
            if (string.IsNullOrEmpty(command.CommandText)) // failed before it had any SQL
                return;
            failedSql.AddOrUpdate(ex, new(command.CommandText, 
                command.Parameters.Cast<IDbDataParameter>().Select(x => KeyValuePair.Create(x.ParameterName, x.Value)).ToList()));
        }
        catch (Exception)
        {
            // never change the result of the App's query
        }
    }

    void IObserver<DiagnosticListener>.OnCompleted() {}
    void IObserver<DiagnosticListener>.OnError(Exception error) {}
    void IObserver<KeyValuePair<string, object?>>.OnCompleted() {}
    void IObserver<KeyValuePair<string, object?>>.OnError(Exception error) {}
}

/// <summary>
/// A failed request, whose secrets are hidden
/// </summary>
public class DevRequest
{
    public int Id { get; set; }
    /// <summary>
    /// When it last happened, which the Input and SqlParams are from
    /// </summary>
    public DateTime LastSeen { get; set; }
    /// <summary>
    /// How many times the same request failed with the same error
    /// </summary>
    public int Count { get; set; }
    public string Request { get; set; } = "";
    public int Status { get; set; }
    public string? RequestType { get; set; }
    /// <summary>
    /// The Request DTO, i.e. what the API received instead of what was sent
    /// </summary>
    public object? Input { get; set; }
    public string Error { get; set; } = "";
    /// <summary>
    /// Validation errors
    /// </summary>
    public List<DevRequestError>? Errors { get; set; }
    /// <summary>
    /// The first line in the App's source code, if there is one
    /// </summary>
    public string? At { get; set; }
    /// <summary>
    /// The OrmLite command that failed, if that's what caused it
    /// </summary>
    public string? Sql { get; set; }
    public Dictionary<string, object?>? SqlParams { get; set; }
}

public record DevRequestError(string? Field, string? Code, string Message);
#endif
