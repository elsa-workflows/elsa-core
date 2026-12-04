namespace Elsa.Dispatch.Spike.Tests.Infrastructure;

public sealed record WorkRecord(string NodeId, string Kind, string WorkId, string TenantId, DateTimeOffset At);
