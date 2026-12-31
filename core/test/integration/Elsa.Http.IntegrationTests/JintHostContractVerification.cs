using System.Runtime.CompilerServices;

namespace Elsa.Http.IntegrationTests;

/// <summary>
/// Turns Jint's host-contract verifiers on for this test assembly.
/// </summary>
internal static class JintHostContractVerification
{
    [ModuleInitializer]
    internal static void Enable() => AppContext.SetSwitch("Jint.EnableHostContractVerification", true);
}
