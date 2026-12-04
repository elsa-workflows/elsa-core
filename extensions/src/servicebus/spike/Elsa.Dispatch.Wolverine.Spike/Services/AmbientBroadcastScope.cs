namespace Elsa.Dispatch.Wolverine.Spike.Services;

public static class AmbientBroadcastScope
{
    private static readonly AsyncLocal<bool> Consuming = new();

    public static bool IsConsuming
    {
        get => Consuming.Value;
        set => Consuming.Value = value;
    }
}
