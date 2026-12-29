#nullable enable

using System;
using System.Linq;
using ServiceStack.Data;
using ServiceStack.Host;
using ServiceStack.OrmLite;
using ServiceStack.OrmLite.Converters;

namespace ServiceStack;

public partial class AutoQueryFeature
{
    /// <summary>
    /// Detect when DateTime values are UTC if the App hasn't configured it, so forms can edit them in the user's local time
    /// </summary>
    private static void ConfigureUtcDateTimes(IAppHost appHost)
    {
        if (appHost.Config.UtcDateTimes == null && UsesUtcDateTimes(appHost))
            appHost.Config.UtcDateTimes = true;
    }

    /// <summary>
    /// Whether the databases of all AutoQuery CRUD APIs save and return DateTime values as UTC.
    /// Doesn't connect to any database.
    /// </summary>
    private static bool UsesUtcDateTimes(IAppHost appHost)
    {
        if (appHost.TryResolve<IAutoQueryDb>() is not AutoQuery autoQuery
            || (autoQuery.DbFactory ?? appHost.TryResolve<IDbConnectionFactory>()) is not OrmLiteConnectionFactory dbFactory)
            return false;

        var namedConnections = appHost.Metadata.Operations
            .Where(x => x.RequestType.HasInterface(typeof(ICrud)))
            .Select(x => AutoCrudOperation.GetModelType(x.RequestType))
            .Where(x => x != null)
            .Select(x => autoQuery.GetDbNamedConnection(x))
            // APIs of a connection that isn't registered can't be used
            .Where(x => x == null || OrmLiteConnectionFactory.NamedConnections.ContainsKey(x))
            .Distinct().ToList();
        return namedConnections.Count > 0 && namedConnections.All(x => IsUtc(dbFactory.GetDialectProvider(namedConnection: x)));
    }

    private static bool IsUtc(IOrmLiteDialectProvider dialect) =>
        dialect.GetConverter(typeof(DateTime)) is DateTimeConverter { DateStyle: DateTimeKind.Utc };
}
