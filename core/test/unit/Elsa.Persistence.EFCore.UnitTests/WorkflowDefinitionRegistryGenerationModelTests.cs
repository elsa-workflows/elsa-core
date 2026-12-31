using Elsa.Persistence.EFCore.Extensions;
using Elsa.Persistence.EFCore.Modules.Management;
using Elsa.Workflows.Management.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Elsa.Persistence.EFCore.UnitTests;

public class WorkflowDefinitionRegistryGenerationModelTests
{
    [Theory]
    [InlineData(null, "WorkflowDefinitionRegistryGenerations")]
    [InlineData("workflow_definition_registry_generations", "workflow_definition_registry_generations")]
    public void RegistryGenerationTable_RespectsNamingConventions(string? conventionName, string expectedTableName)
    {
        var options = new ElsaDbContextOptions();

        if (conventionName is not null)
        {
            options.ConfigureModel<ManagementElsaDbContext>(modelBuilder =>
            {
                var entityType = (IConventionEntityType)modelBuilder.Entity<WorkflowDefinitionRegistryGeneration>().Metadata;
                entityType.Builder.ToTable(conventionName);
            });
        }

        using var dbContext = ManagementModelDiffer.Create(builder => builder
            .UseNpgsql("Host=unused")
            .UseElsaDbContextOptions(options));

        var registryGeneration = dbContext.Model.FindEntityType(typeof(WorkflowDefinitionRegistryGeneration));

        Assert.NotNull(registryGeneration);
        Assert.Equal(expectedTableName, registryGeneration.GetTableName());
    }
}
