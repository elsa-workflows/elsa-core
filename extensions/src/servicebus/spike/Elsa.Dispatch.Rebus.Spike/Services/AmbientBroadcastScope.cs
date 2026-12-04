namespace Elsa.Dispatch.Rebus.Spike.Services;

/// <summary>
/// Prevents a consumed definition event from being republished (re-entrance).
/// </summary>
public static class AmbientBroadcastScope
{
    private static readonly AsyncLocal<bool> Consuming = new();

    public static bool IsConsuming
    {
        get => Consuming.Value;
        set => Consuming.Value = value;
    }
}
