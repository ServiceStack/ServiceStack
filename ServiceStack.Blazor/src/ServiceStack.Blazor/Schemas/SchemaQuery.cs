using ServiceStack.Blazor.Components;

namespace ServiceStack.Blazor;

/// <summary>
/// What a grid of results is showing
/// </summary>
public class SchemaQuery
{
    /// <summary>
    /// AutoQuery filters, e.g. "Cost>" = "100"
    /// </summary>
    public Dictionary<string, string> Filters { get; init; } = new();
    public string OrderBy { get; init; } = "";
    public int Skip { get; init; }

    public string ToKey() => string.Join('&', Filters.Select(x => $"{x.Key}={x.Value}")) + $"|{OrderBy}|{Skip}";

    /// <summary>
    /// The filters and sort order of a column
    /// </summary>
    public ColumnSettings GetSettings(string column, bool isEnum, List<AutoQueryConvention> conventions)
    {
        var to = new ColumnSettings();
        foreach (var (key, value) in Filters)
        {
            var rule = conventions.FirstOrDefault(x => FilterKey(x.Value, column).Equals(key, StringComparison.OrdinalIgnoreCase));
            if (rule == null)
                continue;
            to.Filters.Add(new Filter
            {
                Key = rule.Value,
                Name = rule.Name,
                Value = value,
                Values = isEnum ? value.Split(',').ToList() : null,
            });
        }
        foreach (var field in OrderBy.Split(','))
        {
            if (field.TrimStart('-').Equals(column, StringComparison.OrdinalIgnoreCase))
                to.SortOrder = field.StartsWith('-') ? SortOrder.Descending : SortOrder.Ascending;
        }
        return to;
    }

    /// <summary>
    /// Replace the filters and sort order of a column, and go back to the first page
    /// </summary>
    public SchemaQuery WithSettings(string column, ColumnSettings settings, List<AutoQueryConvention> conventions)
    {
        var keys = conventions.Select(x => FilterKey(x.Value, column)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var filters = Filters.Where(x => !keys.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
        foreach (var filter in settings.Filters)
        {
            var value = filter.Values != null ? string.Join(',', filter.Values) : filter.Value;
            filters[FilterKey(filter.Key, column)] = string.IsNullOrEmpty(value) ? "true" : value;
        }

        var orderBy = OrderBy.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Where(x => !x.TrimStart('-').Equals(column, StringComparison.OrdinalIgnoreCase)).ToList();
        if (settings.SortOrder != null)
            orderBy.Add((settings.SortOrder == SortOrder.Descending ? "-" : "") + column);

        return new SchemaQuery { Filters = filters, OrderBy = string.Join(',', orderBy) };
    }

    /// <summary>
    /// The properties an AutoQuery Request DTO adds to QueryDb
    /// </summary>
    public static List<System.Reflection.PropertyInfo> RequestProperties(Type queryType) => queryType.GetProperties()
        .Where(x => x.CanWrite && typeof(QueryBase).GetProperty(x.Name) == null).ToList();

    static string FilterKey(string convention, string column) => convention.Replace("%", column);

    /// <summary>
    /// The column and rule of a filter, e.g. "Cost>" is Cost >=
    /// </summary>
    public static (string Column, string Rule)? Describe(string key, IEnumerable<string> columns, List<AutoQueryConvention> conventions)
    {
        foreach (var column in columns)
        {
            var rule = conventions.FirstOrDefault(x => FilterKey(x.Value, column).Equals(key, StringComparison.OrdinalIgnoreCase));
            if (rule != null)
                return (column, rule.Name);
        }
        return null;
    }
}
