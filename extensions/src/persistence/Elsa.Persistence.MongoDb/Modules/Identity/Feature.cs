using Elsa.Features.Attributes;
using Elsa.Features.Services;
using Elsa.Identity.Entities;
using Elsa.Identity.Features;
using Elsa.Persistence.MongoDb.Common;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Persistence.MongoDb.Modules.Identity;

/// <summary>
/// Configures the <see cref="IdentityFeature"/> feature with MongoDB persistence providers.
/// </summary>
[DependsOn(typeof(IdentityFeature))]
[UsedImplicitly]
public class MongoIdentityPersistenceFeature : PersistenceFeatureBase
{
    /// <inheritdoc />
    public MongoIdentityPersistenceFeature(IModule module) : base(module)
    {
    }

    /// <inheritdoc />
    public override void Configure()
    {
        Module.Configure<IdentityFeature>(feature =>
        {
            feature.UserStore = sp => sp.GetRequiredService<MongoUserStore>();
            feature.ApplicationStore = sp => sp.GetRequiredService<MongoApplicationStore>();
            feature.RoleStore = sp => sp.GetRequiredService<MongoRoleStore>();
            feature.RevokedSessionStore = sp => sp.GetRequiredService<MongoRevokedSessionStore>();
        });
    }

    /// <inheritdoc />
    public override void Apply()
    {
        base.Apply();
        
        AddCollection<User>("users");
        AddCollection<Application>("applications");
        AddCollection<Role>("roles");
        AddCollection<RevokedSession>("revoked_sessions");

        AddStore<User, MongoUserStore>();
        AddStore<Application, MongoApplicationStore>();
        AddStore<Role, MongoRoleStore>();
        AddStore<RevokedSession, MongoRevokedSessionStore>();

        Services.AddHostedService<CreateIndices>();
    }
}