using Elsa.Common;
using Elsa.Common.Entities;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Activities.WorkflowDefinitionActivity;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Exceptions;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Handlers.Notifications;
using Elsa.Workflows.Management.Materializers;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Notifications;
using Elsa.Workflows.Management.Options;
using Elsa.Workflows.Models;
using Humanizer;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Management.Services;

/// <inheritdoc />
public class WorkflowDefinitionPublisher(
    IWorkflowDefinitionService workflowDefinitionService,
    IWorkflowDefinitionStore workflowDefinitionStore,
    IWorkflowValidator workflowValidator,
    IIdentityGenerator identityGenerator,
    IActivitySerializer activitySerializer,
    IMediator mediator,
    ISystemClock systemClock,
    IOptions<ManagementOptions> options)
    : IWorkflowDefinitionPublisher
{
    /// <inheritdoc />
    public async Task<PublishWorkflowDefinitionResult> CreateInitialAsync(WorkflowDefinition definition, bool publish, CancellationToken cancellationToken = default)
    {
        definition = Initialize(definition);
        definition.Version = 1;
        definition.IsLatest = true;
        definition.IsPublished = publish;
        var validationErrors = new List<WorkflowValidationError>();
        var affectedWorkflows = new AffectedWorkflows(new List<WorkflowDefinition>());

        if (publish)
        {
            validationErrors = await ValidateForPublicationAsync(definition, cancellationToken);
            if (options.Value.FailOnValidationErrors && validationErrors.Any(error => !error.IsWarning))
                return new(false, validationErrors, affectedWorkflows);

            await mediator.SendAsync(new WorkflowDefinitionPublishing(definition), cancellationToken);
        }
        else
        {
            await mediator.SendAsync(new WorkflowDefinitionDraftSaving(definition), cancellationToken);
        }

        if (!await workflowDefinitionStore.TryAddAsync(definition, cancellationToken))
            throw new WorkflowDefinitionAlreadyExistsException();

        if (publish)
        {
            await mediator.SendAsync(new WorkflowDefinitionPublished(definition, affectedWorkflows), cancellationToken);
        }
        else
        {
            await mediator.SendAsync(new WorkflowDefinitionDraftSaved(definition), cancellationToken);
            await mediator.SendAsync(new WorkflowDefinitionCreated(definition), cancellationToken);
        }

        return new(true, validationErrors, affectedWorkflows);
    }

    /// <inheritdoc />
    public async Task<PublishWorkflowDefinitionResult> PublishAsync(WorkflowDefinition definition,
        IReadOnlyCollection<WorkflowDefinition> expectedVersions, CancellationToken cancellationToken)
    {
        // Callers pass every version they can see, which includes the "*" versions that share the definition ID.
        // The store compares and retires only the publishing tenant's versions, so expect only those.
        var writerTenantId = GetWriterTenantId(definition);
        var ownVersions = expectedVersions.Where(version => TenantVisibility.CanReplace(version.TenantId, writerTenantId)).ToList();
        if (ownVersions.Count == 0 || string.IsNullOrWhiteSpace(definition.Id) || string.IsNullOrWhiteSpace(definition.DefinitionId) || definition.Version <= 0)
            throw new WorkflowDefinitionEditConflictException();

        var expected = ownVersions.ToDictionary(version => version.Id, version => activitySerializer.Serialize(version), StringComparer.Ordinal);
        var validationErrors = await ValidateForPublicationAsync(definition, cancellationToken);
        if (options.Value.FailOnValidationErrors && validationErrors.Any(error => !error.IsWarning))
            return new(false, validationErrors, new([]));

        await mediator.SendAsync(new WorkflowDefinitionPublishing(definition), cancellationToken);
        var proposed = definition.ShallowClone();
        proposed.IsPublished = true;
        proposed.IsLatest = true;

        if (!await workflowDefinitionStore.TryPublishAsync(proposed, MatchesExpected, cancellationToken))
            throw new WorkflowDefinitionEditConflictException();

        foreach (var previous in ownVersions.Where(version => version.IsPublished && version.Id != proposed.Id))
        {
            var retracted = previous.ShallowClone();
            retracted.IsPublished = false;
            retracted.IsLatest = false;
            await mediator.SendAsync(new WorkflowDefinitionVersionRetracted(retracted), cancellationToken);
        }

        definition.IsPublished = true;
        definition.IsLatest = true;
        definition.TenantId = proposed.TenantId;
        var affectedWorkflows = new AffectedWorkflows(new List<WorkflowDefinition>());
        await mediator.SendAsync(new WorkflowDefinitionPublished(definition, affectedWorkflows), cancellationToken);
        return new(true, validationErrors, affectedWorkflows);

        bool MatchesExpected(IReadOnlyCollection<WorkflowDefinition> versions) =>
            !options.Value.IsReadOnlyMode && versions.Count == expected.Count && versions.All(version =>
                !version.IsReadonly && !version.IsSystem && expected.TryGetValue(version.Id, out var value) &&
                string.Equals(value, activitySerializer.Serialize(version), StringComparison.Ordinal));
    }

    /// <inheritdoc />
    public WorkflowDefinition New(IActivity? root = null)
    {
        root ??= new Sequence();
        var id = identityGenerator.GenerateId();
        var definitionId = identityGenerator.GenerateId();
        const int version = 1;

        return new()
        {
            Id = id,
            DefinitionId = definitionId,
            Version = version,
            IsLatest = true,
            IsPublished = false,
            CreatedAt = systemClock.UtcNow,
            StringData = activitySerializer.Serialize(root),
            MaterializerName = JsonWorkflowMaterializer.MaterializerName
        };
    }

    public Task<WorkflowDefinition> NewAsync(IActivity? root = null, CancellationToken cancellationToken = default)
    {
        root ??= new Sequence();
        var id = identityGenerator.GenerateId();
        var definitionId = identityGenerator.GenerateId();
        const int version = 1;

        var workflowDefinition = new WorkflowDefinition
        {
            Id = id,
            DefinitionId = definitionId,
            Version = version,
            IsLatest = true,
            IsPublished = false,
            CreatedAt = systemClock.UtcNow,
            StringData = activitySerializer.Serialize(root),
            MaterializerName = JsonWorkflowMaterializer.MaterializerName
        };

        return Task.FromResult(workflowDefinition);
    }

    /// <inheritdoc />
    public async Task<PublishWorkflowDefinitionResult> PublishAsync(string definitionId, CancellationToken cancellationToken = default)
    {
        // A tenant view can show two latest versions: the tenant's own and the shared "*" one. Publish the tenant's own.
        var filter = WorkflowDefinitionHandle.ByDefinitionId(definitionId, VersionOptions.Latest).ToFilter();
        var latestVersions = (await workflowDefinitionStore.FindManyAsync(filter, cancellationToken)).ToList();
        var definition = latestVersions.FirstOrDefault(version => version.TenantId != Tenant.AgnosticTenantId) ?? latestVersions.FirstOrDefault();

        if (definition == null)
            return new(false, new List<WorkflowValidationError>
            {
                new("Workflow definition not found.")
            }, new([]));

        return await PublishAsync(definition, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PublishWorkflowDefinitionResult> PublishAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default)
    {
        var validationErrors = await ValidateForPublicationAsync(definition, cancellationToken);

        if (options.Value.FailOnValidationErrors && validationErrors.Any(error => !error.IsWarning))
            return new(false, validationErrors, new([]));

        await mediator.SendAsync(new WorkflowDefinitionPublishing(definition), cancellationToken);
        var definitionId = definition.DefinitionId;

        // Reset current latest and published definitions. The store's tenant view includes the "*"
        // versions that share the definition ID, so reset only the versions the publishing context
        // owns: a tenant's override must leave the shared "*" definition published for every other
        // tenant, and a publish of the "*" definition must leave tenant overrides alone.
        var publishedWorkflows = await workflowDefinitionStore.FindManyAsync(new()
        {
            DefinitionId = definitionId,
            VersionOptions = VersionOptions.LatestOrPublished
        }, cancellationToken);
        var writerTenantId = GetWriterTenantId(definition);

        foreach (var publishedAndOrLatestWorkflow in publishedWorkflows.Where(workflow =>
                     TenantVisibility.CanReplace(workflow.TenantId, writerTenantId)))
        {
            var isPublished = publishedAndOrLatestWorkflow.IsPublished;
            publishedAndOrLatestWorkflow.IsPublished = false;
            publishedAndOrLatestWorkflow.IsLatest = false;
            await workflowDefinitionStore.SaveAsync(publishedAndOrLatestWorkflow, cancellationToken);

            if (isPublished)
                await mediator.SendAsync(new WorkflowDefinitionVersionRetracted(publishedAndOrLatestWorkflow), cancellationToken);
        }

        // Save the newly published definition.
        definition.IsPublished = true;
        definition.IsLatest = true;
        definition = Initialize(definition);
        await workflowDefinitionStore.SaveAsync(definition, cancellationToken);

        var affectedWorkflows = new AffectedWorkflows(new List<WorkflowDefinition>());
        await mediator.SendAsync(new WorkflowDefinitionPublished(definition, affectedWorkflows), cancellationToken);
        return new(true, validationErrors, affectedWorkflows);
    }

    // Callers publish versions loaded or cloned from stored rows, so TenantId is set. A null TenantId means the default tenant.
    private static string GetWriterTenantId(WorkflowDefinition definition) => definition.TenantId ?? Tenant.DefaultTenantId;

    /// <inheritdoc />
    public async Task<WorkflowDefinition?> RetractAsync(string definitionId, CancellationToken cancellationToken = default)
    {
        var filter = WorkflowDefinitionHandle.ByDefinitionId(definitionId, VersionOptions.Published).ToFilter();
        var definition = await workflowDefinitionStore.FindAsync(filter, cancellationToken);

        if (definition == null)
            return null;

        return await RetractAsync(definition, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinition> RetractAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default)
    {
        if (!definition.IsPublished)
            throw new InvalidOperationException("Cannot retract an unpublished workflow definition.");

        var expected = definition.ShallowClone();
        var retracted = expected.ShallowClone();
        retracted.IsPublished = false;
        await mediator.SendAsync(new WorkflowDefinitionRetracting(retracted), cancellationToken);

        if (!await workflowDefinitionStore.TryRetractAsync(expected, cancellationToken))
            throw new WorkflowDefinitionEditConflictException();

        definition.IsPublished = false;
        await mediator.SendAsync(new WorkflowDefinitionRetracted(definition), cancellationToken);
        return definition;
    }

    public async Task<WorkflowDefinition> RevertVersionAsync(string definitionId, int version, CancellationToken cancellationToken = default)
    {
        var draft = await GetDraftAsync(definitionId, VersionOptions.SpecificVersion(version), cancellationToken);
        var lastVersion = await workflowDefinitionStore.FindLastVersionAsync(new()
        {
            DefinitionId = definitionId
        }, cancellationToken);
        var latestVersions = await workflowDefinitionStore.FindManyAsync(new()
        {
            DefinitionId = definitionId,
            VersionOptions = VersionOptions.Latest
        }, cancellationToken);

        var writerTenantId = GetWriterTenantId(draft!);
        foreach (var latestVersion in latestVersions.Where(candidate =>
                     TenantVisibility.CanReplace(candidate.TenantId, writerTenantId)))
        {
            var retired = latestVersion.ShallowClone();
            retired.IsLatest = false;
            await workflowDefinitionStore.SaveAsync(retired, cancellationToken);
        }

        draft!.Id = identityGenerator.GenerateId();
        draft.Version = (lastVersion?.Version ?? 0) + 1;
        draft.IsLatest = true;

        await workflowDefinitionStore.SaveAsync(draft, cancellationToken);
        return draft;
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinition?> GetDraftAsync(string definitionId, VersionOptions versionOptions, CancellationToken cancellationToken = default)
    {
        var filter = new WorkflowDefinitionFilter
        {
            DefinitionId = definitionId,
            VersionOptions = versionOptions
        };
        var order = new WorkflowDefinitionOrder<int>(x => x.Version, OrderDirection.Descending);
        var lastVersion = await workflowDefinitionStore.FindLastVersionAsync(new()
        {
            DefinitionId = definitionId
        }, cancellationToken);
        // A tenant view can show two latest versions: the tenant's own and the shared "*" one. Draft from the tenant's own.
        var candidates = (await workflowDefinitionStore.FindManyAsync(filter, order, cancellationToken)).ToList();
        var definition = candidates.FirstOrDefault(version => version.TenantId != Tenant.AgnosticTenantId) ?? candidates.FirstOrDefault() ?? lastVersion;

        if (definition == null!)
            return null;

        var draft = definition.ShallowClone();

        if (!definition.IsPublished)
            return draft;

        draft.Version = lastVersion?.Version + 1 ?? 1;
        draft.CreatedAt = systemClock.UtcNow;
        draft.Id = identityGenerator.GenerateId();
        draft.IsLatest = true;
        draft.IsPublished = false;

        return draft;
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinition> SaveDraftAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default)
    {
        var draft = definition;
        var definitionId = definition.DefinitionId;
        var filter = new WorkflowDefinitionFilter
        {
            DefinitionId = definitionId
        };
        var highestVersion = await workflowDefinitionStore.FindLastVersionAsync(filter, cancellationToken);
        var latestVersion = await workflowDefinitionStore.FindAsync(new()
        {
            DefinitionId = definitionId,
            VersionOptions = VersionOptions.Latest
        }, cancellationToken);

        if (latestVersion == null)
        {
            if (highestVersion != null)
                throw new WorkflowDefinitionEditConflictException();

            await CreateInitialAsync(draft, publish: false, cancellationToken);
            return draft;
        }

        if (options.Value.IsReadOnlyMode || latestVersion.IsReadonly || latestVersion.IsSystem)
            throw new WorkflowDefinitionEditConflictException();

        var expectedId = latestVersion.Id;
        var snapshot = activitySerializer.Serialize(latestVersion);
        WorkflowDefinition? existingDraft = null;
        if (!string.IsNullOrEmpty(draft.Id) && draft.Id != expectedId)
        {
            existingDraft = await workflowDefinitionStore.FindAsync(new()
            {
                Id = draft.Id,
                DefinitionId = definitionId
            }, cancellationToken);
        }

        if (existingDraft != null)
        {
            return await PromoteExistingDraftAsync(draft, existingDraft, latestVersion, snapshot, cancellationToken);
        }

        draft.Version = draft.Id == expectedId ? latestVersion.Version : (highestVersion?.Version ?? latestVersion.Version) + 1;
        draft.IsLatest = true;
        draft = Initialize(draft);
        await mediator.SendAsync(new WorkflowDefinitionDraftSaving(draft), cancellationToken);

        var result = await workflowDefinitionStore.TryUpdateLatestAsync(
            new WorkflowDefinitionFilter { Id = expectedId, DefinitionId = definitionId },
            current => !options.Value.IsReadOnlyMode && current.IsLatest && !current.IsReadonly && !current.IsSystem &&
                string.Equals(snapshot, activitySerializer.Serialize(current), StringComparison.Ordinal),
            _ => draft, cancellationToken);
        if (result.Outcome != WorkflowDefinitionUpdateOutcome.Updated)
            throw new WorkflowDefinitionEditConflictException();

        await mediator.SendAsync(new WorkflowDefinitionDraftSaved(draft), cancellationToken);
        return draft;
    }

    private async Task<WorkflowDefinition> PromoteExistingDraftAsync(WorkflowDefinition draft, WorkflowDefinition existingDraft,
        WorkflowDefinition latestVersion, string latestSnapshot, CancellationToken cancellationToken)
    {
        if (existingDraft.IsLatest || existingDraft.IsPublished || existingDraft.IsReadonly || existingDraft.IsSystem ||
            existingDraft.TenantId.NormalizeTenantId() != latestVersion.TenantId.NormalizeTenantId())
        {
            throw new WorkflowDefinitionEditConflictException();
        }

        var draftSnapshot = activitySerializer.Serialize(existingDraft);
        var expected = new Dictionary<string, string>
        {
            [existingDraft.Id] = draftSnapshot,
            [latestVersion.Id] = latestSnapshot
        };

        draft.Version = existingDraft.Version;
        draft.TenantId = existingDraft.TenantId;
        draft.IsLatest = true;
        draft.IsPublished = false;
        await mediator.SendAsync(new WorkflowDefinitionDraftSaving(draft), cancellationToken);

        if (!await workflowDefinitionStore.TryPromoteExistingDraftAsync(draft, MatchesExpected, cancellationToken))
        {
            throw new WorkflowDefinitionEditConflictException();
        }

        await mediator.SendAsync(new WorkflowDefinitionDraftSaved(draft), cancellationToken);
        return draft;

        bool MatchesExpected(IReadOnlyCollection<WorkflowDefinition> versions) =>
            !options.Value.IsReadOnlyMode && versions.Count == expected.Count && versions.All(version =>
                !version.IsReadonly && !version.IsSystem && expected.TryGetValue(version.Id, out var value) &&
                string.Equals(value, activitySerializer.Serialize(version), StringComparison.Ordinal));
    }

    private async Task<List<WorkflowValidationError>> ValidateForPublicationAsync(WorkflowDefinition definition, CancellationToken cancellationToken)
    {
        var graph = await workflowDefinitionService.MaterializeWorkflowAsync(definition, cancellationToken);
        var validationErrors = (await workflowValidator.ValidateAsync(graph.Workflow, cancellationToken)).ToList();
        await ApplyPublishedInputOutputCompatibilityAsync(definition, graph.Workflow, validationErrors, cancellationToken);
        return validationErrors;
    }

    // Workflows published before input/output name collisions were rejected must stay publishable (for example
    // during automatic dependency updates), and an added input must not take a property name that a published
    // output was exposed as. Both checks compare the materialized workflow with the published baseline.
    private async Task ApplyPublishedInputOutputCompatibilityAsync(
        WorkflowDefinition definition,
        Workflow workflow,
        List<WorkflowValidationError> validationErrors,
        CancellationToken cancellationToken)
    {
        if (workflow.Options.UsableAsActivity != true || string.IsNullOrWhiteSpace(definition.DefinitionId))
            return;

        var writerTenantId = GetWriterTenantId(definition);
        var publishedCandidates = (await workflowDefinitionStore.FindManyAsync(new WorkflowDefinitionFilter
        {
            DefinitionId = definition.DefinitionId,
            VersionOptions = VersionOptions.Published
        }, cancellationToken)).ToList();

        // A tenant view can show the tenant's own published version and a shared "*" one; the compatibility baseline
        // is the row this publisher owns, falling back to the shared one only when there is no owned row.
        var publishedDefinition = publishedCandidates.FirstOrDefault(x => TenantVisibility.CanReplace(x.TenantId, writerTenantId))
            ?? publishedCandidates.FirstOrDefault(x => x.TenantId == Tenant.AgnosticTenantId);

        if (publishedDefinition == null)
            return;

        AllowPreviouslyPublishedInputOutputNameCollisions(workflow, publishedDefinition, validationErrors);

        // A new declared collision already rejects the publish with its own message; avoid piling a second error on it.
        if (validationErrors.Any(error => !error.IsWarning && error.Code == ValidateWorkflow.InputOutputNameCollisionCode))
            return;

        RejectInputsThatTakePublishedOutputPropertyNames(workflow, publishedDefinition, validationErrors);
    }

    // Report a previously published input/output collision as a warning instead of an error so automatic updates
    // keep publishing already-published definitions. New collisions stay errors.
    private static void AllowPreviouslyPublishedInputOutputNameCollisions(
        Workflow workflow,
        WorkflowDefinition publishedDefinition,
        List<WorkflowValidationError> validationErrors)
    {
        var collisionErrorIndices = validationErrors
            .Select((error, index) => (error, index))
            .Where(x => !x.error.IsWarning && x.error.Code == ValidateWorkflow.InputOutputNameCollisionCode)
            .Select(x => x.index)
            .ToList();

        if (collisionErrorIndices.Count == 0)
            return;

        var currentCollisionNames = PropertyNameHelper.GetCollidingInputOutputNames(
            typeof(WorkflowDefinitionActivity),
            workflow.Inputs.Select(x => x.Name),
            workflow.Outputs.Select(x => x.Name));
        var publishedCollisionNames = PropertyNameHelper.GetCollidingInputOutputNames(
            typeof(WorkflowDefinitionActivity),
            publishedDefinition.Inputs.Select(x => x.Name),
            publishedDefinition.Outputs.Select(x => x.Name));

        if (currentCollisionNames.Any(name => !publishedCollisionNames.Contains(name)))
            return;

        foreach (var index in collisionErrorIndices)
            validationErrors[index] = validationErrors[index] with { IsWarning = true };
    }

    // A published output is exposed to consumers under its synthetic property name. When a new input or another
    // output takes that property name, the output has to move to a suffixed name and existing bindings would
    // silently point at the other property instead of the output. Reject the new version while the output exists.
    private static void RejectInputsThatTakePublishedOutputPropertyNames(
        Workflow workflow,
        WorkflowDefinition publishedDefinition,
        List<WorkflowValidationError> validationErrors)
    {
        var currentInputNames = workflow.Inputs.Select(x => x.Name).ToList();
        var currentOutputNames = workflow.Outputs.Select(x => x.Name).ToList();
        var publishedOutputNames = publishedDefinition.Outputs.Select(x => x.Name).ToList();
        var currentInputPropertyNames = currentInputNames
            .Select(x => PropertyNameHelper.GetSafePropertyName(typeof(WorkflowDefinitionActivity), x).Camelize())
            .ToList();
        var publishedSafeOutputNames = PropertyNameHelper.GetSafeOutputPropertyNames(
            typeof(WorkflowDefinitionActivity),
            publishedDefinition.Inputs.Select(x => x.Name).ToList(),
            publishedOutputNames);
        var currentSafeOutputNames = PropertyNameHelper.GetSafeOutputPropertyNames(
            typeof(WorkflowDefinitionActivity),
            currentInputNames,
            currentOutputNames);

        for (var index = 0; index < currentOutputNames.Count; index++)
        {
            var outputName = currentOutputNames[index];
            var publishedIndex = publishedOutputNames.IndexOf(outputName);
            if (publishedIndex < 0)
                continue;

            var publishedPropertyName = publishedSafeOutputNames[publishedIndex].Camelize();
            if (currentSafeOutputNames[index].Camelize() == publishedPropertyName)
                continue;

            var inputIndex = currentInputPropertyNames.IndexOf(publishedPropertyName);
            if (inputIndex >= 0)
            {
                var inputMessage = $"The input '{currentInputNames[inputIndex]}' uses the property name '{publishedSafeOutputNames[publishedIndex]}' that the published output '{outputName}' was exposed as. Rename the input so existing output bindings keep targeting that output.";
                validationErrors.Add(new(inputMessage) { Code = ValidateWorkflow.InputTakesPublishedOutputPropertyCode });
                continue;
            }

            // A later output can claim the escaped name of an earlier output the same way an input can, which
            // re-points stored consumer bindings to the new output.
            var otherOutputIndex = Enumerable.Range(0, currentOutputNames.Count)
                .FirstOrDefault(i => i != index && currentSafeOutputNames[i].Camelize() == publishedPropertyName, -1);
            if (otherOutputIndex < 0)
                continue;

            var outputMessage = $"The output '{currentOutputNames[otherOutputIndex]}' uses the property name '{publishedSafeOutputNames[publishedIndex]}' that the published output '{outputName}' was exposed as. Rename the output so existing output bindings keep targeting that output.";
            validationErrors.Add(new(outputMessage) { Code = ValidateWorkflow.OutputTakesPublishedOutputPropertyCode });
        }
    }

    private WorkflowDefinition Initialize(WorkflowDefinition definition)
    {
        if (definition.Id == null!)
            definition.Id = identityGenerator.GenerateId();

        if (definition.DefinitionId == null!)
            definition.DefinitionId = identityGenerator.GenerateId();

        if (definition.Version == 0)
            definition.Version = 1;

        return definition;
    }
}
