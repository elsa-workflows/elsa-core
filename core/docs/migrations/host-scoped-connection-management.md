# Host-scoped identity provider connection management

On a host with tenancy enabled, creating, updating, changing lifecycle, binding secrets, testing, or previewing a host-scoped identity provider connection now requires host administrator standing, or a tenant listed in `ExternalAuthentication:HostAdministratorTenantIds`.

Single-tenant hosts (tenancy off, or Elsa.Tenants not installed) are unchanged: connection permissions alone decide.

## What to configure

Operators who administer connections from a named tenant, including the default tenant, list that tenant ID:

```json
{
  "ExternalAuthentication": {
    "HostAdministratorTenantIds": [ "" ]
  }
}
```

`[""]` is the default tenant. A caller bound to any other tenant is still refused. The collection is empty by default.

The admin API key already holds host administrator standing and does not need this option.
