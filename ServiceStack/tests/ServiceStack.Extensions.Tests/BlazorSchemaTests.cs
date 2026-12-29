#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;
using ServiceStack.Blazor;
using ServiceStack.Blazor.Components;
using JsonObject = System.Text.Json.Nodes.JsonObject;

namespace ServiceStack.Extensions.Tests;

/// <summary>
/// The logic behind the ServiceStack.Blazor schema components
/// </summary>
public class BlazorSchemaTests
{
    static readonly TimeZoneInfo Perth = TimeZoneInfo.FindSystemTimeZoneById("Australia/Perth");
    static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    static readonly List<AutoQueryConvention> Rules = new BlazorConfig().DefaultFilters;

    public class Row
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Notes { get; set; }
        public decimal Cost { get; set; }
        public DateTime? Start { get; set; }
        public TimeOnly? At { get; set; }
        public List<string>? Tags { get; set; }
    }

    static ApiSchema CreateSchema(string operation, bool utc = false) => ApiSchema.Parse($$"""
        {
          "title": "Row", "description": "Row", "request": "Row", "operation": "{{operation}}",
          "auth": { "requiresAuth": true, "requiredRoles": ["Employee"] },
          "required": ["Name"],
          "properties": {
            "Id": { "type": "integer" }, "Name": { "type": "string" }, "Notes": { "type": "string" }, "Cost": { "type": "number" },
            "Start": { "type": "string", "format": "date-time", "ui": { "utc": {{(utc ? "true" : "false")}} } },
            "At": { "type": "string", "format": "time" },
            "Tags": { "type": "array", "items": { "type": "string" } }
          }
        }
        """);

    static Row CreateRow() => new()
    {
        Id = 1, Name = "A", Notes = "N", Cost = 0, At = new TimeOnly(4, 5), Tags = ["x"],
        Start = new DateTime(2027, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc),
    };

    [Test]
    public void Reads_the_schema_of_an_API()
    {
        var schema = CreateSchema("Patch");
        Assert.That(schema.Subtitle, Is.Null, "same as the title");
        Assert.That(schema.OperationType.RequiredRoles, Is.EqualTo(new[] { "Employee" }));
        Assert.That(schema.OperationType.RequiresAnyRole, Is.Null);
        Assert.That(schema.Property("name")!.Required);
        Assert.That(schema.Property("cost")!.Required, Is.False);
    }

    [Test]
    public void Unchanged_form_only_sends_the_key()
    {
        foreach (var timeZone in new[] { Perth, NewYork, TimeZoneInfo.Utc })
        {
            var schema = CreateSchema("Patch");
            var row = CreateRow();
            var data = SchemaForms.ToFormData(schema, row, timeZone);
            Assert.That(data["At"].ToText(), Is.EqualTo("04:05"));

            var request = SchemaForms.CreateRequest(schema, data, timeZone, row, "Id");
            Assert.That(request.Body.Select(x => x.Key), Is.EqualTo(new[] { "Id" }));
            Assert.That(request.Reset, Is.Empty);
        }
    }

    [Test]
    public void Patch_sends_changed_fields_and_resets_emptied_ones()
    {
        var schema = CreateSchema("Patch");
        var row = CreateRow();
        var data = SchemaForms.ToFormData(schema, row, Perth);
        Assert.That(data["Start"].ToText(), Is.EqualTo("2027-01-02T11:04:05"));
        data["Cost"] = 5;
        data["Notes"] = null;
        data["Tags"] = new JsonArray();
        data["At"] = "06:07";
        data["Start"] = "2027-01-02T12:00";

        var request = SchemaForms.CreateRequest(schema, data, Perth, row, "Id");
        Assert.That(request.Reset, Is.EqualTo(new[] { "Notes", "Tags" }));
        var dto = (Row)request.ToDto(typeof(Row));
        Assert.That(dto.Name, Is.Null);
        Assert.That(dto.Cost, Is.EqualTo(5));
        Assert.That(dto.At, Is.EqualTo(new TimeOnly(6, 7)));
        Assert.That(dto.Start!.Value.ToUniversalTime(), Is.EqualTo(new DateTime(2027, 1, 2, 4, 0, 0)));
    }

    [Test]
    public void Update_sends_all_fields_with_dates_as_they_were_loaded()
    {
        var schema = CreateSchema("Update");
        var row = CreateRow();
        // Inputs don't have seconds
        var data = SchemaForms.ToFormData(schema, row, NewYork);
        data["Start"] = data["Start"].ToText()![..16];

        var dto = (Row)SchemaForms.CreateRequest(schema, data, NewYork, row, "Id").ToDto(typeof(Row));
        Assert.That(dto.Start!.Value.ToUniversalTime(), Is.EqualTo(row.Start));
        Assert.That(dto.Name, Is.EqualTo("A"));
        Assert.That(dto.At, Is.EqualTo(row.At));
    }

    [Test]
    public void New_dates_are_only_changed_to_UTC_when_the_App_uses_it()
    {
        var data = new JsonObject { ["Start"] = "2027-03-10T09:30" };
        string? Send(bool utc) => SchemaForms.CreateRequest(CreateSchema("Create", utc), data, NewYork).Body["Start"].ToText();
        Assert.That(Send(utc: false), Is.EqualTo("2027-03-10T09:30"));
        Assert.That(Send(utc: true), Is.EqualTo("2027-03-10T14:30:00.000Z"));
    }

    [Test]
    public void Converts_dates()
    {
        // Dates without a time are the same day in every timezone
        Assert.That(SchemaForms.ToLocalDateTime("2027-01-02T00:00:00.0000000Z", NewYork), Is.EqualTo("2027-01-02T00:00:00"));
        Assert.That(SchemaForms.ToLocalDateTime("2027-01-02T03:04:05+08:00", TimeZoneInfo.Utc), Is.EqualTo("2027-01-01T19:04:05"));
        Assert.That(SchemaForms.ToLocalDateTime("2027-01-02T03:04:05", Perth), Is.EqualTo("2027-01-02T03:04:05"));
        // Dates without a timezone don't get one
        Assert.That(SchemaForms.FromLocalDateTime("2027-01-02T03:04", "2027-01-01T00:00:00", utc: true, Perth), Is.EqualTo("2027-01-02T03:04"));
        // 2:30am doesn't exist when daylight savings starts
        Assert.That(SchemaForms.FromLocalDateTime("2027-03-14T02:30", null, utc: true, NewYork), Is.EqualTo("2027-03-14T07:30:00.000Z"));
    }

    [Test]
    public void Formats_values()
    {
        var hold = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new("en-US");
        try
        {
            string? Format(object value, string? method = null, string? options = null, DateTime? now = null) =>
                SchemaFormats.Format(value, method == null ? null : new() { Method = method, Options = options }, Perth, now);
            var utc = new DateTime(2027, 1, 2, 20, 0, 0, DateTimeKind.Utc);
            Assert.That(Format(utc), Is.EqualTo("2027/01/03 04:00"));
            Assert.That(Format(utc.Date), Is.EqualTo("2027/01/02"));
            Assert.That(Format(new DateTime(2027, 1, 2, 20, 0, 0)), Is.EqualTo("2027/01/02 20:00"));
            Assert.That(Format(utc, "Intl.DateTimeFormat", "{dateStyle:'long'}"), Is.EqualTo("January 3, 2027"));
            Assert.That(Format(utc, "Intl.DateTimeFormat", "{dateStyle:'medium'}"), Is.EqualTo("Jan 3, 2027"));
            Assert.That(Format(utc, "Intl.RelativeTimeFormat", now: utc.AddDays(3)), Is.EqualTo("3 days ago"));
            Assert.That(Format(utc, "Intl.RelativeTimeFormat", now: utc.AddHours(-1)), Is.EqualTo("in 1 hour"));
            Assert.That(Format(1234.5m, "Intl.NumberFormat", "{style:'currency',currency:'USD'}"), Is.EqualTo("$1,234.50"));
            Assert.That(Format(1234.5, "Intl.NumberFormat", "{style:'currency',currency:'GBP'}"), Is.EqualTo("£1,234.50"));
            Assert.That(Format(0.25, "Intl.NumberFormat", "{style:'percent'}"), Is.EqualTo("25%"));
            Assert.That(Format(1), Is.Null, "uses the default format");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = hold;
        }
    }

    [Test]
    public void Filters_round_trip_through_column_settings()
    {
        var query = new SchemaQuery { Filters = new() { [">Cost"] = "5", ["Name"] = "A" }, OrderBy = "-Name,Cost", Skip = 25 };
        var settings = query.GetSettings("Cost", isEnum: false, Rules);
        Assert.That(settings.Filters.Single().Name, Is.EqualTo(">="));
        Assert.That(settings.SortOrder, Is.EqualTo(SortOrder.Ascending));
        Assert.That(SchemaQuery.Describe(">Cost", ["Name", "Cost"], Rules), Is.EqualTo(("Cost", ">=")));
        Assert.That(SchemaQuery.Describe("return", ["Name", "Cost"], Rules), Is.Null);

        settings.Filters.Clear();
        settings.SortOrder = SortOrder.Descending;
        var next = query.WithSettings("Cost", settings, Rules);
        Assert.That(next.Filters.Keys, Is.EqualTo(new[] { "Name" }));
        Assert.That(next.OrderBy, Is.EqualTo("-Name,-Cost"));
        Assert.That(next.Skip, Is.EqualTo(0));
    }

    [Test]
    public void Uses_the_APIs_that_were_chosen()
    {
        ApiSchema Api(string name, string operation) => ApiSchema.Parse($$"""{"request":"{{name}}","operation":"{{operation}}"}""");
        var schema = new AutoSchema { Create = Api("Other", "Create"), Delete = Api("Delete", "Delete") };
        schema.UseApis([Api("Query", "Query"), Api("Update", "Update"), Api("Patch", "Patch")]);
        Assert.That(schema.Query!.Request, Is.EqualTo("Query"));
        Assert.That(schema.Update!.Request, Is.EqualTo("Patch"));
        Assert.That(schema.Create, Is.Null);
        Assert.That(schema.Delete, Is.Null);
    }

    [Test]
    public void Shows_which_field_is_invalid()
    {
        var request = new SchemaRequest(new JsonObject { ["Id"] = "abc" }, []);
        var e = Assert.Throws<JsonException>(() => request.ToDto(typeof(Row)))!;
        Assert.That(SchemaForms.ToStatus(e).Errors.Single().FieldName, Is.EqualTo("Id"));
    }

    static readonly JsonObject Order = JsonNode.Parse("""
        {
          "type": "object", "required": ["Customer"],
          "$defs": { "Item": { "type": "object", "required": ["Name"], "properties": { "Name": { "type": "string", "minLength": 2 }, "Qty": { "type": "integer", "minimum": 1 }, "Parts": { "type": "array", "items": { "$ref": "#/$defs/Item" } } } } },
          "properties": {
            "Customer": { "type": "string" },
            "Items": { "type": "array", "items": { "$ref": "#/$defs/Item" } },
            "Pay": { "oneOf": [
              { "title": "Card", "properties": { "Type": { "const": "card" }, "Number": { "type": "string" } } },
              { "title": "Cash", "properties": { "Type": { "const": "cash" }, "Change": { "type": "number" } } } ] }
          }
        }
        """)!.AsObject();

    [Test]
    public void Validates_nested_values()
    {
        var value = JsonNode.Parse("""{"Items":[{"Name":"ab","Qty":1},{"Name":"a","Qty":0}]}""");
        var errors = JsonSchemas.Validate(Order, value, Order);
        Assert.That(errors.Select(x => $"{x.FieldName} {x.ErrorCode}"), Is.EqualTo(new[] { "Customer NotEmpty", "Items[1].Name MinLength", "Items[1].Qty Minimum" }));

        var status = new ResponseStatus { Errors = errors };
        var names = JsonSchemas.CountNames(Order, Order);
        Assert.That(JsonSchemas.FieldError(status, "Items[1].Qty", names), Is.Not.Null);
        Assert.That(JsonSchemas.FieldError(status, "Items[0].Qty", names), Is.Null);
    }

    [Test]
    public void Creates_blank_values_of_recursive_schemas_and_finds_variants()
    {
        var blank = JsonSchemas.BlankFor(Order, Order)!;
        Assert.That(blank["Items"]!.AsArray(), Is.Empty);
        Assert.That(blank["Pay"]!["Type"].ToText(), Is.EqualTo("card"));

        var variants = JsonSchemas.VariantsOf(Order["properties"]!["Pay"]!.AsObject())!;
        Assert.That(JsonSchemas.BestVariant(variants, JsonNode.Parse("""{"Type":"cash"}"""), Order), Is.EqualTo(1));
    }
}
