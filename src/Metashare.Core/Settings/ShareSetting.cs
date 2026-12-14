using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Metashare.Core.Settings;

/// <summary>
/// A typed share setting with a stable key, a default, and validation. Values are stored as JSON, so a change can be
/// recorded with its before and after values for the administration audit log.
/// </summary>
public abstract class ShareSetting
{
    protected ShareSetting(string key, string description)
    {
        Key = key;
        Description = description;
    }

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) },
    };

    /// <summary>A stable dotted key such as <c>registration.mode</c>. Never rename a key once released.</summary>
    public string Key { get; }

    public string Description { get; }

    /// <summary>The default as JSON, used when no value is stored.</summary>
    public abstract JsonNode? DefaultJson { get; }

    /// <summary>
    /// Reads a submitted JSON value strictly, without falling back to the default. Text is trimmed and empty text means
    /// no value. Returns an English error message, or null with the normalized JSON value.
    /// </summary>
    public abstract string? ParseSubmitted(JsonNode? node, out JsonNode? normalized);

    public override string ToString() => Key;
}

public sealed class ShareSetting<T> : ShareSetting
{
    private readonly Func<T, string?>? _validate;

    public ShareSetting(string key, T defaultValue, string description, Func<T, string?>? validate = null)
        : base(key, description)
    {
        Default = defaultValue;
        _validate = validate;
    }

    public T Default { get; }

    public override JsonNode? DefaultJson => ToJson(Default);

    /// <summary>Returns an English error message, or null when the value is acceptable.</summary>
    public string? Validate(T value) => _validate?.Invoke(value);

    public JsonNode? ToJson(T value) => JsonSerializer.SerializeToNode(value, JsonOptions);

    public override string? ParseSubmitted(JsonNode? node, out JsonNode? normalized)
    {
        normalized = null;
        T? value;
        try
        {
            value = node is null ? default : node.Deserialize<T>(JsonOptions);
        }
        catch (JsonException)
        {
            return "This value has the wrong type.";
        }
        if (value is string text)
        {
            text = text.Trim();
            value = text.Length == 0 ? default : (T)(object)text;
        }
        if (value is null && default(T) is not null)
        {
            return "Enter a value.";
        }
        if (value is null && typeof(T).IsArray)
        {
            return "Enter a list.";
        }
        if (Validate(value!) is { } error)
        {
            return error;
        }
        normalized = ToJson(value!);
        return null;
    }

    /// <summary>Reads a stored value. A missing or unreadable value falls back to the default.</summary>
    public T FromJson(JsonNode? node)
    {
        if (node is null)
        {
            return Default;
        }
        try
        {
            var value = node.Deserialize<T>(JsonOptions);
            return value is null && Default is not null ? Default : value!;
        }
        catch (JsonException)
        {
            return Default;
        }
    }
}

/// <summary>One changed setting with its previous and new JSON value.</summary>
public sealed record SettingChange(string Key, JsonNode? Before, JsonNode? After);
