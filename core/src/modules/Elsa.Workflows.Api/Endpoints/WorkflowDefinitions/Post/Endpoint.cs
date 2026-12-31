using Elsa.Authorization;
using System.Text.Json;
using Elsa.Abstractions;
using Elsa.Common.Models;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Api.Constants;
using Elsa.Workflows.Api.Endpoints.WorkflowDefinitions;
using Elsa.Workflows.Api.Models;
using Elsa.Workflows.Api.Requirements;
using Elsa.Workflows.Api.Security;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Exceptions;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Mappers;
using Elsa.Workflows.Management.Materializers;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Models;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace Elsa.Workflows.Api.Endpoints.WorkflowDefinitions.Post;

[PublicAPI]
internal class Post(
    IApiSerializer serializer,
    IWorkflowDefinitionPublisher workflowDefinitionPublisher,
    IWorkflowDefinitionStore store,
    VariableDefinitionMapper variableDefinitionMapper,
    IWorkflowDefinitionLinker linker,
    IAuthorizationService authorizationService,
    WorkflowDefinitionScriptAuthorizationService scriptAuthorizationService)
    : ElsaEndpoint<SaveWorkflowDefinitionRequest, LinkedWorkflowDefinitionModel>
{
    public override void Configure()
    {
        Post("/workflow-definitions");
        RequirePermission(Elsa.Workflows.Api.Permissions.WorkflowPermissions.Definitions, CoreVerbs.Write);
    }

    public override async Task HandleAsync(SaveWorkflowDefinitionRequest request, CancellationToken cancellationToken)
    {
        var publish = request.Publish == true;
        if (publish && EndpointSecurityOptions.SecurityIsEnabled &&
            !HttpContext.GetPermissionEvaluator().HasPermission(User, Elsa.Workflows.Api.Permissions.WorkflowPermissions.Definitions, "publish"))
        {
            await Send.ForbiddenAsync(cancellationToken);
            return;
        }

        var model = request.Model;
        var definitionId = model.DefinitionId;
        await using var mutationLock = await WorkflowDefinitionMutationLock.AcquireAsync(HttpContext.RequestServices, cancellationToken);

        var draft = !string.IsNullOrWhiteSpace(definitionId)
            ? await workflowDefinitionPublisher.GetDraftAsync(definitionId, VersionOptions.Latest, cancellationToken)
            : null;

        var isNew = draft == null;

        // Create a new workflow in case no existing definition was found.
        if (isNew)
        {
            draft = await workflowDefinitionPublisher.NewAsync(cancellationToken: cancellationToken);

            if (!string.IsNullOrWhiteSpace(definitionId))
                draft.DefinitionId = definitionId;
        }

        var authorizationResult = await authorizationService.AuthorizeAsync(User, new NotReadOnlyResource(isNew ? null : draft), AuthorizationPolicies.NotReadOnlyPolicy);

        if (!authorizationResult.Succeeded)
        {
            await Send.ForbiddenAsync(cancellationToken);
            return;
        }

        WorkflowDefinition[] publishTargets = [];
        if (publish && !string.IsNullOrWhiteSpace(definitionId))
        {
            publishTargets = (await store.FindManyAsync(new WorkflowDefinitionFilter
            {
                DefinitionId = definitionId,
                VersionOptions = VersionOptions.LatestOrPublished
            }, cancellationToken)).Select(version => version.ShallowClone()).SelectPublishTargets();

            if (!await authorizationService.CanMutateAsync(User, publishTargets))
            {
                await Send.ForbiddenAsync(cancellationToken);
                return;
            }
        }

        var scriptAuthorizationResult = await scriptAuthorizationService.AuthorizeAsync(model, cancellationToken);
        if (!scriptAuthorizationResult.Succeeded)
        {
            await WorkflowDefinitionScriptAuthorizationFailure.SendAsync(scriptAuthorizationResult, message => AddError(message), Send.ErrorsAsync, cancellationToken);
            return;
        }

        // Update the draft with the received model.
        var root = model.Root ?? new Sequence();
        var serializerOptions = serializer.GetOptions();
        var stringData = JsonSerializer.Serialize(root, serializerOptions);
        var variables = variableDefinitionMapper.Map(model.Variables).ToList();
        var inputs = model.Inputs ?? new List<InputDefinition>();
        var outputs = model.Outputs ?? new List<OutputDefinition>();
        var outcomes = model.Outcomes ?? new List<string>();

        draft!.StringData = stringData;
        draft.OriginalSource = null; // The posted model replaces any file-imported snapshot.
        draft.MaterializerName = JsonWorkflowMaterializer.MaterializerName;
        draft.Name = model.Name?.Trim();
        draft.ToolVersion = model.ToolVersion;
        draft.Description = model.Description?.Trim();
        draft.CustomProperties = model.CustomProperties ?? new Dictionary<string, object>();
        draft.Variables = variables;
        draft.Inputs = inputs;
        draft.Outputs = outputs;
        draft.Outcomes = outcomes;
        draft.Options = model.Options ?? new WorkflowOptions();

        PublishWorkflowDefinitionResult? result = null;

        try
        {
            if (isNew)
                result = await workflowDefinitionPublisher.CreateInitialAsync(draft, publish, cancellationToken);
            else if (publish)
                result = await workflowDefinitionPublisher.PublishAsync(draft, publishTargets, cancellationToken);
            else
                await workflowDefinitionPublisher.SaveDraftAsync(draft, cancellationToken);
        }
        catch (InvalidOperationException ex) when (ex is WorkflowDefinitionAlreadyExistsException or WorkflowDefinitionEditConflictException)
        {
            AddError("The workflow definition changed or is protected.");
            await Send.ErrorsAsync(StatusCodes.Status409Conflict, cancellationToken);
            return;
        }

        if (result is { Succeeded: false })
        {
            await WorkflowPublicationValidationFailure.SendAsync(HttpContext.Response, result.ValidationErrors, cancellationToken);
            return;
        }

        var mappedDefinition = await linker.MapAsync(draft, cancellationToken);
        var affectedWorkflows = result?.AffectedWorkflows?.WorkflowDefinitions ?? [];
        var validationErrors = result?.ValidationErrors.Where(error => !error.IsWarning).Select(error => error.Message).ToList() ?? [];
        var response = new Response(mappedDefinition, false, affectedWorkflows.Count, validationErrors)
        {
            ValidationWarnings = result?.ValidationErrors.Where(error => error.IsWarning).Select(error => error.Message).ToList() ?? []
        };
        await HttpContext.Response.WriteAsJsonAsync(response, serializerOptions, cancellationToken);
    }

}
