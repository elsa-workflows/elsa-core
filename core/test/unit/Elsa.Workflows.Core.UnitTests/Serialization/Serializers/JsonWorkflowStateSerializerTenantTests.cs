using Elsa.Extensions;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using IWorkflowStateSerializer = Elsa.Workflows.IWorkflowStateSerializer;

namespace Elsa.Workflows.Core.UnitTests.Serialization.Serializers;

public class JsonWorkflowStateSerializerTenantTests
{
    private readonly IWorkflowStateSerializer _serializer;

    public JsonWorkflowStateSerializerTenantTests()
    {
        var services = new ServiceCollection();
        services.AddElsa();
        _serializer = services.BuildServiceProvider().GetRequiredService<IWorkflowStateSerializer>();
    }

    private static WorkflowState CreateState() => new()
    {
        Id = "instance-1",
        DefinitionId = "definition",
        DefinitionVersionId = "definition-version",
        DefinitionVersion = 1
    };

    [Fact]
    public void SerializingAStateWithoutTenantOmitsTheTenant()
    {
        var json = _serializer.Serialize(CreateState());

        Assert.DoesNotContain("tenantId", json);
    }

    [Fact]
    public void LegacyJsonWithoutTenantRoundTripsByteIdentical()
    {
        // States persisted before WorkflowState.TenantId existed carry no tenantId property; re-serializing
        // them must stay byte-identical so admission fingerprints recorded over the original JSON hold.
        var legacyJson = _serializer.Serialize(CreateState());

        var deserialized = _serializer.Deserialize(legacyJson);
        var reserialized = _serializer.Serialize(deserialized);

        Assert.Equal(legacyJson, reserialized);
    }

    [Fact]
    public void ConcreteTenantRoundTrips()
    {
        var state = CreateState();
        state.TenantId = "tenant-a";

        var json = _serializer.Serialize(state);
        var deserialized = _serializer.Deserialize(json);

        Assert.Contains("\"tenantId\":\"tenant-a\"", json);
        Assert.Equal("tenant-a", deserialized.TenantId);
    }
}
