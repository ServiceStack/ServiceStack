#nullable enable

using System;
using System.Text.Json.Nodes;
using NUnit.Framework;
using ServiceStack.Host;
using ServiceStack.Testing;
using ServiceStack.Text;

namespace ServiceStack.AiTests;

[NonParallelizable]
public class ApiDescribeSchemaTests
{
    class ToolResponse
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    [Test]
    public void Api_describe_schema_is_the_Request_DTO_metadata_schema()
    {
        using var appHost = new BasicAppHost(typeof(MetadataSchemaService).Assembly).Init();

        var expected = MetadataSchemaGenerator.CreateSchema(typeof(MetadataSchema));
        var actual = JsonNode.Parse(ApiToolRegistry.CreateInputSchema(typeof(MetadataSchema)).ToJson());

        Assert.That(JsonNode.DeepEquals(actual, expected), Is.True);
        Assert.That(actual!["$id"]!.GetValue<string>(), Is.EqualTo("/api/MetadataSchema"));
        Assert.That(actual["request"]!.GetValue<string>(), Is.EqualTo(nameof(MetadataSchema)));
        Assert.That(actual["properties"]!["Name"]!["type"]!.GetValue<string>(), Is.EqualTo("string"));
    }

    [Test]
    public void Api_describe_can_include_Response_DTO_schema()
    {
        using var appHost = new BasicAppHost(typeof(MetadataSchemaService).Assembly).Init();

        var actual = JsonNode.Parse(ApiToolRegistry.CreateOutputSchema(typeof(ToolResponse)).ToJson());

        Assert.That(actual!["$id"]!.GetValue<string>(), Is.EqualTo("#ToolResponse"));
        Assert.That(actual["properties"]!["Id"]!["type"]!.GetValue<string>(), Is.EqualTo("integer"));
        Assert.That(actual["properties"]!["Name"]!["type"]!.GetValue<string>(), Is.EqualTo("string"));
    }

    class ModelWithTimes
    {
        public DateOnly Day { get; set; }
        public TimeOnly? At { get; set; }
        public System.Collections.Generic.List<TimeOnly>? Times { get; set; }
    }

    [Test]
    public void Schemas_have_the_format_of_dates_and_times()
    {
        var properties = MetadataSchemaGenerator.CreateModelSchema(typeof(ModelWithTimes))["properties"]!;
        Assert.That(properties["Day"]!["format"]?.ToString(), Is.EqualTo("date"));
        Assert.That(properties["At"]!["format"]?.ToString(), Is.EqualTo("time"));
        Assert.That(properties["Times"]!["items"]!["format"]?.ToString(), Is.EqualTo("time"));
    }

    [Test]
    public void Schema_name_of_Gateway_requests_is_not_from_the_page_they_were_called_from()
    {
        using var appHost = new BasicAppHost(typeof(MetadataSchemaService).Assembly).Init();

        Assert.That(SchemaRoute.RouteName(new BasicRequest { PathInfo = "/bookings" }, "Booking"), Is.EqualTo("Booking"));
        Assert.That(SchemaRoute.RouteName(new BasicRequest { PathInfo = "/auto/Booking.json" }, "Booking.json"), Is.EqualTo("Booking"));
        Assert.That(SchemaRoute.RouteName(new BasicRequest { PathInfo = "/auto/Booking.json" }, null), Is.EqualTo("Booking"));
    }

    class ModelWithDescriptions
    {
        [System.ComponentModel.Description("Name of the guest")]
        public string? Name { get; set; }
        [Input(Label = "Guest", Help = "Name of the guest")]
        public string? Guest { get; set; }
    }

    [Test]
    public void Descriptions_used_as_a_title_are_not_repeated_in_help()
    {
        var properties = MetadataSchemaGenerator.CreateModelSchema(typeof(ModelWithDescriptions))["properties"]!;
        Assert.That(properties["Name"]!["title"]?.ToString(), Is.EqualTo("Name of the guest"));
        Assert.That(properties["Name"]!["ui"]?["help"], Is.Null);
        Assert.That(properties["Guest"]!["title"]?.ToString(), Is.EqualTo("Guest"));
        Assert.That(properties["Guest"]!["ui"]!["help"]?.ToString(), Is.EqualTo("Name of the guest"));
    }

    class ModelWithDict
    {
        public int Id { get; set; }
        public System.Collections.Generic.Dictionary<string, string>? Meta { get; set; }
    }

    [Test]
    public void Metadata_schema_generator_creates_additionalProperties_for_dictionary()
    {
        var schema = MetadataSchemaGenerator.CreateModelSchema(typeof(ModelWithDict));
        var metaProp = schema["properties"]?["Meta"] as System.Text.Json.Nodes.JsonObject;
        Assert.That(metaProp, Is.Not.Null);
        Assert.That(metaProp!["type"]?.ToString(), Is.EqualTo("object"));
        var additionalProps = metaProp["additionalProperties"] as System.Text.Json.Nodes.JsonObject;
        Assert.That(additionalProps, Is.Not.Null);
        Assert.That(additionalProps!["type"]?.ToString(), Is.EqualTo("string"));
    }
}
