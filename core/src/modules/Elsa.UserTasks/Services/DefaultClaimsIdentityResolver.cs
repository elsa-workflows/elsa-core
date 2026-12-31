using System.Security.Claims;
using Elsa;
using Elsa.UserTasks.Contracts;
using Elsa.UserTasks.Models;
using Elsa.UserTasks.Options;
using Elsa.UserTasks.Permissions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.UserTasks.Services;

public sealed class DefaultClaimsIdentityResolver : IUserTaskIdentityResolver
{
    private static int _roleNameDeprecationLogged;

    private readonly UserTasksOptions _options;
    private readonly ILogger<DefaultClaimsIdentityResolver>? _logger;

    public DefaultClaimsIdentityResolver(IOptions<UserTasksOptions> options)
        : this(options, null)
    {
    }

    [ActivatorUtilitiesConstructor]
    public DefaultClaimsIdentityResolver(IOptions<UserTasksOptions> options, ILogger<DefaultClaimsIdentityResolver>? logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public ValueTask<UserTaskActor?> ResolveAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        var subjectId = principal.FindFirstValue(_options.SubjectClaimType)
                        ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);

        if (string.IsNullOrWhiteSpace(subjectId))
        {
            return ValueTask.FromResult<UserTaskActor?>(null);
        }

        var tenantId = principal.FindFirstValue(_options.TenantClaimType) ?? _options.DefaultTenantId;
        var provider = principal.FindFirstValue(_options.ProviderClaimType) ?? _options.DefaultProvider;
        var subject = new ParticipantReference(tenantId, provider, UserTaskParticipantType.User, subjectId,
            principal.FindFirstValue(_options.DisplayNameClaimType) ?? principal.Identity?.Name);
        var groups = _options.GroupClaimTypes
            .SelectMany(type => principal.FindAll(type))
            .Select(x => x.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .Select(id => new ParticipantReference(tenantId, provider, UserTaskParticipantType.Group, id))
            .ToArray();
        // Ordinal, matching the permission model everywhere else: folding case here would collapse two
        // spellings into whichever arrived first, and the survivor might be the one that no longer matches.
        var permissions = _options.PermissionClaimTypes
            .SelectMany(type => principal.FindAll(type))
            .Select(x => x.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value) && !string.Equals(value, PermissionNames.None, StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        var actor = new UserTaskActor(subject, groups, subject.DisplayName) { Permissions = permissions };
        var hasSupervisePermission = actor.HasPermission(UserTasksResourcePermissions.UserTasks, UserTaskVerbs.Supervise);
        var matchedManagerRole = MatchConfiguredManagerRole(principal);

        if (matchedManagerRole is not null && !hasSupervisePermission)
        {
            WarnRoleNameMappingOnce(matchedManagerRole);
        }

        return ValueTask.FromResult<UserTaskActor?>(actor with
        {
            // Asked of the actor rather than of the raw strings, so a subtree or verb wildcard confers
            // manager standing here exactly as it does at every other check.
            IsManager = hasSupervisePermission || matchedManagerRole is not null
        });
    }

    private string? MatchConfiguredManagerRole(ClaimsPrincipal principal)
    {
        foreach (var role in _options.ManagerRoles)
        {
            if (!string.IsNullOrWhiteSpace(role) && principal.IsInRole(role))
            {
                return role;
            }
        }

        return null;
    }

    private void WarnRoleNameMappingOnce(string role)
    {
        if (_logger is null || Interlocked.Exchange(ref _roleNameDeprecationLogged, 1) != 0)
        {
            return;
        }

        _logger.LogWarning(
            "The {Role} role still grants user-task manager standing. Grant the user-tasks:supervise permission instead, or set UserTasksOptions.ManagerRoles to empty to opt out.",
            role);
    }
}
