using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Services;
using Elsa.Workflows.Models;
using Elsa.Workflows.State;
using NSubstitute;

namespace Elsa.Workflows.Management.UnitTests.Services;

public class WorkflowInstanceFactoryTenantTests
{
    private static readonly DateTimeOffset Now = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static WorkflowInstanceFactory CreateFactory(ITenantAccessor? tenantAccessor = null)
    {
        var identityGenerator = Substitute.For<IIdentityGenerator>();
        identityGenerator.GenerateId().Returns("instance-1");
        var systemClock = Substitute.For<ISystemClock>();
        systemClock.UtcNow.Returns(Now);
        return new(identityGenerator, systemClock, tenantAccessor);
    }

    private static Workflow CreateWorkflow() => new()
    {
        Identity = new("definition-1", 1, "definition-version-1")
    };

    [Fact]
    public void CreateWorkflowState_WithAmbientTenant_StampsTheTenant()
    {
        var tenantAccessor = new DefaultTenantAccessor();
        var factory = CreateFactory(tenantAccessor);

        WorkflowState state;
        using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a" }))
            state = factory.CreateWorkflowState(CreateWorkflow());

        Assert.Equal("tenant-a", state.TenantId);
    }

    [Fact]
    public void CreateWorkflowState_WithDefaultTenant_LeavesTheTenantNull()
    {
        // The default tenant is "" and is omitted, keeping its JSON byte-identical to pre-tenant states.
        var factory = CreateFactory(new DefaultTenantAccessor());

        var state = factory.CreateWorkflowState(CreateWorkflow());

        Assert.Null(state.TenantId);
    }

    [Fact]
    public void CreateWorkflowState_WithNoTenantAccessor_LeavesTheTenantNull()
    {
        var factory = CreateFactory();

        var state = factory.CreateWorkflowState(CreateWorkflow());

        Assert.Null(state.TenantId);
    }

    [Fact]
    public void CreateWorkflowInstance_WithAmbientTenant_CarriesTheStampedState()
    {
        var tenantAccessor = new DefaultTenantAccessor();
        var factory = CreateFactory(tenantAccessor);

        WorkflowInstance? instance;
        using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a" }))
            instance = factory.CreateWorkflowInstance(CreateWorkflow());

        Assert.Equal("tenant-a", instance!.WorkflowState.TenantId);
    }

    [Fact]
    public void CreateWorkflowInstance_WithAmbientTenant_StampsTheRowTenant()
    {
        // The persisted row must carry the same owner tenant as its state: TenantId is a concurrency
        // token, so a later state save against a row stamped with the entity default conflicts.
        var tenantAccessor = new DefaultTenantAccessor();
        var factory = CreateFactory(tenantAccessor);

        WorkflowInstance? instance;
        using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a" }))
            instance = factory.CreateWorkflowInstance(CreateWorkflow());

        Assert.Equal("tenant-a", instance!.TenantId);
    }

    [Fact]
    public void CreateWorkflowInstance_WithDefaultTenant_KeepsTheRowAndStateAgreed()
    {
        var tenantAccessor = new DefaultTenantAccessor();
        var factory = CreateFactory(tenantAccessor);

        var instance = factory.CreateWorkflowInstance(CreateWorkflow());

        Assert.Equal(instance.WorkflowState.TenantId, instance.TenantId);
    }
}
