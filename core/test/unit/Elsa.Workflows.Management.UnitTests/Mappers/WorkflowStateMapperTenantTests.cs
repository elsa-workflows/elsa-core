using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Mappers;
using Elsa.Workflows.State;

namespace Elsa.Workflows.Management.UnitTests.Mappers;

public class WorkflowStateMapperTenantTests
{
    private readonly WorkflowStateMapper _mapper = new();

    private static WorkflowState CreateState() => new()
    {
        Id = "instance-1",
        DefinitionId = "definition",
        DefinitionVersionId = "definition-version",
        DefinitionVersion = 1
    };

    private static WorkflowInstance CreateInstance(string? tenantId = null) => new()
    {
        Id = "instance-1",
        TenantId = tenantId,
        DefinitionId = "definition",
        DefinitionVersionId = "definition-version",
        Version = 1,
        WorkflowState = CreateState()
    };

    [Fact]
    public void MappingAStateWithTenantCarriesItOntoTheInstance()
    {
        var state = CreateState();
        state.TenantId = "tenant-a";

        var instance = _mapper.Map(state);

        Assert.NotNull(instance);
        Assert.Equal("tenant-a", instance!.TenantId);
    }

    [Fact]
    public void MappingAStateWithoutTenantKeepsAmbientStampingRoom()
    {
        // A null state tenant must not overwrite whatever the stores stamp from the ambient tenant.
        var instance = _mapper.Map(CreateState());

        Assert.NotNull(instance);
        Assert.Null(instance!.TenantId);
    }

    [Fact]
    public void MappingAnInstanceCarriesTheRowTenantOntoTheState()
    {
        var instance = CreateInstance("tenant-a");
        instance.WorkflowState.TenantId = null;

        var state = _mapper.Map(instance);

        Assert.NotNull(state);
        Assert.Equal("tenant-a", state!.TenantId);
    }

    [Fact]
    public void MappingAnInstanceWithNoRowTenantClearsTheStateTenant()
    {
        // The row is the owner of record: a null row tenant wins over a state tenant.
        var instance = CreateInstance();
        instance.WorkflowState.TenantId = "tenant-b";

        var state = _mapper.Map(instance);

        Assert.NotNull(state);
        Assert.Null(state!.TenantId);
    }
}
