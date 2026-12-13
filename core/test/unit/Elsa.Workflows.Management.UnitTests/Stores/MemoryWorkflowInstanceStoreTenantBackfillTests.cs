using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Stores;
using Elsa.Workflows.State;

namespace Elsa.Workflows.Management.UnitTests.Stores;

public class MemoryWorkflowInstanceStoreTenantBackfillTests
{
    private static WorkflowInstance CreateInstance(string tenantId) => new()
    {
        Id = "instance-1",
        TenantId = tenantId,
        DefinitionId = "def-1",
        DefinitionVersionId = "ver-1",
        Version = 1,
        WorkflowState = new WorkflowState
        {
            Id = "instance-1",
            DefinitionId = "def-1",
            DefinitionVersionId = "ver-1",
            DefinitionVersion = 1
        }
    };

    [Fact]
    public async Task FindAsync_BackfillsTheStateFromAConcreteRowTenant()
    {
        // States persisted before WorkflowState.TenantId existed deserialize without one; the row is the owner of record.
        var tenantAccessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowInstanceStore(new MemoryStore<WorkflowInstance>(), tenantAccessor);
        using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a" }))
        {
            await store.AddAsync(CreateInstance("tenant-a"));

            var instance = await store.FindAsync(new WorkflowInstanceFilter { Id = "instance-1" });

            Assert.NotNull(instance);
            Assert.Equal("tenant-a", instance!.WorkflowState.TenantId);
        }
    }

    [Fact]
    public async Task FindAsync_DoesNotBackfillTheStateFromTheDefaultRowTenant()
    {
        // The default tenant ("") adds nothing; injecting it would change the serialized state and break
        // admission fingerprints recorded at creation.
        var store = new MemoryWorkflowInstanceStore(new MemoryStore<WorkflowInstance>());

        await store.AddAsync(CreateInstance(""));

        var instance = await store.FindAsync(new WorkflowInstanceFilter { Id = "instance-1" });

        Assert.NotNull(instance);
        Assert.Null(instance!.WorkflowState.TenantId);
    }

    [Fact]
    public async Task FindAsync_PreservesTheTenantAlreadyCarriedByTheState()
    {
        var tenantAccessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowInstanceStore(new MemoryStore<WorkflowInstance>(), tenantAccessor);
        using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a" }))
        {
            var instance = CreateInstance("tenant-a");
            instance.WorkflowState.TenantId = "tenant-b";
            await store.AddAsync(instance);

            var loaded = await store.FindAsync(new WorkflowInstanceFilter { Id = "instance-1" });

            Assert.NotNull(loaded);
            Assert.Equal("tenant-b", loaded!.WorkflowState.TenantId);
        }
    }
}
