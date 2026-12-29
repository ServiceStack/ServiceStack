#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using ServiceStack.Data;
using ServiceStack.OrmLite;

namespace ServiceStack;

public partial class AutoQueryFeature : IAppCheck
{
    string IAppCheck.CheckName => "autoquery";

    /// <summary>
    /// Report properties of AutoQuery Request DTOs that never filter their results, as a misspelled filter returns
    /// every row. /_dev/status only reports them after a request has used one. Doesn't connect to the database.
    /// </summary>
    IEnumerable<DevAttention> IAppCheck.Check(AppCheckContext context)
    {
        if (context.AppHost.TryResolve<IAutoQueryDb>() is not AutoQuery autoQuery
            || (autoQuery.DbFactory ?? context.AppHost.TryResolve<IDbConnectionFactory>()) is not OrmLiteConnectionFactory dbFactory)
            return context.NotApplicable();

        var to = new List<DevAttention>();
        foreach (var op in context.AppHost.Metadata.Operations.OrderBy(x => x.Name))
        {
            var queryDef = op.RequestType.GetTypeWithGenericTypeDefinitionOf(typeof(IQueryDb<,>))
                ?? op.RequestType.GetTypeWithGenericTypeDefinitionOf(typeof(IQueryDb<>));
            // Custom implementations can use properties that AutoQuery doesn't
            if (queryDef == null || op.ServiceType?.Assembly.IsDynamic != true)
                continue;

            var fromType = queryDef.GetGenericArguments()[0];
            try
            {
                if (autoQuery.GetTypedQuery(op.RequestType, fromType) is not IQueryFilters query)
                    continue;

                var dialect = dbFactory.GetDialectProvider(namedConnection: autoQuery.GetDbNamedConnection(fromType));
                to.AddRange(query.GetUnmatchedFilters(dialect, autoQuery).Select(name =>
                    new DevAttention(DevAttention.Warning, null,
                        $"{op.Name}.{name} doesn't filter its results, there's no matching field in {fromType.Name} or AutoQuery convention") {
                        Hint = $"Rename it to match a field, e.g. with a suffix like Contains, or use [QueryDbField]. If it's not a filter, add '{name}' to AutoQueryFeature.IgnoreProperties",
                    }));
            }
            catch (Exception e)
            {
                // e.g. its named connection isn't registered or its types can't be joined, which also fails its requests
                to.Add(new(DevAttention.Warning, null, $"Could not check the filters of {op.Name}: {e.Message}"));
            }
        }
        return to;
    }
}
