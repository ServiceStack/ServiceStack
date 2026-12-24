using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.Serialization;
using NUnit.Framework;
using ServiceStack.Messaging;
using ServiceStack.Text.Common;

namespace ServiceStack.Text.Tests;

[NonParallelizable]
public class RuntimeTypeGenericArgsTests
{
    [SetUp]
    public void SetUp()
    {
        JsConfig.Reset();
        PlainType.SetterCalls = 0;
    }

    [TearDown]
    public void TearDown() => JsConfig.Reset();

    [TestCase(typeof(QueryResponse<PlainType>))]
    [TestCase(typeof(QueryResponse<Process>))]
    [TestCase(typeof(QueryResponse<ProcessStartInfo>))]
    [TestCase(typeof(QueryResponse<PlainType[]>))]
    [TestCase(typeof(QueryResponse<PlainType[][]>))]
    [TestCase(typeof(QueryResponse<List<PlainType>>))]
    [TestCase(typeof(QueryResponse<IList<PlainType>>))]
    [TestCase(typeof(QueryResponse<Dictionary<string, PlainType>>))]
    [TestCase(typeof(QueryResponse<QueryResponse<PlainType>>))]
    [TestCase(typeof(QueryResponse<PlainStruct?>))]
    [TestCase(typeof(Message<PlainType>))]
    [TestCase(typeof(GenericDto<PlainType>))]
    [TestCase(typeof(GenericDto<PlainType>.Nested))]
    public void Rejects_allowed_generic_types_with_disallowed_type_arguments(Type type)
    {
        Assert.That(JsWriter.ShouldAllowRuntimeType(type), Is.False);

        var json = $"{{\"__type\":\"{JsConfig.TypeWriter(type)}\"}}";
        var jsv = $"{{__type:\"{JsConfig.TypeWriter(type)}\"}}";

        Assert.Throws<NotSupportedException>(() => json.FromJson<object>());
        Assert.Throws<NotSupportedException>(() => jsv.FromJsv<object>());
        Assert.Throws<NotSupportedException>(() => $"{{\"Object\":{json}}}".FromJson<RuntimeObject>());
    }

    [Test]
    public void Does_not_populate_disallowed_type_arguments()
    {
        var json = $"{{\"__type\":\"{JsConfig.TypeWriter(typeof(QueryResponse<PlainType>))}\",\"Results\":[{{\"Name\":\"x\"}}]}}";

        var ex = Assert.Throws<NotSupportedException>(() => json.FromJson<object>());
        Assert.That(ex.Message, Does.StartWith("PlainType is not an allowed Runtime Type"));
        Assert.That(PlainType.SetterCalls, Is.EqualTo(0));
    }

    [TestCase(typeof(QueryResponse<DtoType>))]
    [TestCase(typeof(QueryResponse<RuntimeSerializableType>))]
    [TestCase(typeof(QueryResponse<string>))]
    [TestCase(typeof(QueryResponse<int>))]
    [TestCase(typeof(QueryResponse<int?>))]
    [TestCase(typeof(QueryResponse<decimal>))]
    [TestCase(typeof(QueryResponse<DayOfWeek>))]
    [TestCase(typeof(QueryResponse<DateTime>))]
    [TestCase(typeof(QueryResponse<DateTimeOffset>))]
    [TestCase(typeof(QueryResponse<TimeSpan>))]
    [TestCase(typeof(QueryResponse<Guid>))]
    [TestCase(typeof(QueryResponse<Uri>))]
    [TestCase(typeof(QueryResponse<byte[]>))]
    [TestCase(typeof(QueryResponse<object>))]
    [TestCase(typeof(QueryResponse<Dictionary<string, object>>))]
    [TestCase(typeof(QueryResponse<List<DtoType>>))]
    [TestCase(typeof(QueryResponse<KeyValuePair<string, string>>))]
    [TestCase(typeof(Message<DtoType>))]
#if NET6_0_OR_GREATER
    [TestCase(typeof(QueryResponse<DateOnly>))]
    [TestCase(typeof(QueryResponse<TimeOnly>))]
#endif
    public void Allows_generic_types_with_safe_type_arguments(Type type)
    {
        var json = $"{{\"__type\":\"{JsConfig.TypeWriter(type)}\"}}";
        Assert.That(json.FromJson<object>(), Is.TypeOf(type));
    }

    [Test]
    public void Checks_runtime_types_inside_object_type_arguments()
    {
        var json = $"{{\"__type\":\"{JsConfig.TypeWriter(typeof(QueryResponse<object>))}\",\"Results\":[{{\"__type\":\"{JsConfig.TypeWriter(typeof(PlainType))}\",\"Name\":\"x\"}}]}}";

        Assert.Throws<NotSupportedException>(() => json.FromJson<object>());
        Assert.That(PlainType.SetterCalls, Is.EqualTo(0));
    }

    [Test]
    public void AllowRuntimeType_can_allow_type_arguments_or_whole_type()
    {
        var type = typeof(QueryResponse<PlainType>);
        var json = $"{{\"__type\":\"{JsConfig.TypeWriter(type)}\"}}";

        JsConfig.AllowRuntimeType = x => x == typeof(PlainType);
        Assert.That(json.FromJson<object>(), Is.TypeOf(type));

        JsConfig.AllowRuntimeType = x => x == type;
        Assert.That(json.FromJson<object>(), Is.TypeOf(type));
    }

    [Test]
    public void Allows_type_info_matching_the_declared_type()
    {
        var type = typeof(QueryResponse<PlainType>);
        var json = $"{{\"__type\":\"{JsConfig.TypeWriter(type)}\",\"Results\":[{{\"Name\":\"x\"}}]}}";
        var jsv = $"{{__type:\"{JsConfig.TypeWriter(type)}\",Results:[{{Name:x}}]}}";

        Assert.That(json.FromJson<QueryResponse<PlainType>>().Results[0].Name, Is.EqualTo("x"));
        Assert.That(jsv.FromJsv<QueryResponse<PlainType>>().Results[0].Name, Is.EqualTo("x"));
    }

    [TestCase("{\"Object\":_ \"__type\":\"ServiceStack.Text.Tests.RuntimeTypeGenericArgsTests+ParseType\"}")]
    [TestCase("{\"Object\":_ \"__type\":\"ServiceStack.Text.Tests.RuntimeTypeGenericArgsTests+ParseType\",\"A\":1}")]
    public void Rejects_malformed_type_info_that_skips_the_object_start(string json)
    {
        JsConfig.TypeFinder = name => name.Contains("ParseType") ? typeof(ParseType) : null;
        ParseType.Calls = 0;

        object result = null;
        Exception error = null;
        try { result = json.FromJson<RuntimeObject>()?.Object; }
        catch (Exception e) { error = e; }

        Assert.That(ParseType.Calls, Is.EqualTo(0), "untrusted type was parsed");
        Assert.That(result, Is.Not.TypeOf<ParseType>());
        Assert.That(error, Is.Null.Or.TypeOf<NotSupportedException>());
    }

    public class PlainType
    {
        public static int SetterCalls;
        private string name;
        public string Name
        {
            get => name;
            set { name = value; SetterCalls++; }
        }
    }

    public struct PlainStruct
    {
        public int Id { get; set; }
    }

    public class ParseType
    {
        public static int Calls;
        public static ParseType Parse(string value)
        {
            Calls++;
            return new ParseType();
        }
    }

    [DataContract]
    public class GenericDto<T>
    {
        [DataMember] public T Value { get; set; }

        [DataContract]
        public class Nested
        {
            [DataMember] public T Value { get; set; }
        }
    }
}
