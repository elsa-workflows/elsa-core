using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Activities.WorkflowDefinitionActivity;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Exceptions;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Materializers;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Models;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Management.Services;

internal record UpdatedWorkflowDefinition(WorkflowDefinition Definition, WorkflowGraph NewGraph);

public class WorkflowReferenceUpdater(
    IWorkflowDefinitionPublisher publisher,
    IWorkflowDefinitionService workflowDefinitionService,
    IWorkflowDefinitionStore workflowDefinitionStore,
    IWorkflowReferenceGraphBuilder workflowReferenceGraphBuilder,
    WorkflowDefinitionActivityDescriptorFactory workflowDefinitionActivityDescriptorFactory,
    IActivityRegistry activityRegistry,
    IApiSerializer serializer,
    ILogger<WorkflowReferenceUpdater> logger)
    : IWorkflowReferenceUpdater
{
    private bool _isUpdating;

    public async Task<UpdateWorkflowReferencesResult> UpdateWorkflowReferencesAsync(
        WorkflowDefinition referencedDefinition,
        CancellationToken cancellationToken = default)
    {
        if (_isUpdating ||
            referencedDefinition.Options is not { UsableAsActivity: true, AutoUpdateConsumingWorkflows: true })
            return new([]);

        var referenceGraph = await workflowReferenceGraphBuilder.BuildGraphAsync(referencedDefinition.DefinitionId, cancellationToken);
        
        // Get all consumer (source) and referenced (target) IDs from the edges
        var referencingIds = referenceGraph.Edges.Select(e => e.Source).Distinct().ToList();
        var referencedIds = referenceGraph.Edges.Select(e => e.Target).Distinct().ToList();

        if (referencingIds.Count == 0)
            return new([]);

        var referencingWorkflowGraphs = (await workflowDefinitionService.FindWorkflowGraphsAsync(new()
            {
                DefinitionIds = referencingIds,
                VersionOptions = VersionOptions.Latest,
                IsReadonly = false,
                IsSystem = false
            }, cancellationToken))
            .ToDictionary(g => g.Workflow.Identity.DefinitionId);

        var referencedWorkflowDefinitionList = (await workflowDefinitionStore.FindManyAsync(new()
        {
            DefinitionIds = referencedIds,
            VersionOptions = VersionOptions.Published,
            IsReadonly = false
        }, cancellationToken)).ToList();

        var referencedWorkflowDefinitionsPublished = referencedWorkflowDefinitionList
            .GroupBy(x => x.DefinitionId)
            .Select(group =>
            {
                var publishedVersion = group.FirstOrDefault(x => x.IsPublished);
                return publishedVersion ?? group.First();
            })
            .ToDictionary(d => d.DefinitionId);

        var initialPublicationState = new Dictionary<string, bool>();

        foreach (var workflowGraph in referencingWorkflowGraphs)
            initialPublicationState[workflowGraph.Key] = workflowGraph.Value.Workflow.Publication.IsPublished;

        // Add the initially referenced definition
        referencedWorkflowDefinitionsPublished[referencedDefinition.DefinitionId] = referencedDefinition;

        // Use the OutboundEdges lookup from the graph (Source → what it depends on)
        var dependencyMap = referenceGraph.OutboundEdges;

        // Perform topological sort to ensure dependent workflows are processed in the right order
        var sortedWorkflowIds = referencingIds
            .TSort(id => dependencyMap[id], true)
            // Only process workflows that exist in our referencing workflows dictionary
            .Where(id => referencingWorkflowGraphs.ContainsKey(id))
            .ToList();

        var updatedWorkflows = new Dictionary<string, UpdatedWorkflowDefinition>();

        // Create a cache for drafts that we've already created during this operation
        var draftCache = new Dictionary<string, WorkflowDefinition>();

        foreach (var id in sortedWorkflowIds)
        {
            if (!referencingWorkflowGraphs.TryGetValue(id, out var graph) || !dependencyMap[id].Any())
                continue;

            foreach (var refId in dependencyMap[id])
            {
                var target = referencedWorkflowDefinitionsPublished.GetValueOrDefault(refId);
                if (target == null) continue;

                var updated = await UpdateWorkflowAsync(graph, target, draftCache, initialPublicationState, cancellationToken);
                if (updated == null) continue;

                graph = updated.NewGraph;
                updatedWorkflows[updated.Definition.DefinitionId] = updated;
                referencedWorkflowDefinitionsPublished[id] = updated.Definition;
                draftCache[id] = updated.Definition;
                referencingWorkflowGraphs[id] = updated.NewGraph;
            }
        }

        var saved = new List<WorkflowDefinition>();
        _isUpdating = true;
        try
        {
            foreach (var updatedWorkflow in updatedWorkflows.Values)
            {
                var definition = updatedWorkflow.Definition;
                var requiresPublication = initialPublicationState.GetValueOrDefault(definition.DefinitionId);
                var targets = (await workflowDefinitionStore.FindManyAsync(new WorkflowDefinitionFilter
                {
                    DefinitionId = definition.DefinitionId,
                    VersionOptions = requiresPublication ? VersionOptions.LatestOrPublished : VersionOptions.Latest
                }, cancellationToken)).Select(version => version.ShallowClone()).ToArray();

                if (targets.Any(target => target.IsReadonly || target.IsSystem))
                    continue;

                try
                {
                    if (requiresPublication)
                    {
                        var result = await publisher.PublishAsync(definition, targets, cancellationToken);
                        if (!result.Succeeded)
                        {
                            logger.LogWarning(
                                "Skipping automatic update for workflow definition {ConsumerDefinitionId}: publishing the updated definition failed validation: {ValidationErrors}",
                                definition.DefinitionId,
                                string.Join(" ", result.ValidationErrors.Select(error => error.Message)));
                            continue;
                        }
                    }
                    else
                    {
                        await publisher.SaveDraftAsync(definition, cancellationToken);
                    }
                }
                catch (WorkflowDefinitionEditConflictException)
                {
                    continue;
                }

                saved.Add(definition);
            }
        }
        finally
        {
            _isUpdating = false;
        }

        return new(saved);
    }


    private async Task<UpdatedWorkflowDefinition?> UpdateWorkflowAsync(
        WorkflowGraph graph,
        WorkflowDefinition target,
        Dictionary<string, WorkflowDefinition> draftCache,
        Dictionary<string, bool> initialPublicationState,
        CancellationToken cancellationToken)
    {
        var willTargetBePublished = initialPublicationState.GetValueOrDefault(target.DefinitionId, target.IsPublished);
        if (!willTargetBePublished)
            return null;

        var id = graph.Workflow.Identity.DefinitionId;
        var latest = await workflowDefinitionStore.FindAsync(new WorkflowDefinitionFilter
        {
            DefinitionId = id,
            VersionOptions = VersionOptions.Latest
        }, cancellationToken);

        if (latest == null || latest.IsReadonly || latest.IsSystem)
            return null;

        // Publishing the updated consumer also unpublishes its currently published version.
        if (initialPublicationState.GetValueOrDefault(id))
        {
            var published = await workflowDefinitionStore.FindAsync(new WorkflowDefinitionFilter
            {
                DefinitionId = id,
                VersionOptions = VersionOptions.Published
            }, cancellationToken);
            if (published is { IsReadonly: true } or { IsSystem: true })
                return null;
        }

        // Decide skip before creating a draft. GetOrCreateDraftAsync clones published
        // consumers and registers that unsaved version as latest in the activity registry.
        if (latest.MaterializerName != JsonWorkflowMaterializer.MaterializerName)
        {
            var outdatedOnLatest = FindActivities(graph.Root, target.DefinitionId)
                .Any(a => a.WorkflowDefinitionVersionId != target.Id);

            if (outdatedOnLatest)
            {
                logger.LogWarning(
                    "Skipping reference update for workflow definition {ConsumerDefinitionId}: it is authored in a non-JSON source format and must be updated manually to reference {ReferencedDefinitionId} version {ReferencedVersion}.",
                    latest.DefinitionId,
                    target.DefinitionId,
                    target.Version);
            }

            return null;
        }

        var draft = await GetOrCreateDraftAsync(id, draftCache, cancellationToken);
        if (draft == null) return null;

        var newGraph = await workflowDefinitionService.MaterializeWorkflowAsync(draft, cancellationToken);
        var outdated = FindActivities(newGraph.Root, target.DefinitionId)
            .Where(a => a.WorkflowDefinitionVersionId != target.Id)
            .ToList();

        if (!outdated.Any()) return null;

        foreach (var act in outdated)
        {
            act.WorkflowDefinitionVersionId = target.Id;
            act.Version = target.Version;
            act.LatestAvailablePublishedVersionId = target.Id;
            act.LatestAvailablePublishedVersion = target.Version;
        }

        if (newGraph.Root.Activity is Workflow wf)
        {
            draft = draft.ShallowClone();
            draft.StringData = serializer.Serialize(wf.Root);
            draft.OriginalSource = null;
        }

        return new(draft, newGraph);
    }

    private async Task<WorkflowDefinition?> GetOrCreateDraftAsync(
        string definitionId,
        Dictionary<string, WorkflowDefinition> draftCache,
        CancellationToken cancellationToken)
    {
        // Check if we already have a draft for this workflow
        if (draftCache.TryGetValue(definitionId, out var cachedDraft))
            return cachedDraft;

        // Create or get a draft for this workflow
        var draft = await publisher.GetDraftAsync(definitionId, VersionOptions.Latest, cancellationToken);
        if (draft == null || draft.IsReadonly || draft.IsSystem)
            return null;

        // Store the draft in the cache for potential future use
        draftCache[definitionId] = draft;

        // Get the current published version of the workflow definition.
        var publishedVersion = await workflowDefinitionStore.FindAsync(
            WorkflowDefinitionHandle.ByDefinitionId(definitionId, VersionOptions.Published).ToFilter(),
            cancellationToken);

        // Update the activity registry to be able to materialize the workflow.
        var activityDescriptor = workflowDefinitionActivityDescriptorFactory.CreateDescriptor(draft, publishedVersion);
        activityRegistry.Add(typeof(WorkflowDefinitionActivityProvider), activityDescriptor);

        return draft;
    }

    private static IEnumerable<WorkflowDefinitionActivity> FindActivities(ActivityNode node, string definitionId)
    {
        // Do not drill into activities that are WorkflowDefinitionActivity
        if (node.Activity is WorkflowDefinitionActivity)
            yield break;

        foreach (var child in node.Children)
        {
            if (child.Activity is WorkflowDefinitionActivity activity && activity.WorkflowDefinitionId == definitionId)
                yield return activity;
            foreach (var grandChildActivity in FindActivities(child, definitionId))
                yield return grandChildActivity;
        }
    }
}
