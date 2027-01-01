using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using ServiceStack.Script;
using ServiceStack.Text;
using ServiceStack.Text.Json;

namespace ServiceStack;

public static class JSON
{
    public static Dictionary<string, object> ParseObject(string json) => (Dictionary<string, object>) parse(json);
    public static bool TryParseObject(string json, out Dictionary<string,object> value)
    {
        try
        {
            if (parse(json) is Dictionary<string,object> obj)
            {
                value = obj;
                return true;
            }
        }
        catch
        {
            // ignored
        }
        value = null;
        return false;
    }

    public static List<object> ParseArray(string json) => (List<object>) parse(json);
    public static bool TryParseArray(string json, out List<object> value)
    {
        try
        {
            if (parse(json) is List<object> list)
            {
                value = list;
                return true;
            }
        }
        catch
        {
            // ignored
        }
        value = null;
        return false;
    }

    public static object parse(string json)
    {
        json.AsSpan().ParseJsToken(out var token);
        return token?.Evaluate(JS.CreateScope());
    }

    /// <summary>
    /// Parses JSON and JS Object literals that only contain data. Unlike parse() it doesn't evaluate expressions and
    /// limits nesting to JsConfig.MaxDepth, as it's used to deserialize object values in untrusted requests.
    /// </summary>
    public static object parseSpan(ReadOnlySpan<char> json)
    {
        if (json.Length == 0) 
            return null;
        var firstChar = json[0];

        bool isEscapedJsonString(ReadOnlySpan<char> js) =>
            js.StartsWith(@"{\") || js.StartsWith(@"[{\");

        if (firstChar >= '0' && firstChar <= '9')
        {
            try {
                var longValue = MemoryProvider.Instance.ParseInt64(json);
                return longValue >= int.MinValue && longValue <= int.MaxValue
                    ? (int) longValue
                    : longValue;
            } catch {}

            if (json.TryParseDouble(out var doubleValue))
                return doubleValue;
        }
        else if ((firstChar == '{' || firstChar == '[') 
                 && !isEscapedJsonString(json.TrimStart())) 
        {
            ParseData(json, depth:0, out var value);
            return value;
        }
        else if (json.Length == 4)
        {
            if (firstChar == 't' && json[1] == 'r' && json[2] == 'u' && json[3] == 'e')
                return true;
            if (firstChar == 'n' && json[1] == 'u' && json[2] == 'l' && json[3] == 'l')
                return null;
        }
        else if (json.Length == 5 && firstChar == 'f' && json[1] == 'a' && json[2] == 'l' && json[3] == 's' && json[4] == 'e')
        {
            return false;
        }
                
        var unescapedString = JsonTypeSerializer.Unescape(json);
        return unescapedString.ToString();
    }

    private static ReadOnlySpan<char> ParseData(ReadOnlySpan<char> json, int depth, out object value)
    {
        json = json.AdvancePastWhitespace();
        var c = json.SafeGetChar(0);
        switch (c)
        {
            case '{':
                return ParseDataObject(json, depth + 1, out value);
            case '[':
                return ParseDataArray(json, depth + 1, out value);
            case '"':
            case '\'':
            case '`':
            case '\u2032':
                return ParseDataString(json, out value);
            case '-':
            case '+':
                json = json.Advance(1);
                json = json.SafeGetChar(0).IsDigit()
                    ? ParseDataNumber(json, out var number)
                    : ParseDataIdentifier(json, out number);
                value = c.GetUnaryOperator().Evaluate(number);
                return json;
            default:
                return c.IsDigit()
                    ? ParseDataNumber(json, out value)
                    : ParseDataIdentifier(json, out value);
        }
    }

    private static bool IsDigit(this char c) => c >= '0' && c <= '9';

    private static void AssertDataDepth(int depth)
    {
        var maxDepth = JsConfig.MaxDepth;
        if (depth > maxDepth)
            throw new SerializationException($"Exceeded MaxDepth limit of {maxDepth} attempting to deserialize JSON");

        RuntimeHelpers.EnsureSufficientExecutionStack();
    }

    private static ReadOnlySpan<char> ParseDataObject(ReadOnlySpan<char> json, int depth, out object value)
    {
        AssertDataDepth(depth);

        var to = new Dictionary<string, object>();
        value = to;
        json = json.Advance(1).AdvancePastWhitespace();
        while (json.Length > 0)
        {
            if (json[0] == '}')
                return json.Advance(1);

            object keyValue = null;
            string key;
            switch (json[0])
            {
                case '"':
                case '\'':
                case '`':
                case '\u2032':
                    json = ParseDataString(json, out keyValue);
                    key = (string)keyValue;
                    break;
                default:
                    if (json[0].IsDigit())
                    {
                        json = ParseDataNumber(json, out keyValue);
                        key = keyValue.ToString();
                    }
                    else
                    {
                        json = json.ParseVarName(out var name);
                        key = name.ToString();
                    }
                    break;
            }

            json = json.AdvancePastWhitespace();
            if (json.FirstCharEquals(':'))
            {
                json = ParseData(json.Advance(1), depth, out var propValue);
                to[key] = propValue;
            }
            else if (json.FirstCharEquals(',') || json.FirstCharEquals('}')) // shorthand
                to[key] = keyValue;
            else
                throw new SyntaxErrorException($"Unterminated object literal near: {json.DebugLiteral()}");

            json = AdvancePastDataSeparator(json, '}');
        }
        return json;
    }

    private static ReadOnlySpan<char> ParseDataArray(ReadOnlySpan<char> json, int depth, out object value)
    {
        AssertDataDepth(depth);

        var to = new List<object>();
        value = to;
        json = json.Advance(1).AdvancePastWhitespace();
        while (!json.FirstCharEquals(']'))
        {
            if (json.Length == 0)
                throw new SyntaxErrorException("Expected ']' but was <end>");

            json = ParseData(json, depth, out var item);
            to.Add(item);
            json = AdvancePastDataSeparator(json, ']');
        }
        return json.Advance(1);
    }

    private static ReadOnlySpan<char> AdvancePastDataSeparator(ReadOnlySpan<char> json, char termination)
    {
        json = json.AdvancePastWhitespace();
        if (json.Length == 0 || json[0] == termination)
            return json;
        if (json[0] != ',')
            throw new SyntaxErrorException($"Expected ',' or '{termination}' but was {json.DebugFirstChar()} near: {json.DebugLiteral()}");

        return json.Advance(1).AdvancePastWhitespace();
    }

    private static ReadOnlySpan<char> ParseDataString(ReadOnlySpan<char> json, out object value)
    {
        if (json[0] == '`')
        {
            var endPos = json.IndexOfQuotedString('`', out _);
            if (endPos > 0 && json.Slice(0, endPos).IndexOf("${".AsSpan()) >= 0)
                throw new SyntaxErrorException($"Expressions are not supported in JSON near: {json.DebugLiteral()}");
        }

        json = json.ParseJsToken(out var token);
        value = token is JsLiteral literal
            ? literal.Value
            : token.Evaluate(default); // template literal without expressions
        return json;
    }

    private static ReadOnlySpan<char> ParseDataNumber(ReadOnlySpan<char> json, out object value)
    {
        var i = 1;
        var isReal = false;
        while (i < json.Length)
        {
            var c = json[i];
            if (c is '.' or 'e' or 'E' || (c is '+' or '-' && json[i - 1] is 'e' or 'E'))
                isReal = true;
            else if (!c.IsDigit())
                break;
            i++;
        }

        var number = json.Slice(0, i);
        if (!number[i - 1].IsDigit())
            throw new SyntaxErrorException($"Invalid number near: {json.DebugLiteral()}");

        value = isReal
            ? ScriptConfig.ParseRealNumber(number)
            : number.ParseInteger();
        return json.Advance(i);
    }

    private static ReadOnlySpan<char> ParseDataIdentifier(ReadOnlySpan<char> json, out object value)
    {
        json = json.ParseVarName(out var name);
        value = name.EqualsOrdinal("true")
            ? true
            : name.EqualsOrdinal("false")
                ? false
                : null; // null, undefined, NaN and any other identifier
        return json;
    }

    public static string stringify(object value) => value.ToJson();
    
    public static object Deserialize(string json, Type type)
    {
        if (type == null)
            throw new ArgumentNullException(nameof(type));
        if (string.IsNullOrEmpty(json))
            return type.GetDefaultValue();

        var ret = parse(json);
        if (ret == null)
            return type.GetDefaultValue();

        if (ret is Dictionary<string, object> objDict)
        {
            if (type == typeof(Dictionary<string, object>))
                return objDict;
            
            return objDict.FromObjectDictionary(type);
        }
        if (ret is List<object> objList)
        {
            if (type == typeof(List<object>))
                return objList;
            
            var list = (System.Collections.IList)type.CreateInstance();
            var itemType = type.GetCollectionType();
            foreach (var oItem in objList)
            {
                if (oItem is Dictionary<string, object> itemDict)
                {
                    var item = itemDict.FromObjectDictionary(itemType);
                    list.Add(item);
                }
                else
                {
                    if (itemType == typeof(object))
                    {
                        list.Add(oItem);
                    }
                    else
                    {
                        var item = oItem.ConvertTo(itemType);
                        list.Add(item);
                    }
                }
            }
            return list;
        }

        if (type == typeof(object))
            return ret;
        var to = ret.ConvertTo(type);
        return to;
    }
}

public static class JS
{
    public const string EvalCacheKeyPrefix = "scriptvalue:";
    public const string EvalScriptCacheKeyPrefix = "scriptvalue.script:";
    public const string EvalAstCacheKeyPrefix = "scriptvalue.ast:";
        
    /// <summary>
    /// Configure ServiceStack.Text JSON Serializer to use Templates JS parsing
    /// </summary>
    public static void Configure()
    {
        JsonTypeSerializer.Instance.ObjectDeserializer = JSON.parseSpan;
    }

    public static void UnConfigure() => JsonTypeSerializer.Instance.ObjectDeserializer = null;

    public static ScriptScopeContext CreateScope(Dictionary<string, object> args = null, ScriptMethods functions = null)
    {
        var context = new ScriptContext();
        if (functions != null)
            context.ScriptMethods.Insert(0, functions);

        context.Init();
        return new ScriptScopeContext(new PageResult(context.EmptyPage), null, args);
    }

    /// <summary>
    /// Parse JS Expression into an AST Token
    /// </summary>
    public static JsToken expression(string js)
    {
        js.ParseJsExpression(out var token);
        return token;
    }

    /// <summary>
    /// Returns cached AST of a single expression
    /// </summary>
    public static JsToken expressionCached(ScriptContext context, string expr)
    {
        var evalAstCacheKey = EvalAstCacheKeyPrefix + expr;
        var ret = (JsToken)context.Cache.GetOrAdd(evalAstCacheKey, key =>
            expression(expr));
        return ret;
    }

    /// <summary>
    /// Returns cached AST of a script
    /// </summary>
    public static SharpPage scriptCached(ScriptContext context, string evalCode)
    {
        var evalScriptCacheKey = EvalScriptCacheKeyPrefix + evalCode;
        var ret = (SharpPage)context.Cache.GetOrAdd(evalScriptCacheKey, key =>
            context.CodeSharpPage(evalCode));
        return ret;
    }

    public static object eval(string js) => eval(js, CreateScope());
    public static object eval(string js, ScriptScopeContext scope) => eval(js.AsSpan(), scope);
    public static object eval(ReadOnlySpan<char> js, ScriptScopeContext scope)
    {
        js.ParseJsExpression(out var token);
        return ScriptLanguage.UnwrapValue(token.Evaluate(scope));
    }

    public static object eval(ScriptContext context, string expr, Dictionary<string, object> args = null) =>
        eval(context, expr.AsSpan(), args);
    public static object eval(ScriptContext context, ReadOnlySpan<char> expr, Dictionary<string, object> args=null)
    {
        return eval(expr, new ScriptScopeContext(new PageResult(context.EmptyPage), null, args));
    }
    public static object eval(ScriptContext context, JsToken token, Dictionary<string, object> args=null)
    {
        return ScriptLanguage.UnwrapValue(token.Evaluate(new ScriptScopeContext(new PageResult(context.EmptyPage), null, args)));
    }
        
    /// <summary>
    /// Lightweight expression evaluator of a single JS Expression with results cached in global context cache
    /// </summary>
    public static object evalCached(ScriptContext context, string expr)
    {
        var evalValue = context.Cache.GetOrAdd(EvalCacheKeyPrefix + expr,
            key => eval(context, expr.AsSpan()));
        return evalValue;
    }

    public static Dictionary<string, object> ParseObject(string js)
    {
        return eval(js) as Dictionary<string,object>;
    }
}
