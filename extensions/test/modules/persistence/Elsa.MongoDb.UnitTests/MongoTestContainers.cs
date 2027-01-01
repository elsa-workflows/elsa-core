using Testcontainers.MongoDb;

namespace Elsa.MongoDb.UnitTests;

internal static class MongoTestContainers
{
    /// <summary>
    /// Starts a standalone mongo:7.0.24 without root credentials so the image entrypoint skips the temporary init mongod
    /// and avoids the 27017 port handoff race (SERVER-141881 / testcontainers-dotnet#1636).
    /// </summary>
    public static MongoDbContainer CreateStandalone() =>
        new MongoDbBuilder()
            .WithImage("mongo:7.0.24")
            .WithUsername(string.Empty)
            .WithPassword(string.Empty)
            .Build();
}
