using System;
using System.Collections.Generic;
using System.Text;

namespace ServiceStack.OrmLite.Support;

/// <summary>
/// Replaces the params of a SQL statement in a single pass over the original SQL, so replaced values are never scanned.
/// String literals, quoted names and comments are copied as-is.
/// </summary>
internal static class SqlParamMerger
{
    public static string StripPrefix(string paramName, string paramString)
    {
        if (paramName.StartsWith(paramString, StringComparison.Ordinal))
            return paramName.Substring(paramString.Length);
        return paramName.StartsWith("@", StringComparison.Ordinal) ? paramName.Substring(1) : paramName;
    }

    /// <param name="values">SQL literals by param name, without its prefix</param>
    public static string Merge(string sql, Dictionary<string, string> values, string paramString, bool backslashEscapes)
    {
        var sb = new StringBuilder(sql.Length + values.Count * 16);
        var i = 0;
        while (i < sql.Length)
        {
            var end = SkipLiteral(sql, i, backslashEscapes);
            if (end > i)
            {
                sb.Append(sql, i, end - i);
                i = end;
                continue;
            }

            var prefixLength = GetPrefixLength(sql, i, paramString);
            if (prefixLength > 0)
            {
                var nameEnd = i + prefixLength;
                while (nameEnd < sql.Length && IsNameChar(sql[nameEnd]))
                    nameEnd++;
                if (values.TryGetValue(sql.Substring(i + prefixLength, nameEnd - i - prefixLength), out var value))
                {
                    sb.Append(value);
                    i = nameEnd;
                    continue;
                }
            }

            sb.Append(sql[i++]);
        }
        return sb.ToString();
    }

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    // Ignores prefix chars within other tokens, e.g. @@version and ::int
    private static int GetPrefixLength(string sql, int i, string paramString)
    {
        var length = string.CompareOrdinal(sql, i, paramString, 0, paramString.Length) == 0
            ? paramString.Length
            : sql[i] == '@' ? 1 : 0;
        if (length == 0 || i == 0)
            return length;
        var prev = sql[i - 1];
        return IsNameChar(prev) || prev == '@' || prev == ':' ? 0 : length;
    }

    // Returns the end of the literal, quoted name or comment that starts at i, or i if there isn't one
    private static int SkipLiteral(string sql, int i, bool backslashEscapes)
    {
        var c = sql[i];
        switch (c)
        {
            case '\'':
                // PostgreSQL's E'' strings always have backslash escapes
                var isEscapeString = i > 0 && (sql[i - 1] is 'E' or 'e') && (i == 1 || !IsNameChar(sql[i - 2]));
                return SkipQuoted(sql, i, backslashEscapes || isEscapeString);
            case '"':
                return SkipQuoted(sql, i, backslashEscapes);
            case '`':
                return SkipQuoted(sql, i, false);
            case '-' when i + 1 < sql.Length && sql[i + 1] == '-':
                var eol = sql.IndexOf('\n', i);
                return eol >= 0 ? eol + 1 : sql.Length;
            case '/' when i + 1 < sql.Length && sql[i + 1] == '*':
                var close = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                return close >= 0 ? close + 2 : sql.Length;
            default:
                return i;
        }
    }

    private static int SkipQuoted(string sql, int start, bool backslashEscapes)
    {
        for (var i = start + 1; i < sql.Length; i++)
        {
            if (backslashEscapes && sql[i] == '\\')
                i++;
            else if (sql[i] == sql[start])
            {
                if (i + 1 >= sql.Length || sql[i + 1] != sql[start])
                    return i + 1;
                i++; // escaped by doubling it
            }
        }
        return sql.Length;
    }
}
