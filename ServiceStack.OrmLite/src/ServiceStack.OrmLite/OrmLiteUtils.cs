//
// ServiceStack.OrmLite: Light-weight POCO ORM for .NET and Mono
//
// Authors:
//   Demis Bellot (demis.bellot@gmail.com)
//
// Copyright 2013 ServiceStack, Inc. All Rights Reserved.
//
// Licensed under the same terms of ServiceStack.
//

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Dynamic;
using System.Linq;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ServiceStack.Logging;
using ServiceStack.Text;

namespace ServiceStack.OrmLite;

internal class EOT {}

public static class OrmLiteUtils
{
    internal const string AsyncRequiresNet45Error = "Async support is only available in .NET 4.5 builds";

    public static int MaxCachedIndexFields { get; set; } = 1000;
    private static readonly ConcurrentDictionary<IndexFieldsKey, IndexFieldsEntry> indexFieldsCache = new();

    // Allocation-free cache key of the reader columns being mapped, verified against the entry's column names on hit
    private readonly struct IndexFieldsKey(ModelDefinition modelDef, IOrmLiteDialectProvider dialect, 
        int startPos, int endPos, bool hasOnlyFields, int namesHash) : IEquatable<IndexFieldsKey>
    {
        private readonly ModelDefinition modelDef = modelDef;
        private readonly IOrmLiteDialectProvider dialect = dialect;
        private readonly int startPos = startPos;
        private readonly int endPos = endPos;
        private readonly bool hasOnlyFields = hasOnlyFields;
        private readonly int namesHash = namesHash;

        public bool Equals(IndexFieldsKey other) => ReferenceEquals(modelDef, other.modelDef) 
            && ReferenceEquals(dialect, other.dialect) && startPos == other.startPos && endPos == other.endPos 
            && hasOnlyFields == other.hasOnlyFields && namesHash == other.namesHash;
        public override bool Equals(object obj) => obj is IndexFieldsKey other && Equals(other);
        public override int GetHashCode()
        {
            unchecked
            {
                var hash = namesHash;
                hash = hash * 31 + modelDef.GetHashCode();
                hash = hash * 31 + dialect.GetHashCode();
                hash = hash * 31 + startPos;
                hash = hash * 31 + endPos;
                return hash * 31 + (hasOnlyFields ? 1 : 0);
            }
        }
    }

    private sealed class IndexFieldsEntry(string[] columnNames, Tuple<FieldDefinition, int, IOrmLiteConverter>[] result)
    {
        public readonly string[] ColumnNames = columnNames;
        public readonly Tuple<FieldDefinition, int, IOrmLiteConverter>[] Result = result;

        public bool Matches(IDataReader reader, int startPos)
        {
            for (var i = 0; i < ColumnNames.Length; i++)
            {
                if (!string.Equals(ColumnNames[i], reader.GetName(startPos + i), StringComparison.Ordinal))
                    return false;
            }
            return true;
        }
    }

    internal static ILog Log => OrmLiteLog.Log;

    public static void HandleException(Exception ex, string message = null, params object[] args)
    {
        if (OrmLiteConfig.ThrowOnError)
            throw ex;

        Log.Error(ex, message ?? ex.Message, args);
    }

    public static void DebugCommand(this ILog log, IDbCommand cmd)
    {
        log.Debug(GetDebugString(cmd));
    }

    public static string GetDebugString(this IDbCommand cmd)
    {
        var sb = StringBuilderCache.Allocate();

        var tag = cmd.GetTag();
        if (tag != null)
        {
            sb.Append("[").Append(tag).Append("] ");
        }
        sb.Append("SQL: ").Append(cmd.CommandText);

        if (cmd.Parameters.Count > 0)
        {
            sb.AppendLine()
                .Append("PARAMS: ");

            for (var i = 0; i < cmd.Parameters.Count; i++)
            {
                var p = (IDataParameter) cmd.Parameters[i];
                if (i > 0)
                    sb.Append(", ");
                sb.Append($"{p.ParameterName}={p.Value}");
            }
        }
        return StringBuilderCache.ReturnAndFree(sb);
    }

    public static T CreateInstance<T>()
    {
        return (T)ReflectionExtensions.CreateInstance<T>();
    }

    internal static bool IsTuple(this Type type) => type.Name.StartsWith("Tuple`", StringComparison.Ordinal);

    internal static bool IsValueTuple(this Type type) => type.Name.StartsWith("ValueTuple`", StringComparison.Ordinal);

    public static bool IsScalar<T>()
    {
        var isScalar = typeof(T).IsValueType && !typeof(T).IsValueTuple() || typeof(T) == typeof(string);
        return isScalar;
    }

    public static T ConvertTo<T>(this IDataReader reader, IOrmLiteDialectProvider dialectProvider, HashSet<string> onlyFields=null)
    {
        using (reader)
        {
            if (reader.Read())
            {
                if (typeof(T) == typeof (List<object>))
                    return (T)(object)reader.ConvertToListObjects();

                if (typeof(T) == typeof(Dictionary<string, object>))
                    return (T)(object)reader.ConvertToDictionaryObjects();

                var values = new object[reader.FieldCount];

                if (typeof(T).IsValueTuple())
                    return reader.ConvertToValueTuple<T>(values, dialectProvider);

                var row = CreateInstance<T>();
                var indexCache = reader.GetIndexFieldsCache(ModelDefinition<T>.Definition, dialectProvider, onlyFields: onlyFields);
                row.PopulateWithSqlReader(dialectProvider, reader, indexCache, values);
                return row;
            }
            return default(T);
        }
    }

    public static List<object> ConvertToListObjects(this IDataReader dataReader)
    {
        var row = new List<object>();
        for (var i = 0; i < dataReader.FieldCount; i++)
        {
            var dbValue = dataReader.GetValue(i);
            row.Add(dbValue is DBNull ? null : dbValue);
        }
        return row;
    }

    public static Dictionary<string, object> ConvertToDictionaryObjects(this IDataReader dataReader)
    {
        var row = new Dictionary<string, object>();
        for (var i = 0; i < dataReader.FieldCount; i++)
        {
            var dbValue = dataReader.GetValue(i);
            row[dataReader.GetName(i).Trim()] = dbValue is DBNull ? null : dbValue;
        }
        return row;
    }

    public static IDictionary<string, object> ConvertToExpandoObject(this IDataReader dataReader)
    {
        var row = (IDictionary<string,object>)new ExpandoObject();
        for (var i = 0; i < dataReader.FieldCount; i++)
        {
            var dbValue = dataReader.GetValue(i);
            row[dataReader.GetName(i).Trim()] = dbValue is DBNull ? null : dbValue;
        }
        return row;
    }

    public static T ConvertToValueTuple<T>(this IDataReader reader, object[] values, IOrmLiteDialectProvider dialectProvider)
    {
        var row = typeof(T).CreateInstance();
        var typeFields = TypeFields.Get(typeof(T));

        values = reader.PopulateValues(values, dialectProvider);

        for (var i = 0; i < reader.FieldCount; i++)
        {
            var itemName = "Item" + (i + 1);
            var field = typeFields.GetAccessor(itemName);
            if (field == null) break;

            var fieldType = field.FieldInfo.FieldType;
            var converter = dialectProvider.GetConverterBestMatch(fieldType);
                                
            var dbValue = converter.GetValue(reader, i, values);
            if (dbValue == null)
                continue;

            if (dbValue.GetType() == fieldType)
            {
                field.PublicSetterRef(ref row, dbValue);
            }
            else
            {
                var fieldValue = converter.FromDbValue(fieldType, dbValue);
                field.PublicSetterRef(ref row, fieldValue);
            }
        }
        return (T)row;
    }

    public static List<T> ConvertToList<T>(this IDataReader reader, IOrmLiteDialectProvider dialectProvider, HashSet<string> onlyFields=null)
    {
        if (typeof(T) == typeof(List<object>))
        {
            var to = new List<List<object>>();
            using (reader)
            {
                while (reader.Read())
                {
                    var row = reader.ConvertToListObjects();
                    to.Add(row);
                }
            }
            return (List<T>)(object)to;
        }
        if (typeof(T) == typeof(Dictionary<string, object>))
        {
            var to = new List<Dictionary<string,object>>();
            using (reader)
            {
                while (reader.Read())
                {
                    var row = reader.ConvertToDictionaryObjects();
                    to.Add(row);
                }
            }
            return (List<T>)(object)to;
        }
        if (typeof(T) == typeof(object))
        {
            var to = new List<object>();
            using (reader)
            {
                while (reader.Read())
                {
                    var row = reader.ConvertToExpandoObject();
                    to.Add(row);
                }
            }
            return (List<T>)(object)to.ToList();
        }
        if (typeof(T).IsValueTuple())
        {
            var to = new List<T>();
            var values = new object[reader.FieldCount];
            using (reader)
            {
                while (reader.Read())
                {
                    var row = reader.ConvertToValueTuple<T>(values, dialectProvider);
                    to.Add(row);
                }
            }
            return to;
        }
        if (typeof(T).IsTuple())
        {
            var to = new List<T>();
            using (reader)
            {
                var genericArgs = typeof(T).GetGenericArguments();
                var modelIndexCaches = reader.GetMultiIndexCaches(dialectProvider, onlyFields, genericArgs);

                var values = new object[reader.FieldCount];
                var genericTupleMi = typeof(T).GetGenericTypeDefinition().GetCachedGenericType(genericArgs);
                var activator = genericTupleMi.GetConstructor(genericArgs).GetActivator();                    

                while (reader.Read())
                {
                    var tupleArgs = reader.ToMultiTuple(dialectProvider, modelIndexCaches, genericArgs, values);
                    var tuple = activator(tupleArgs.ToArray());
                    to.Add((T)tuple);
                }
            }
            return to;
        }
        else
        {
            var to = new List<T>();
            using (reader)
            {
                var indexCache = reader.GetIndexFieldsCache(ModelDefinition<T>.Definition, dialectProvider, onlyFields:onlyFields);
                var values = new object[reader.FieldCount];
                while (reader.Read())
                {
                    var row = CreateInstance<T>();
                    row.PopulateWithSqlReader(dialectProvider, reader, indexCache, values);
                    to.Add(row);
                }
            }
            return to;
        }
    }

    internal static List<object> ToMultiTuple(this IDataReader reader, 
        IOrmLiteDialectProvider dialectProvider, 
        List<Tuple<FieldDefinition, int, IOrmLiteConverter>[]> modelIndexCaches, 
        Type[] genericArgs, 
        object[] values)
    {
        var tupleArgs = new List<object>();
        for (var i = 0; i < modelIndexCaches.Count; i++)
        {
            var indexCache = modelIndexCaches[i];
            var partialRow = genericArgs[i].CreateInstance();
            partialRow.PopulateWithSqlReader(dialectProvider, reader, indexCache, values);
            tupleArgs.Add(partialRow);
        }
        return tupleArgs;
    }

    internal static List<Tuple<FieldDefinition, int, IOrmLiteConverter>[]> GetMultiIndexCaches(
        this IDataReader reader, 
        IOrmLiteDialectProvider dialectProvider,
        HashSet<string> onlyFields, 
        Type[] genericArgs)
    {
        var modelIndexCaches = new List<Tuple<FieldDefinition, int, IOrmLiteConverter>[]>();
        var startPos = 0;

        foreach (var modelType in genericArgs)
        {
            var modelDef = modelType.GetModelDefinition();
            if (modelDef == null)
                throw new Exception($"'{modelType.Name}' is not a table type");
                
            var endPos = startPos;
            for (; endPos < reader.FieldCount; endPos++)
            {
                if (string.Equals("EOT", reader.GetName(endPos), StringComparison.OrdinalIgnoreCase))
                    break;
            }
                
            var noEOT = endPos == reader.FieldCount; // If no explicit EOT delimiter, split by field count
            if (genericArgs.Length > 0 && noEOT)
                endPos = startPos + modelDef.FieldDefinitionsArray.Length;

            var indexCache = reader.GetIndexFieldsCache(modelDef, dialectProvider, onlyFields,
                startPos: startPos, endPos: endPos);

            modelIndexCaches.Add(indexCache);

            startPos = noEOT ? endPos : endPos + 1;
        }
        return modelIndexCaches;
    }

    public static object ConvertTo(this IDataReader reader, IOrmLiteDialectProvider dialectProvider, Type type)
    {
        var modelDef = type.GetModelDefinition();
        using (reader)
        {
            if (reader.Read())
            {
                var row = type.CreateInstance();
                var indexCache = reader.GetIndexFieldsCache(modelDef, dialectProvider);
                var values = new object[reader.FieldCount];
                row.PopulateWithSqlReader(dialectProvider, reader, indexCache, values);
                return row;
            }
            return type.GetDefaultValue();
        }
    }

    public static IList ConvertToList(this IDataReader reader, IOrmLiteDialectProvider dialectProvider, Type type)
    {
        var modelDef = type.GetModelDefinition();
        var listInstance = typeof(List<>).GetCachedGenericType(type).CreateInstance();
        var to = (IList)listInstance;
        using (reader)
        {
            var indexCache = reader.GetIndexFieldsCache(modelDef, dialectProvider);
            var values = new object[reader.FieldCount];
            while (reader.Read())
            {
                var row = type.CreateInstance();
                row.PopulateWithSqlReader(dialectProvider, reader, indexCache, values);
                to.Add(row);
            }
        }
        return to;
    }

    internal static string GetColumnNames(this Type tableType, IOrmLiteDialectProvider dialect)
    {
        return GetColumnNames(tableType.GetModelDefinition(), dialect);
    }

    public static string GetColumnNames(this ModelDefinition modelDef, IOrmLiteDialectProvider dialect)
    {
        return dialect.GetColumnNames(modelDef);
    }

    public static string ToSelectString<TItem>(this IEnumerable<TItem> items)
    {
        var sb = StringBuilderCache.Allocate();

        foreach (var item in items)
        {
            if (sb.Length > 0)
                sb.Append(", ");
            sb.Append(item);
        }

        return StringBuilderCache.ReturnAndFree(sb);
    }

    /// <summary>
    /// Returns ids split into batches of at most dialect.MaxInListParams, always returns at least 1 (possibly empty) batch
    /// </summary>
    internal static List<List<object>> GetIdBatches(IEnumerable idValues, IOrmLiteDialectProvider dialect)
    {
        var ids = Sql.Flatten(idValues);
        var max = dialect.MaxInListParams;
        if (max <= 0 || ids.Count <= max)
            return [ids];

        var batches = new List<List<object>>();
        for (var i = 0; i < ids.Count; i += max)
            batches.Add(ids.GetRange(i, Math.Min(max, ids.Count - i)));
        return batches;
    }

    // Input params that have been added to a command, SQL Server + PostgreSQL don't allow re-using them in other commands
    private static readonly ConditionalWeakTable<IDbDataParameter, object> paramsInUse = new();
    private static readonly ConditionalWeakTable<IDbDataParameter, object>.CreateValueCallback inUseFn = _ => EmptyObject;
    private static readonly object EmptyObject = new();

    /// <summary>
    /// Adds db params to the command, adding clones of Input params that were previously added to another command,
    /// e.g. when re-executing the same SqlExpression, as SQL Server + PostgreSQL don't allow re-using db params
    /// </summary>
    public static void AddParams(this IDbCommand dbCmd, IEnumerable<IDbDataParameter> sqlParams)
    {
        if (sqlParams == null)
            return;

        var startCount = dbCmd.Parameters.Count;
        try
        {
            foreach (var sqlParam in sqlParams)
            {
                if (sqlParam.Direction != ParameterDirection.Input)
                {
                    // Add Output params as-is so callers can read their values
                    dbCmd.Parameters.Add(sqlParam);
                }
                else if (paramsInUse.TryGetValue(sqlParam, out _))
                {
                    dbCmd.Parameters.Add(dbCmd.CloneParam(sqlParam));
                }
                else
                {
                    dbCmd.Parameters.Add(sqlParam);
                    paramsInUse.GetValue(sqlParam, inUseFn);
                }
            }
        }
        catch (Exception ex)
        {
            // e.g. params owned by commands created outside of OrmLite
            if (Log.IsDebugEnabled)
                Log.Debug("Exception trying to reuse db params, executing with cloned params instead", ex);

            while (dbCmd.Parameters.Count > startCount)
                dbCmd.Parameters.RemoveAt(dbCmd.Parameters.Count - 1);
            foreach (var sqlParam in sqlParams)
                dbCmd.Parameters.Add(dbCmd.CloneParam(sqlParam));
        }
    }

    private static IDbDataParameter CloneParam(this IDbCommand dbCmd, IDbDataParameter sqlParam)
    {
        var p = dbCmd.CreateParameter();
        p.PopulateWith(sqlParam);
        return p;
    }

    internal static string SetIdsInSqlParams(this IDbCommand dbCmd, IEnumerable idValues)
    {
        var inArgs = Sql.Flatten(idValues);
        var sbParams = StringBuilderCache.Allocate();
        foreach (var item in inArgs)
        {
            if (sbParams.Length > 0)
                sbParams.Append(",");

            sbParams.Append(dbCmd.AddParam(dbCmd.Parameters.Count.ToString(), item).ParameterName);
        }
        var sqlIn = StringBuilderCache.ReturnAndFree(sbParams);
        return sqlIn;
    }

    public static string SqlFmt(this string sqlText, params object[] sqlParams)
    {
        return SqlFmt(sqlText, OrmLiteConfig.DialectProvider, sqlParams);
    }

    public static string SqlFmt(this string sqlText, IOrmLiteDialectProvider dialect, params object[] sqlParams)
    {
        if (sqlParams.Length == 0)
            return sqlText;

        var escapedParams = new List<string>();
        foreach (var sqlParam in sqlParams)
        {
            if (sqlParam == null)
            {
                escapedParams.Add("NULL");
            }
            else
            {
                if (sqlParam is SqlInValues sqlInValues)
                {
                    escapedParams.Add(sqlInValues.ToSqlInString());
                }
                else
                {
                    escapedParams.Add(dialect.GetQuotedValue(sqlParam, sqlParam.GetType()));
                }
            }
        }
        return string.Format(sqlText, escapedParams.ToArray());
    }

    public static string SqlColumn(this string columnName, IOrmLiteDialectProvider dialect = null)
    {
        return (dialect ?? OrmLiteConfig.DialectProvider).GetQuotedColumnName(columnName);
    }

    public static string SqlColumnRaw(this string columnName, IOrmLiteDialectProvider dialect = null)
    {
        return (dialect ?? OrmLiteConfig.DialectProvider).NamingStrategy.GetColumnName(columnName);
    }

    public static string SqlTable(this string tableName, IOrmLiteDialectProvider dialect = null)
    {
        return (dialect ?? OrmLiteConfig.DialectProvider).QuoteTable(tableName);
    }

    public static string SqlTableRaw(this string tableName, IOrmLiteDialectProvider dialect = null)
    {
        return (dialect ?? OrmLiteConfig.DialectProvider).NamingStrategy.GetTableName(tableName);
    }

    public static string SqlValue(this object value)
    {
        return "{0}".SqlFmt(value);
    }

    public static TimeSpan DefaultRegexTimeout = TimeSpan.FromSeconds(1);

    // Symbolic tokens (comments, statement separators, system vars) are illegal anywhere, e.g. "Id--", "Id;TRUNCATE x"
    // (a single trailing ';' is allowed). Keyword tokens are only illegal as whole words.
    private const string IllegalSymbolTokensPattern = "--|;(?!\\s*$)|/\\*|\\*/|@@";

    public static Regex VerifyFragmentRegEx = new Regex(
        "(" + IllegalSymbolTokensPattern + ")|(?:[^\\w]|^)(%|@|char|nchar|varchar|nvarchar|alter|begin|cast|create|cursor|declare|delete|drop|end|exec|execute|fetch|insert|kill|open|select|sys|sysobjects|syscolumns|table|update)(?:[^\\w]|$)",
        RegexOptions.Singleline | RegexOptions.Compiled | RegexOptions.IgnoreCase, DefaultRegexTimeout);

    public static Regex VerifySqlRegEx = new Regex(
        "(" + IllegalSymbolTokensPattern + ")|(?:[^\\w]|^)(%|@|char|nchar|varchar|nvarchar|alter|begin|cast|create|cursor|declare|delete|drop|end|exec|execute|fetch|insert|kill|open|table|update)(?:[^\\w]|$)",
        RegexOptions.Singleline | RegexOptions.Compiled | RegexOptions.IgnoreCase, DefaultRegexTimeout);

    public static Func<string,string> SqlVerifyFragmentFn { get; set; }

    /// <summary>
    /// How an RDBMS reads quoted text. '..', ".." and `..` are always quoted, with a doubled quote as the escape.
    /// </summary>
    [Flags]
    private enum SqlQuotes
    {
        Ansi = 0,
        /// <summary>[..] identifiers in SQL Server and SQLite, they're array subscripts in PostgreSQL</summary>
        Brackets = 1 << 0,
        /// <summary>\' escapes in '..'</summary>
        BackslashInSingle = 1 << 1,
        /// <summary>\" escapes in ".."</summary>
        BackslashInDouble = 1 << 2,
        /// <summary>\' escapes in PostgreSQL E'..'</summary>
        EscapeStrings = 1 << 3,
        /// <summary>PostgreSQL $$..$$ and $tag$..$tag$</summary>
        DollarQuotes = 1 << 4,
        /// <summary>MySQL # comments, where quotes are ignored until the end of the line</summary>
        HashComments = 1 << 5,
        /// <summary>Oracle q'[..]'</summary>
        OracleQuotes = 1 << 6,
    }

    /// <summary>
    /// Returns the fragments to verify after stripping quoted text, or null if any quoted text is unclosed.
    /// What's quoted depends on the RDBMS and its configuration, so this returns a fragment for each way the sql
    /// can be read. They all need to be safe, as otherwise quotes that only some RDBMS's recognize can hide sql.
    /// </summary>
    internal static string[] GetFragmentsToVerify(string sql)
    {
        var readings = new List<SqlQuotes> { SqlQuotes.Ansi };
        var hasBackslash = sql.IndexOf('\\') >= 0;

        if (sql.IndexOf('[') >= 0)
            readings.Add(SqlQuotes.Brackets);

        // MySQL: default, ANSI_QUOTES and NO_BACKSLASH_ESCAPES sql modes
        var hash = sql.IndexOf('#') >= 0 ? SqlQuotes.HashComments : SqlQuotes.Ansi;
        if (hasBackslash)
        {
            readings.Add(hash | SqlQuotes.BackslashInSingle | SqlQuotes.BackslashInDouble);
            readings.Add(hash | SqlQuotes.BackslashInSingle);
        }
        if (hash != SqlQuotes.Ansi)
            readings.Add(hash);

        // PostgreSQL: default and standard_conforming_strings=off
        var hasDollar = sql.IndexOf('$') >= 0;
        if (hasDollar || hasBackslash)
            readings.Add(SqlQuotes.DollarQuotes | SqlQuotes.EscapeStrings);
        if (hasDollar && hasBackslash)
            readings.Add(SqlQuotes.DollarQuotes | SqlQuotes.BackslashInSingle);

        if (sql.IndexOf("q'", StringComparison.OrdinalIgnoreCase) >= 0)
            readings.Add(SqlQuotes.OracleQuotes);

        var to = new string[readings.Count];
        for (var i = 0; i < to.Length; i++)
        {
            var fragment = StripQuotedText(sql, readings[i]);
            if (fragment == null)
                return null;
            to[i] = fragment.ToLower();
        }
        return to;
    }

    /// <summary>
    /// Replaces quoted text with a space in a single pass, so that quotes within other quotes are ignored.
    /// Returns null if any quoted text is unclosed.
    /// </summary>
    private static string StripQuotedText(string sql, SqlQuotes quotes)
    {
        bool Has(SqlQuotes flag) => (quotes & flag) != 0;

        var sb = new StringBuilder(sql.Length);
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            int end; // index after the quoted text, 0 if it's unclosed
            if (c == '\'' && Has(SqlQuotes.OracleQuotes) && IsStringPrefix(sql, i, 'q'))
            {
                end = EndOfOracleQuote(sql, i);
            }
            else if (c is '\'' or '"' or '`')
            {
                var backslashEscapes = c switch
                {
                    '\'' => Has(SqlQuotes.BackslashInSingle) || (Has(SqlQuotes.EscapeStrings) && IsStringPrefix(sql, i, 'e')),
                    '"' => Has(SqlQuotes.BackslashInDouble),
                    _ => false,
                };
                end = EndOfQuote(sql, i, c, backslashEscapes);
            }
            else if (c == '[' && Has(SqlQuotes.Brackets))
            {
                end = EndOfQuote(sql, i, ']', backslashEscapes: false);
            }
            else if (c == '$' && Has(SqlQuotes.DollarQuotes) && GetDollarTag(sql, i) is { } tag)
            {
                var pos = sql.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
                end = pos >= 0 ? pos + tag.Length : 0;
            }
            else if (c == '#' && Has(SqlQuotes.HashComments))
            {
                var pos = sql.IndexOf('\n', i);
                end = pos >= 0 ? pos + 1 : sql.Length;
            }
            else
            {
                sb.Append(c);
                i++;
                continue;
            }

            if (end == 0)
                return null;

            // Use a space so adjacent tokens aren't concatenated, e.g. select'a'from
            sb.Append(' ');
            i = end;
        }
        return sb.ToString();
    }

    private static int EndOfQuote(string sql, int start, char endQuote, bool backslashEscapes)
    {
        for (var i = start + 1; i < sql.Length; i++)
        {
            if (backslashEscapes && sql[i] == '\\')
            {
                i++;
            }
            else if (sql[i] == endQuote)
            {
                if (i + 1 == sql.Length || sql[i + 1] != endQuote)
                    return i + 1;
                i++; // Escaped quote, e.g. '', "" or ]]
            }
        }
        return 0;
    }

    private static int EndOfOracleQuote(string sql, int start)
    {
        if (start + 1 >= sql.Length)
            return 0;
        var endDelimiter = sql[start + 1] switch
        {
            '[' => ']',
            '{' => '}',
            '(' => ')',
            '<' => '>',
            var c => c,
        };
        for (var i = start + 2; i + 1 < sql.Length; i++)
        {
            if (sql[i] == endDelimiter && sql[i + 1] == '\'')
                return i + 2;
        }
        return 0;
    }

    private static bool IsSqlNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    /// <summary>
    /// Whether the quote at pos has a string prefix, e.g. E'..', q'[..]' or nq'[..]'
    /// </summary>
    private static bool IsStringPrefix(string sql, int pos, char prefix)
    {
        if (pos == 0 || char.ToLowerInvariant(sql[pos - 1]) != prefix)
            return false;
        var before = pos - 2;
        if (prefix == 'q' && before >= 0 && (sql[before] is 'n' or 'N'))
            before--;
        return before < 0 || !IsSqlNameChar(sql[before]);
    }

    /// <summary>
    /// Returns the PostgreSQL dollar quote starting at pos, e.g. $$ or $tag$, otherwise null
    /// </summary>
    private static string GetDollarTag(string sql, int pos)
    {
        if (pos > 0 && IsSqlNameChar(sql[pos - 1]))
            return null; // part of a name
        for (var i = pos + 1; i < sql.Length; i++)
        {
            var c = sql[i];
            if (c == '$')
                return sql.Substring(pos, i - pos + 1);
            if (!IsSqlNameChar(c) || (i == pos + 1 && char.IsDigit(c)))
                return null; // e.g. $1 param
        }
        return null;
    }

    public static bool isUnsafeSql(string sql, Regex verifySql)
    {
        if (sql == null)
            return false;

        if (SqlVerifyFragmentFn != null)
        {
            SqlVerifyFragmentFn(sql);
            return false;
        }

        var fragments = GetFragmentsToVerify(sql);
        if (fragments == null)
            return true;

        try
        {
            foreach (var fragment in fragments)
            {
                if (verifySql.IsMatch(fragment))
                    return true;
            }
            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    public static string SqlVerifyFragment(this string sqlFragment)
    {
        if (isUnsafeSql(sqlFragment, VerifyFragmentRegEx))
            throw new ArgumentException("Potential illegal fragment detected: " + sqlFragment);

        return sqlFragment;
    }

    public static string[] IllegalSqlFragmentTokens = {
        "--", ";--", ";", "%", "/*", "*/", "@@", "@",
        "char", "nchar", "varchar", "nvarchar",
        "alter", "begin", "cast", "create", "cursor", "declare", "delete",
        "drop", "end", "exec", "execute", "fetch", "insert", "kill",
        "open", "select", "sys", "sysobjects", "syscolumns", "table", "update" };

    public static string SqlVerifyFragment(this string sqlFragment, IEnumerable<string> illegalFragments)
    {
        if (sqlFragment == null)
            return null;

        var fragments = GetFragmentsToVerify(sqlFragment);
        if (fragments == null)
            throw new ArgumentException("Potential illegal fragment detected: " + sqlFragment);

        foreach (var fragmentToVerify in fragments)
        {
            foreach (var illegalFragment in illegalFragments)
            {
                if (fragmentToVerify.IndexOf(illegalFragment, StringComparison.Ordinal) >= 0)
                    throw new ArgumentException("Potential illegal fragment detected: " + sqlFragment);
            }
        }

        return sqlFragment;
    }

    /// <summary>
    /// Whether text contains word (case-insensitive) as a whole word, i.e. not surrounded by letters, digits or '_'
    /// </summary>
    internal static bool ContainsWord(this string text, string word)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(word))
            return false;
        static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
        var index = text.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        while (index >= 0)
        {
            var end = index + word.Length;
            if ((index == 0 || !IsWordChar(text[index - 1])) && (end == text.Length || !IsWordChar(text[end])))
                return true;
            index = text.IndexOf(word, index + 1, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    public static string SqlParam(this string paramValue)
    {
        return paramValue.Replace("'", "''");
    }

    public static string StripQuotedStrings(this string text, char quote = '\'')
    {
        return StripQuotedStrings(text, quote, out _);
    }

    public static string StripQuotedStrings(this string text, char quote, out bool inQuotes)
    {
        inQuotes = false;
        if (text == null)
            return null;

        var sb = StringBuilderCache.Allocate();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == quote)
            {
                if (inQuotes && i + 1 < text.Length && text[i + 1] == quote)
                {
                    // Escaped quote within quoted literal (e.g. '' or "")
                    i++;
                    continue;
                }

                inQuotes = !inQuotes;
                continue;
            }

            if (!inQuotes)
                sb.Append(c);
        }

        return StringBuilderCache.ReturnAndFree(sb);
    }

    public static string SqlJoin<T>(this List<T> values, IOrmLiteDialectProvider dialect = null)
    {
        if (values == null)
            return string.Empty;

        dialect ??= OrmLiteConfig.DialectProvider;

        var sb = StringBuilderCache.Allocate();
        foreach (var value in values)
        {
            if (sb.Length > 0) sb.Append(",");
            sb.Append(dialect.GetQuotedValue(value, value.GetType()));
        }

        return StringBuilderCache.ReturnAndFree(sb);
    }

    public static string SqlJoin(IEnumerable values, IOrmLiteDialectProvider dialect = null)
    {
        if (values == null)
            return string.Empty;
            
        dialect ??= OrmLiteConfig.DialectProvider;

        var sb = StringBuilderCache.Allocate();
        foreach (var value in values)
        {
            if (sb.Length > 0) 
                sb.Append(",");
            sb.Append(value is null 
                ? "NULL" 
                : dialect.GetQuotedValue(value, value.GetType()));
        }

        return StringBuilderCache.ReturnAndFree(sb);
    }

    public static SqlInValues SqlInValues<T>(this T[] values, IOrmLiteDialectProvider dialect = null)
    {
        return new SqlInValues(values, dialect);
    }

    public static string SqlInParams<T>(this T[] values, IOrmLiteDialectProvider dialect = null)
    {
        var sb = StringBuilderCache.Allocate();
        if (dialect == null)
            dialect = OrmLiteConfig.DialectProvider;

        for (var i = 0; i < values.Length; i++)
        {
            if (sb.Length > 0)
                sb.Append(',');
            var paramName = dialect.ParamString + "v" + i;
            sb.Append(paramName);
        }

        return StringBuilderCache.ReturnAndFree(sb);
    }

    public static string[] GetFieldNames(this IDataReader reader)
    {
        int count = reader.FieldCount;
        var fields = new string[count];
        for (int i = 0; i < count; i++)
        {
            fields[i] = reader.GetName(i);
        }
        return fields;
    }

    public static Tuple<FieldDefinition, int, IOrmLiteConverter>[] GetIndexFieldsCache(this IDataReader reader, 
        ModelDefinition modelDefinition, 
        IOrmLiteDialectProvider dialect, 
        HashSet<string> onlyFields = null,
        int startPos=0,
        int? endPos = null)
    {
        var fieldCount = reader.FieldCount;
        var end = endPos.GetValueOrDefault(fieldCount);

        var namesHash = 17;
        unchecked
        {
            for (var i = startPos; i < end; i++)
                namesHash = namesHash * 31 + (reader.GetName(i)?.GetHashCode() ?? 0);
        }
        var cacheKey = new IndexFieldsKey(modelDefinition, dialect, startPos, end, onlyFields != null, namesHash);
        if (indexFieldsCache.TryGetValue(cacheKey, out var entry) && entry.Matches(reader, startPos))
            return entry.Result;

        var cache = new List<Tuple<FieldDefinition, int, IOrmLiteConverter>>();
        var ignoredFields = modelDefinition.IgnoredFieldDefinitions;
        var remainingFieldDefs = modelDefinition.FieldDefinitionsArray
            .Where(x => !ignoredFields.Contains(x) && x.SetValueFn != null).ToList();

        var mappedReaderColumns = new bool[end];

        for (var i = startPos; i < end; i++)
        {
            var columnName = reader.GetName(i);                
            var fieldDef = modelDefinition.GetFieldDefinition(columnName);
            if (fieldDef == null)
            {
                foreach (var def in modelDefinition.FieldDefinitionsArray)
                {
                    if (string.Equals(dialect.NamingStrategy.GetColumnName(def.FieldName), columnName, 
                            StringComparison.OrdinalIgnoreCase))
                    {
                        fieldDef = def;
                        break;
                    }
                }
            }

            if (fieldDef != null && !ignoredFields.Contains(fieldDef) && fieldDef.SetValueFn != null)
            {
                remainingFieldDefs.Remove(fieldDef);
                mappedReaderColumns[i] = true;
                cache.Add(Tuple.Create(fieldDef, i, dialect.GetConverterBestMatch(fieldDef)));
            }
        }

        if (remainingFieldDefs.Count > 0 && onlyFields == null)
        {
            var dbFieldMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = startPos; i < end; i++)
            {
                if (!mappedReaderColumns[i])
                {
                    var fieldName = reader.GetName(i);
                    dbFieldMap[fieldName] = i;
                }
            }

            if (dbFieldMap.Count > 0)
            {
                foreach (var fieldDef in remainingFieldDefs)
                {
                    var index = FindColumnIndex(dialect, fieldDef, dbFieldMap);
                    if (index != NotFound)
                    {
                        cache.Add(Tuple.Create(fieldDef, index, dialect.GetConverterBestMatch(fieldDef)));
                    }
                }
            }
        }

        var result = cache.ToArray();

        var columnNames = new string[end - startPos];
        for (var i = startPos; i < end; i++)
            columnNames[i - startPos] = reader.GetName(i);

        if (indexFieldsCache.Count >= MaxCachedIndexFields)
            indexFieldsCache.Clear();
        indexFieldsCache[cacheKey] = new IndexFieldsEntry(columnNames, result);

        return result;
    }

    private const int NotFound = -1;
    internal static int FindColumnIndex(IOrmLiteDialectProvider dialectProvider, FieldDefinition fieldDef, Dictionary<string, int> dbFieldMap)
    {
        var fieldName = dialectProvider.NamingStrategy.GetColumnName(fieldDef.FieldName);
        if (dbFieldMap.TryGetValue(fieldName, out var index))
            return index;

        index = TryGuessColumnIndex(fieldName, dbFieldMap);
        if (index != NotFound)
            return index;

        // Try fallback to original field name when overriden by alias
        if (fieldDef.Alias != null && !OrmLiteConfig.DisableColumnGuessFallback)
        {
            var alias = dialectProvider.NamingStrategy.GetColumnName(fieldDef.Name);
            if (dbFieldMap.TryGetValue(alias, out index))
                return index;

            index = TryGuessColumnIndex(alias, dbFieldMap);
            if (index != NotFound)
                return index;
        }

        return NotFound;
    }

    private static readonly Regex AllowedPropertyCharsRegex = new Regex(@"[^0-9a-zA-Z_]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static int TryGuessColumnIndex(string fieldName, Dictionary<string, int> dbFieldMap)
    {
        if (OrmLiteConfig.DisableColumnGuessFallback)
            return NotFound;

        foreach (var entry in dbFieldMap)
        {
            var dbFieldName = entry.Key;
            var i = entry.Value;

            // First guess: Maybe the DB field has underscores? (most common)
            // e.g. CustomerId (C#) vs customer_id (DB)
            var dbFieldNameWithNoUnderscores = dbFieldName.Replace("_", "");
            if (string.Compare(fieldName, dbFieldNameWithNoUnderscores, StringComparison.OrdinalIgnoreCase) == 0)
                return i;

            // Next guess: Maybe the DB field has special characters?
            // e.g. Quantity (C#) vs quantity% (DB)
            var dbFieldNameSanitized = AllowedPropertyCharsRegex.Replace(dbFieldName, string.Empty);
            if (string.Compare(fieldName, dbFieldNameSanitized, StringComparison.OrdinalIgnoreCase) == 0)
                return i;

            // Next guess: Maybe the DB field has special characters *and* has underscores?
            // e.g. Quantity (C#) vs quantity_% (DB)
            if (string.Compare(fieldName, dbFieldNameSanitized.Replace("_", string.Empty), StringComparison.OrdinalIgnoreCase) == 0)
                return i;

            // Next guess: Maybe the DB field has some prefix that we don't have in our C# field?
            // e.g. CustomerId (C#) vs t130CustomerId (DB)
            if (dbFieldName.EndsWith(fieldName, StringComparison.OrdinalIgnoreCase))
                return i;

            // Next guess: Maybe the DB field has some prefix that we don't have in our C# field *and* has underscores?
            // e.g. CustomerId (C#) vs t130_CustomerId (DB)
            if (dbFieldNameWithNoUnderscores.EndsWith(fieldName, StringComparison.OrdinalIgnoreCase))
                return i;

            // Next guess: Maybe the DB field has some prefix that we don't have in our C# field *and* has special characters?
            // e.g. CustomerId (C#) vs t130#CustomerId (DB)
            if (dbFieldNameSanitized.EndsWith(fieldName, StringComparison.OrdinalIgnoreCase))
                return i;

            // Next guess: Maybe the DB field has some prefix that we don't have in our C# field *and* has underscores *and* has special characters?
            // e.g. CustomerId (C#) vs t130#Customer_I#d (DB)
            if (dbFieldNameSanitized.Replace("_", "").EndsWith(fieldName, StringComparison.OrdinalIgnoreCase))
                return i;

            // Cater for Naming Strategies like PostgreSQL that has lower_underscore names
            if (dbFieldNameSanitized.Replace("_", "").EndsWith(fieldName.Replace("_", ""), StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return NotFound;
    }

    public static bool IsRefType(this Type fieldType)
    {
        return (!fieldType.UnderlyingSystemType.IsValueType
                || JsConfig.TreatValueAsRefTypes.Contains(fieldType.IsGenericType
                    ? fieldType.GetGenericTypeDefinition()
                    : fieldType))
               && fieldType != typeof(string);
    }

    public static string StripTablePrefixes(this string selectExpression)
    {
        if (selectExpression.IndexOf('.') < 0)
            return selectExpression;

        var sb = StringBuilderCache.Allocate();
        var tokens = selectExpression.Split(' ');
        foreach (var token in tokens)
        {
            var parts = token.SplitOnLast('.');
            if (parts.Length > 1)
            {
                sb.Append(" " + parts[parts.Length - 1]);
            }
            else
            {
                sb.Append(" " + token);
            }
        }

        return StringBuilderCache.ReturnAndFree(sb).Trim();
    }

    internal static readonly char[] QuotedChars = ['"', '`', '[', ']'];
    
    public static bool IsQuoted(string symbol) => symbol.IndexOfAny(QuotedChars) >= 0;

    public static string AliasOrColumn(this string quotedExpr)
    {
        var ret = quotedExpr.LastRightPart(" AS ").Trim();
        return ret;
    }

    /// <summary>
    /// Whether complex types are serialized as JSON, which the JSON functions of an RDBMS can query
    /// </summary>
    public static bool IsJsonSerializer(this IStringSerializer serializer) => serializer is JsonStringSerializer
#if NET8_0_OR_GREATER
        or JsonComplexTypeSerializer
#endif
        ;

    public static string StripDbQuotes(this string quotedExpr)
    {
        return quotedExpr.Trim(QuotedChars);
    }

    public static void PrintSql() => OrmLiteConfig.BeforeExecFilter = cmd => Console.WriteLine(cmd.GetDebugString());

    public static void UnPrintSql() => OrmLiteConfig.BeforeExecFilter = null;

    public static StringBuilder CaptureSql()
    {
        var sb = StringBuilderCache.Allocate();
        CaptureSql(sb);
        return sb;
    }
        
    public static void CaptureSql(StringBuilder sb) =>
        OrmLiteConfig.BeforeExecFilter = cmd => sb.AppendLine(cmd.GetDebugString());

    public static void UnCaptureSql() => OrmLiteConfig.BeforeExecFilter = null;

    public static string UnCaptureSqlAndFree(StringBuilder sb)
    {
        OrmLiteConfig.BeforeExecFilter = null;
        return StringBuilderCache.ReturnAndFree(sb);
    }

    public static ModelDefinition GetModelDefinition(Type modelType)
    {
        return modelType.GetModelDefinition();
    }

    public static ulong ConvertToULong(byte[] bytes)
    {
        Array.Reverse(bytes); //Correct Endianness
        var ulongValue = BitConverter.ToUInt64(bytes, 0);
        return ulongValue;
    }

    public static List<Parent> Merge<Parent, Child>(this Parent parent, List<Child> children)
    {
        return new List<Parent> { parent }.Merge(children);
    }

    public static List<Parent> Merge<Parent, Child>(this List<Parent> parents, List<Child> children)
    {
        var modelDef = ModelDefinition<Parent>.Definition;

        var hasChildRef = false;

        foreach (var fieldDef in modelDef.ReferenceFieldDefinitionsArray)
        {
            if (fieldDef.FieldType != typeof(Child) && fieldDef.FieldType != typeof(List<Child>)) 
                continue;
                
            hasChildRef = true;

            var listInterface = fieldDef.FieldType.GetTypeWithGenericInterfaceOf(typeof(IList<>));
            if (listInterface != null)
            {
                var refType = listInterface.GetGenericArguments()[0];
                var refModelDef = refType.GetModelDefinition();
                var refField = modelDef.GetRefFieldDef(refModelDef, refType);

                SetListChildResults(parents, modelDef, fieldDef, refType, children, refField);
            }
            else
            {
                var refType = fieldDef.FieldType;

                var refModelDef = refType.GetModelDefinition();

                var refSelf = modelDef.GetSelfRefFieldDefIfExists(refModelDef, fieldDef);
                var refField = refSelf == null
                    ? modelDef.GetRefFieldDef(refModelDef, refType)
                    : modelDef.GetRefFieldDefIfExists(refModelDef);

                if (refSelf != null)
                {
                    SetRefSelfChildResults(parents, fieldDef, refModelDef, refSelf, children);
                }
                else if (refField != null)
                {
                    SetRefFieldChildResults(parents, modelDef, fieldDef, refField, children);
                }
            }
        }

        if (!hasChildRef)
            throw new Exception($"Could not find Child Reference for '{typeof(Child).Name}' on Parent '{typeof(Parent).Name}'");

        return parents;
    }

    internal static void SetListChildResults<Parent>(List<Parent> parents, ModelDefinition modelDef,
        FieldDefinition fieldDef, Type refType, IList childResults, FieldDefinition refField)
    {
        var map = new Dictionary<object, List<object>>();
        List<object> refValues;

        foreach (var result in childResults)
        {
            var refValue = refField.GetValue(result);
            if (!map.TryGetValue(refValue, out refValues))
            {
                map[refValue] = refValues = new List<object>();
            }
            refValues.Add(result);
        }

        var untypedApi = refType.CreateTypedApi();
        foreach (var result in parents)
        {
            var pkValue = modelDef.PrimaryKey.GetValue(result);
            if (map.TryGetValue(pkValue, out refValues))
            {
                var castResults = untypedApi.Cast(refValues);
                fieldDef.SetValue(result, castResults);
            }
        }
    }

    internal static void SetRefSelfChildResults<Parent>(List<Parent> parents, FieldDefinition fieldDef, ModelDefinition refModelDef, FieldDefinition refSelf, IList childResults)
    {
        var map = new Dictionary<object, object>();
        foreach (var result in childResults)
        {
            var pkValue = refModelDef.PrimaryKey.GetValue(result);
            map[pkValue] = result;
        }

        foreach (var result in parents)
        {
            var fkValue = refSelf.GetValue(result);
            if (fkValue != null && map.TryGetValue(fkValue, out var childResult))
            {
                fieldDef.SetValue(result, childResult);
            }
        }
    }

    internal static void SetRefFieldChildResults<Parent>(List<Parent> parents, ModelDefinition modelDef,
        FieldDefinition fieldDef, FieldDefinition refField, IList childResults)
    {
        var map = new Dictionary<object, object>();

        foreach (var result in childResults)
        {
            var refValue = refField.GetValue(result);
            map[refValue] = result;
        }

        foreach (var result in parents)
        {
            var pkValue = modelDef.PrimaryKey.GetValue(result);
            if (map.TryGetValue(pkValue, out var childResult))
            {
                fieldDef.SetValue(result, childResult);
            }
        }
    }

    [Obsolete("Use dialectProvider.GetNonDefaultValueInsertFields()")]
    public static List<string> GetNonDefaultValueInsertFields<T>(T obj)
    {
        return OrmLiteConfig.DialectProvider.GetNonDefaultValueInsertFields<T>(obj);
    }
    
    internal static object AssertAnonObject(this object anonType)
    {
        if (anonType == null)
            return null;
        
        var type = anonType.GetType();
        if (type.IsValueType || type == typeof(string))
            throw new ArgumentException("Anonymous types should be a class");

        return anonType;
    }

    public static void AssertNotAnonType<T>()
    {
        if (typeof(T) == typeof(object))
            throw new ArgumentException("T generic argument should be a Table but was typeof(object)");
            
        if (typeof(T) == typeof(Dictionary<string,object>))
            throw new ArgumentException("T generic argument should be a Table but was typeof(Dictionary<string,object>)");
            
        if (typeof(ISqlExpression).IsAssignableFrom(typeof(T)))
            throw new ArgumentException("T generic argument should be a Table but was an ISqlExpression");
    }

    public static List<string> GetNonDefaultValueInsertFields<T>(this IOrmLiteDialectProvider dialectProvider, object obj)
    {
        AssertNotAnonType<T>();
            
        var insertFields = new List<string>();
        var modelDef = typeof(T).GetModelDefinition();
        foreach (var fieldDef in modelDef.FieldDefinitionsArray)
        {
            if (!string.IsNullOrEmpty(dialectProvider.GetDefaultValue(fieldDef)))
            {
                var value = fieldDef.GetValue(obj);    
                if (value == null || value.Equals(fieldDef.FieldTypeDefaultValue))
                    continue;
            }
            insertFields.Add(fieldDef.Name);
        }

        return insertFields.Count == modelDef.FieldDefinitionsArray.Length 
            ? null 
            : insertFields;
    }

    public static List<string> ParseTokens(this string expr)
    {
        var to = new List<string>();

        if (string.IsNullOrEmpty(expr))
            return to;

        var inDoubleQuotes = false;
        var inSingleQuotes = false;
        int inBracesCount = 0;

        var pos = 0;

        for (var i = 0; i < expr.Length; i++)
        {
            var c = expr[i];
            if (inDoubleQuotes)
            {
                if (c == '"')
                    inDoubleQuotes = false;
                continue;
            }
            if (inSingleQuotes)
            {
                if (c == '\'')
                    inSingleQuotes = false;
                continue;
            }
            if (c == '"')
            {
                inDoubleQuotes = true;
                continue;
            }
            if (c == '\'')
            {
                inSingleQuotes = true;
                continue;
            }
            if (c == '(')
            {
                inBracesCount++;
                continue;
            }
            if (c == ')')
            {
                inBracesCount--;
                continue;
            }

            if (c == ',')
            {
                if (inBracesCount == 0)
                {
                    var arg = expr.Substring(pos, i - pos).Trim();
                    if (!string.IsNullOrEmpty(arg))
                        to.Add(arg);
                    pos = i + 1;
                }
            }
        }

        var remaining = expr.Substring(pos, expr.Length - pos);
        if (!string.IsNullOrEmpty(remaining))
            remaining = remaining.Trim();

        if (!string.IsNullOrEmpty(remaining))
            to.Add(remaining);

        return to;
    }

    public static string[] AllAnonFields(this Type type)
    {
        return type.GetPublicProperties().Select(x => x.Name).ToArray();
    }

    public static T EvalFactoryFn<T>(this Expression<Func<T>> expr)
    {
        var factoryFn = (Func<T>)CachedExpressionCompiler.Evaluate(expr);
        var model = factoryFn();
        return model;
    }

    public static JoinFormatDelegate JoinAlias(string alias)
    {
        return (dialect, tableDef, expr) =>
            $"{dialect.GetQuotedTableName(tableDef)} {alias} {expr.Replace(dialect.GetQuotedTableName(tableDef), dialect.QuoteTable(alias))}";
    }
        
    /// <summary>
    /// RDBMS Quoted string 'literal' 
    /// </summary>
    /// <returns></returns>
    public static string QuotedLiteral(string text) => text == null || text.IndexOf('\'') >= 0
        ? text
        : "'" + text + "'";

    public static string UnquotedColumnName(string columnExpr) => columnExpr.LastRightPart('.').StripDbQuotes();

    public static string OrderByFields(IOrmLiteDialectProvider dialect, string orderBy)
    {
        if (string.IsNullOrEmpty(orderBy))
            return string.Empty;
            
        var sb = StringBuilderCache.Allocate();

        var fields = orderBy.Split(',');
        const string Asc = "";
        const string Desc = " DESC";

        var orderBySuffix = Asc;
        foreach (var fieldName in fields)
        {
            if (sb.Length > 0)
                sb.Append(", ");
                
            var reverse = fieldName.StartsWith("-");
            var useSuffix = reverse
                ? orderBySuffix == Asc ? Desc : Asc
                : orderBySuffix;
            var useName = reverse ? fieldName.Substring(1) : fieldName;
            var quotedName = dialect.GetQuotedColumnName(useName);

            sb.Append(quotedName + useSuffix);
        }
        return StringBuilderCache.ReturnAndFree(sb);
    }

    public static Regex RegexPassword = new("(Password|Pwd)=([^;,]+(,\\d+)?)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    public static string MaskPassword(string connectionString) => connectionString != null
        ? RegexPassword.Replace(connectionString, "$1=***")
        : null;

}
