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
