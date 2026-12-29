#if NET6_0_OR_GREATER

using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ServiceStack.SystemJson;

public class XsdTimeSpanJsonConverter : JsonConverter<TimeSpan>
{
    public override TimeSpan Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return Parse(reader.GetString());
    }

    /// <summary>
    /// Parse XSD durations and times, e.g. PT4H5M and 04:05 which is what HTML time inputs use
    /// </summary>
    internal static TimeSpan Parse(string value)
    {
        try
        {
            return string.IsNullOrEmpty(value) ? TimeSpan.Zero : Text.Common.DateTimeSerializer.ParseTimeSpan(value);
        }
        catch (Exception e) when (e is FormatException or OverflowException)
        {
            throw new JsonException($"'{value}' is not a valid time", e);
        }
    }

    public override void Write(Utf8JsonWriter writer, TimeSpan value, JsonSerializerOptions options)
    {
        var formatted = Text.Support.TimeSpanConverter.ToXsdDuration(value);
        writer.WriteStringValue(formatted);
    }
}

#endif