using System.Net;
using Elsa.ModularServer.Web;

namespace Elsa.Hosts.SmokeTests;

/// <summary>
/// External authentication persistence stores external identity links durably, and every link refers to an Elsa user.
/// A shell that persists the links while keeping the default in-memory Identity user store would let those users
/// vanish on restart, so the persisted links outlive them and token issuance fails for returning users. CShells
/// shells build lazily on the first request, so the guard runs when the shell activates: the shell refuses to serve
/// and answers with guidance naming the missing durable Identity user store (#9384).
/// </summary>
public class ExternalAuthenticationPersistenceUserStoreGuardTests
{
    private const string ModularFeatures = "CShells:Shells:Default:Features:";

    [Fact]
    public async Task ModularServerRefusesToServeExternalAuthPersistenceWithoutDurableUsers()
    {
        // The shipped appsettings enable SqliteExternalAuthenticationPersistence on the Default shell; turning off its
        // identity persistence counterpart leaves the persisted links pointing at in-memory users.
        using var factory = new PlaceholderSigningKeyHostFixture<ModularServerHost>(
            environment: "Development",
            settings: new Dictionary<string, string>
            {
                [ModularFeatures + "SqliteIdentityPersistence"] = "false",
            });
        var client = factory.CreateClient();

        // The first request activates the Default shell, which runs the startup task and fails the activation.
        var response = await client.GetAsync("/elsa/api/identity/login");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("durable Identity user store", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public void ModularServerStartsWithExternalAuthPersistenceAndDurableUsers()
    {
        // The shipped Development configuration enables SqliteExternalAuthenticationPersistence alongside
        // SqliteIdentityPersistence, so the persisted links refer to durable users and the shell boots.
        using var factory = new PlaceholderSigningKeyHostFixture<ModularServerHost>(environment: "Development");

        Assert.NotNull(factory.Services);
    }
}
