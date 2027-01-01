using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Funq;
using NUnit.Framework;
using ServiceStack.Auth;
using ServiceStack.Script;
using ServiceStack.Text;

namespace ServiceStack.WebHost.Endpoints.Tests.ScriptTests;

/// <summary>
/// Object values in requests are untrusted, so nested values must return an error instead of crashing the process
/// and they can't contain expressions. A regression in the nesting tests crashes the test runner.
/// </summary>
[TestFixture, NonParallelizable]
public class JsonUntrustedTests
{
    public class HasObject { public object Value { get; set; } }
    public class HasDictionary { public Dictionary<string, object> Value { get; set; } }
    public class HasList { public List<object> Value { get; set; } }

    [SetUp] public void SetUp() => JS.Configure();
    [TearDown] public void TearDown() => JS.UnConfigure();

    static string Repeat(string text, int times) => new StringBuilder().Insert(0, text, times).ToString();

    public static string Nested(string kind, int depth) => kind switch {
        "array" => Repeat("[", depth) + Repeat("]", depth),
        "unclosed" => Repeat("[", depth),
        "object" => Repeat("{\"a\":", depth) + "1" + Repeat("}", depth),
        "parens" => "[" + Repeat("(", depth) + "1" + Repeat(")", depth) + "]",
        "unary" => "[" + Repeat("!", depth) + "1]",
        "minus" => "[" + Repeat("- ", depth) + "1]",
        "ternary" => "[" + Repeat("1?", depth) + "1" + Repeat(":1", depth) + "]",
        "call" => "[" + Repeat("abs(", depth) + "1" + Repeat(")", depth) + "]",
        "arrow" => "[" + Repeat("a=>", depth) + "1]",
        "binary" => "[" + Repeat("1+", depth) + "1]",
        "logical" => "[" + Repeat("1&&", depth) + "1]",
        "index" => "[" + Repeat("a[", depth) + "1" + Repeat("]", depth) + "]",
        "member" => "[a" + Repeat(".a", depth) + "]",
        "methods" => "[a" + Repeat(".a()", depth) + "]",
        "key" => "{(" + Repeat("1+", depth) + "1):1}",
        "spread" => Repeat("[...", depth) + Repeat("]", depth),
        _ => throw new NotSupportedException(kind),
    };

    public static readonly string[] Kinds = { "array", "unclosed", "object", "parens", "unary", "minus", "ternary", "call",
        "arrow", "binary", "logical", "index", "member", "methods", "key", "spread" };

    // Use the same stack size in all environments
    static Exception RunInThread(Action fn)
    {
        Exception error = null;
        var thread = new Thread(() => { try { fn(); } catch (Exception e) { error = e; } }, 1024 * 1024);
        thread.Start();
        Assert.That(thread.Join(TimeSpan.FromSeconds(20)), Is.True, "Timed out");
        return error;
    }

    [TestCaseSource(nameof(Kinds))]
    public void Deeply_nested_object_values_throw(string kind)
    {
        foreach (var depth in new[] { 1000, 50000 })
        {
            var value = Nested(kind, depth);
            Assert.That(RunInThread(() => JSON.parseSpan(value.AsSpan())), Is.Not.Null, $"{kind} {depth}");

            HasObject dto = null;
            RunInThread(() => dto = ("{\"Value\":" + value + "}").FromJson<HasObject>());
            Assert.That(dto?.Value, Is.Null, $"{kind} {depth}");
        }
    }

    [TestCaseSource(nameof(Kinds))]
    public void Deeply_nested_JSON_parse_and_expressions_do_not_crash(string kind)
    {
        var js = Nested(kind, 50000);
        RunInThread(() => JSON.parse(js));
        RunInThread(() => JS.expression(js).ToString());
        RunInThread(() => JS.eval(js));
    }

    [Test]
    public void Deeply_nested_dictionary_list_and_quoted_values_do_not_crash()
    {
        var nested = Nested("array", 50000);
        RunInThread(() => ("{\"Value\":{\"k\":" + nested + "}}").FromJson<HasDictionary>());
        RunInThread(() => ("{\"Value\":[" + nested + "]}").FromJson<HasList>());
        RunInThread(() => ("{\"Value\":\"" + nested + "\"}").FromJson<HasObject>());
    }

    [Test]
    public void Uses_MaxDepth()
    {
        Assert.That(JSON.parseSpan(Nested("array", 50).AsSpan()), Is.InstanceOf<List<object>>());
        Assert.That(JSON.parseSpan(Nested("object", 50).AsSpan()), Is.InstanceOf<Dictionary<string, object>>());
        Assert.Throws<SerializationException>(() => JSON.parseSpan(Nested("array", 51).AsSpan()));
        Assert.Throws<SerializationException>(() => JSON.parseSpan(Nested("object", 51).AsSpan()));

        using (JsConfig.With(new ServiceStack.Text.Config { MaxDepth = 200 }))
            Assert.That(JSON.parseSpan(Nested("array", 200).AsSpan()), Is.InstanceOf<List<object>>());
        using (JsConfig.With(new ServiceStack.Text.Config { MaxDepth = int.MaxValue }))
            Assert.That(RunInThread(() => JSON.parseSpan(Nested("array", 50000).AsSpan())), Is.Null.Or.InstanceOf<InsufficientExecutionStackException>());
    }

    [Test]
    public void Nested_expressions_do_not_take_exponential_time()
    {
        // doubled for each level, so this would never complete
        var js = Repeat("(", 60) + "1" + Repeat("+1)", 60);
        object result = null;
        Assert.That(RunInThread(() => result = JS.eval(js)), Is.Null);
        Assert.That(result, Is.EqualTo(61));
    }

    [TestCase("[1+1]")]
    [TestCase("[add(1,2)]")]
    [TestCase("{\"a\":add(1,2)}")]
    [TestCase("['a'.repeat(3)]")]
    [TestCase("[now.Year]")]
    [TestCase("[(1)]")]
    [TestCase("[!1]")]
    [TestCase("[1?2:3]")]
    [TestCase("[a=>1]")]
    [TestCase("[...[1]]")]
    [TestCase("{...a}")]
    [TestCase("[`a${1}`]")]
    [TestCase("[1.a]")]
    [TestCase("[1 2]")]
    [TestCase("[1,,2]")]
    [TestCase("[2019-01-01]")]
    public void Does_not_evaluate_expressions_in_object_values(string value)
    {
        Assert.Throws<SyntaxErrorException>(() => JSON.parseSpan(value.AsSpan()));
        Assert.That(("{\"Value\":" + value + "}").FromJson<HasObject>()?.Value, Is.Null);
        Assert.That(("{\"Value\":" + value.ToJson() + "}").FromJson<HasObject>()?.Value, Is.Null.Or.EqualTo(value));
    }

    [Test]
    public void Expressions_are_still_evaluated_by_JSON_parse_and_JS_eval()
    {
        Assert.That(JSON.parse("[1+1]"), Is.EqualTo(new object[] { 2 }));
        Assert.That(JS.eval("add(1,2)"), Is.EqualTo(3));
    }

    // Values must be the same as the values returned by evaluating them
    [TestCase("[]")]
    [TestCase("{}")]
    [TestCase("[[],{}]")]
    [TestCase("[1,-1,+1,0,2147483648,-2147483649,9223372036854775807]")]
    [TestCase("[1.5,-1.5,0.1,1E+5,1.5e-3,-2e+10]")]
    [TestCase("[true,false,null,undefined,NaN]")]
    [TestCase("[\"\",\"a\",\"\\\"q\\\"\",\"\\u00e9\\n\\t\\\\\",\"[1+1]\",\"{a}\",\"é′\"]")]
    [TestCase("['a',`b`,`c\\n`]")]
    [TestCase("{\"a\":1,\"b\":{\"c\":[1,{\"d\":null}]},\"a\":2}")]
    [TestCase("{a:1,'b':2,4:5,$d:6,_e:7}")]
    [TestCase("{\"a b\":1,\"\":2}")]
    [TestCase("{a,\"b\",c:1}")]
    [TestCase(" [ 1 , 2 , ] ", "trim")]
    [TestCase("{ \"a\" : 1 , \n\t\"b\" : [ 1 ,\r\n 2 ] , }")]
    [TestCase("{\"a\":1")]
    public void Data_is_the_same_as_when_evaluated(string json, string trim = null)
    {
        if (trim != null) json = json.Trim();
        var actual = JSON.parseSpan(json.AsSpan());
        var expected = JSON.parse(json);
        AssertSame(actual, expected);
    }

    [Test]
    public void Can_parse_all_JSON_numbers()
    {
        Assert.That(JSON.parseSpan("[1e5,1E5,1.5e3,-1e2,2e-2]".AsSpan()), Is.EqualTo(new object[] { 1e5, 1e5, 1500d, -100d, 0.02 }));
        foreach (var invalid in new[] { "[1.]", "[1e]", "[1e+]", "[1.2.3]", "[1e5e5]", "[1+]" })
            Assert.Catch(() => JSON.parseSpan(invalid.AsSpan()), invalid);
    }

    static void AssertSame(object actual, object expected)
    {
        Assert.That(actual?.GetType(), Is.EqualTo(expected?.GetType()));
        if (expected is Dictionary<string, object> map)
        {
            var to = (Dictionary<string, object>)actual;
            Assert.That(to.Keys, Is.EqualTo(map.Keys));
            foreach (var entry in map) AssertSame(to[entry.Key], entry.Value);
        }
        else if (expected is List<object> list)
        {
            var to = (List<object>)actual;
            Assert.That(to.Count, Is.EqualTo(list.Count));
            for (var i = 0; i < list.Count; i++) AssertSame(to[i], list[i]);
        }
        else Assert.That(actual, Is.EqualTo(expected));
    }
}

[Route("/untrusted/open", "POST")]
public class UntrustedOpen : IReturn<UntrustedResponse> { public object Value { get; set; } }
[Route("/untrusted/secure", "POST")]
public class UntrustedSecure : IReturn<UntrustedResponse> { public object Value { get; set; } }
public class UntrustedResponse { public string Result { get; set; } }

public class UntrustedServices : Service
{
    public object Any(UntrustedOpen request) => new UntrustedResponse { Result = request.Value.ToJson() };
    [Authenticate]
    public object Any(UntrustedSecure request) => new UntrustedResponse { Result = request.Value.ToJson() };
}

[TestFixture, NonParallelizable]
public class JsonUntrustedRequestTests
{
    class AppHost : AppSelfHostBase
    {
        public AppHost() : base(nameof(JsonUntrustedRequestTests), typeof(UntrustedServices).Assembly) { }
        public override void Configure(Container container)
        {
            Plugins.Add(new AuthFeature(() => new AuthUserSession(), new IAuthProvider[] { new CredentialsAuthProvider() }));
            Plugins.Add(new SharpPagesFeature());
        }
    }

    ServiceStackHost appHost;
    [OneTimeSetUp] public void OneTimeSetUp() => appHost = new AppHost().Init().Start(Config.ListeningOn);
    [OneTimeTearDown] public void OneTimeTearDown() => appHost.Dispose();

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    static async Task<(int, string)> PostAsync(string path, string json)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Config.ListeningOn.CombineWith(path)) {
            Content = new StringContent(json, Encoding.UTF8, MimeTypes.Json),
        };
        req.Headers.Add("Accept", MimeTypes.Json);
        using var res = await Http.SendAsync(req);
        return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    [Test]
    public async Task Nested_requests_do_not_crash_server()
    {
        foreach (var kind in JsonUntrustedTests.Kinds)
        {
            var body = "{\"Value\":" + JsonUntrustedTests.Nested(kind, 5000) + "}";
            foreach (var path in new[] { "/untrusted/open", "/untrusted/secure", "/json/reply/UntrustedOpen", "/api/UntrustedOpen" })
            {
                // invalid values are null unless using StrictMode
                var (status, res) = await PostAsync(path, body);
                Assert.That(status, Is.EqualTo(path == "/untrusted/secure" ? 401 : 200), $"{path} {kind}");
                if (status == 200)
                    Assert.That(res.FromJson<UntrustedResponse>().Result, Is.EqualTo("null").Or.Null.Or.Empty, $"{path} {kind}");
            }
        }
        var (ok, response) = await PostAsync("/untrusted/open", "{\"Value\":{\"a\":[1,{\"b\":\"c\"}]}}");
        Assert.That(ok, Is.EqualTo(200));
        Assert.That(response.FromJson<UntrustedResponse>().Result, Is.EqualTo("{\"a\":[1,{\"b\":\"c\"}]}"));
    }

    [Test]
    public async Task Requests_can_not_evaluate_expressions()
    {
        var (status, response) = await PostAsync("/untrusted/open", "{\"Value\":[add(1,2)]}");
        Assert.That(status, Is.EqualTo(200));
        Assert.That(response.FromJson<UntrustedResponse>().Result, Is.EqualTo("null").Or.Null.Or.Empty);
    }
}
