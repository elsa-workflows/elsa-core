# User-task manager role names are deprecated

**Deprecation.** User-task manager standing still follows from the `user-tasks:manager` role name so existing setups keep working. Grant the `user-tasks:supervise` permission instead. Role-name mapping is configurable and will default to off in a future release.

## What changed

`DefaultClaimsIdentityResolver` sets `IsManager` from:

- the `user-tasks:supervise` permission (including a covering wildcard such as `user-tasks:*`), or
- membership of a role listed in `UserTasksOptions.ManagerRoles`.

`ManagerRoles` defaults to `["user-tasks:manager"]`. When a principal is a manager only because of a configured role name, the resolver logs a one-time warning that names the role and points at `user-tasks:supervise`.

## What to do

1. Grant `user-tasks:supervise` to every actor that should supervise user tasks.
2. Set `ManagerRoles` to empty to stop treating role names as manager standing.

Module hosts:

```csharp
elsa.UseUserTasks(feature =>
{
    feature.ConfigureOptions = options => options.ManagerRoles = [];
});
```

Shell hosts set `Elsa.UserTasks.ShellFeatures.UserTasksFeature.ManagerRoles` to empty. In `appsettings.json`:

```json
{
  "CShells": {
    "Shells": [
      {
        "Name": "Default",
        "Features": {
          "UserTasks": {
            "ManagerRoles": []
          }
        }
      }
    ]
  }
}
```

Leaving the shell property unset (`null`) leaves `UserTasksOptions.ManagerRoles` as configured, which defaults to `["user-tasks:manager"]`.

A host that still needs a role-name mapping, for example an external identity provider that emits the name as a **role** claim (`ClaimsPrincipal.IsInRole`), can put that name in `ManagerRoles` until those principals hold the permission. A group claim is not enough: `IsInRole` only matches role claims.
