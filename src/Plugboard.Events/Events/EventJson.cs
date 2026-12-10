using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plugboard.Events;

[EditorBrowsable(EditorBrowsableState.Never)]
internal static class EventJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };
}
