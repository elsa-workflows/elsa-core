using System.Text.Json;
using Elsa.Scheduling.Bookmarks;

namespace Elsa.Scheduling.UnitTests.Bookmarks;

public class TimerTriggerPayloadTests
{
    [Fact(DisplayName = "A timer trigger payload is stored with the property names the trigger indexer relies on")]
    public void Serialize_UsesStartAtAndIntervalPropertyNames()
    {
        var payload = new TimerTriggerPayload(DateTimeOffset.UnixEpoch, TimeSpan.FromHours(1));

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        // The trigger indexer compares the copies of a timer by their payload without "startAt", the start time that is set anew each time
        // the trigger is derived. Renaming the property makes every repair replace healthy timers; rename it there too.
        using var document = JsonDocument.Parse(json);
        Assert.Equal(new[] { "startAt", "interval" }, document.RootElement.EnumerateObject().Select(x => x.Name).ToArray());
    }
}
