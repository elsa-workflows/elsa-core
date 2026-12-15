using System.Text.Json;
using Dapper;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Persistence.Dapper.Modules.Management.Records;
using Elsa.Persistence.Dapper.Modules.Management.Stores;
using Elsa.Persistence.Dapper.Services;
using Elsa.Workflows;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Microsoft.Data.Sqlite;

namespace Elsa.Persistence.Dapper.UnitTests;

/// <summary>
/// <see cref="DapperWorkflowDefinitionStore.TryUpdateLatestAsync"/> is the compare-and-swap the BPMN document
/// PUT uses: load, match, apply, save. Lost match is Conflict, not an overwrite.
/// </summary>
public sealed class DapperWorkflowDefinitionStoreCompareAndSwapTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"elsa-dapper-definitions-{Guid.NewGuid():N}.db");
    private readonly DapperWorkflowDefinitionStore _store;
    private readonly TestTenantAccessor _tenantAccessor = new();

    public DapperWorkflowDefinitionStoreCompareAndSwapTests()
    {
        var connectionString = new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString();
        var connectionProvider = new SqliteDbConnectionProvider(connectionString);

        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        connection.Execute("""
                          create table WorkflowDefinitions (
                              Id text not null primary key,
                              DefinitionId text not null,
                              Name text null,
                              ToolVersion text null,
                              Description text null,
                              ProviderName text null,
                              MaterializerName text not null,
                              MaterializerContext text null,
                              Props text not null,
                              UsableAsActivity integer null,
                              StringData text null,
                              BinaryData blob null,
                              CreatedAt text not null,
                              Version integer not null,
                              IsLatest integer not null,
                              IsReadonly integer not null,
                              IsPublished integer not null,
                              IsSystem integer null,
                              TenantId text null
                          );
                          """);

        var store = new Store<WorkflowDefinitionRecord>(connectionProvider, _tenantAccessor, "WorkflowDefinitions");
        _store = new DapperWorkflowDefinitionStore(store, new JsonPayloadSerializer(), connectionProvider);
    }

    [Fact]
    public async Task RetractionChangesOnlyThePublishedFlagOfTheOwnedVersion()
    {
        using var tenant = _tenantAccessor.PushContext(new Tenant { Id = "tenant-a" });
        var published = Definition("definition", "published", name: "Original", stringData: "graph");
        published.IsLatest = false;
        published.IsPublished = true;
        await _store.SaveAsync(published);
        var expected = (await _store.FindAsync(new() { Id = published.Id }))!.ShallowClone();

        using (_tenantAccessor.PushContext(new Tenant { Id = "tenant-b" }))
            Assert.False(await _store.TryRetractAsync(expected));

        var mismatched = expected.ShallowClone();
        mismatched.IsReadonly = true;
        Assert.False(await _store.TryRetractAsync(mismatched));

        expected.Name = "Older name";
        Assert.True(await _store.TryRetractAsync(expected));
        Assert.False(await _store.TryRetractAsync(expected));

        var stored = (await _store.FindAsync(new() { Id = published.Id }))!;
        Assert.False(stored.IsPublished);
        Assert.False(stored.IsLatest);
        Assert.Equal("Original", stored.Name);
    }

    [Fact]
    public async Task PublicationChangesTheAuthorizedVersionSetInOneWrite()
    {
        using var tenant = _tenantAccessor.PushContext(new Tenant { Id = "tenant-a" });
        var published = Definition("definition", "published", name: "Published", stringData: "graph-1");
        published.IsLatest = true;
        published.IsPublished = true;
        var draft = Definition("definition", "draft", name: "Draft", stringData: "graph-2");
        draft.Version = 2;
        draft.IsLatest = false;
        await _store.SaveManyAsync([published, draft]);
        var proposed = (await _store.FindAsync(new() { Id = draft.Id }))!;
        proposed.IsLatest = true;

        Assert.False(await _store.TryPromoteExistingDraftAsync(proposed, versions => versions.Count == 1));
        Assert.True((await _store.FindAsync(new() { Id = published.Id }))!.IsLatest);
        Assert.True(await _store.TryPromoteExistingDraftAsync(proposed, versions => versions.Count == 2));
        var promoted = await _store.FindManyAsync(new() { DefinitionId = "definition" });
        Assert.Equal(published.Id, Assert.Single(promoted, version => version.IsPublished).Id);
        Assert.Equal(draft.Id, Assert.Single(promoted, version => version.IsLatest).Id);

        proposed.IsPublished = true;

        Assert.False(await _store.TryPublishAsync(proposed, versions => versions.Count == 1));
        Assert.True((await _store.FindAsync(new() { Id = published.Id }))!.IsPublished);
        Assert.False((await _store.FindAsync(new() { Id = draft.Id }))!.IsPublished);
        Assert.True(await _store.TryPublishAsync(proposed, versions => versions.Count == 2));

        var saved = await _store.FindManyAsync(new() { DefinitionId = "definition" });
        Assert.Equal("draft", Assert.Single(saved, version => version.IsPublished).Id);
        Assert.Equal("draft", Assert.Single(saved, version => version.IsLatest).Id);
    }

    [Fact]
    public async Task TenantPublicationLeavesTheSharedVersionPublished()
    {
        var shared = Definition("definition", "shared", name: "Shared", stringData: "shared");
        shared.TenantId = Tenant.AgnosticTenantId;
        shared.IsPublished = true;
        var ownPublished = Definition("definition", "own-published", name: "Own", stringData: "own-1");
        ownPublished.TenantId = "tenant-a";
        ownPublished.IsLatest = false;
        ownPublished.IsPublished = true;
        var ownDraft = Definition("definition", "own-draft", name: "Own draft", stringData: "own-2");
        ownDraft.TenantId = "tenant-a";
        ownDraft.Version = 2;
        ownDraft.IsPublished = false;
        await _store.SaveManyAsync([shared, ownPublished, ownDraft]);

        using var tenant = _tenantAccessor.PushContext(new Tenant { Id = "tenant-a" });
        var proposed = (await _store.FindAsync(new() { Id = ownDraft.Id }))!;
        proposed.IsPublished = true;
        proposed.IsLatest = true;

        Assert.True(await _store.TryPublishAsync(proposed, versions => versions.Count == 2 && versions.All(version => version.TenantId == "tenant-a")));

        var savedShared = (await _store.FindAsync(new() { Id = shared.Id }))!;
        var savedPublished = (await _store.FindAsync(new() { Id = ownPublished.Id }))!;
        var savedDraft = (await _store.FindAsync(new() { Id = ownDraft.Id }))!;
        Assert.True(savedShared.IsPublished);
        Assert.True(savedShared.IsLatest);
        Assert.False(savedPublished.IsPublished);
        Assert.False(savedPublished.IsLatest);
        Assert.True(savedDraft.IsPublished);
        Assert.True(savedDraft.IsLatest);
    }

    [Fact]
    public async Task SharedPublicationLeavesTenantVersionsPublished()
    {
        var sharedPublished = Definition("definition", "shared-published", name: "Shared", stringData: "shared-1");
        sharedPublished.TenantId = Tenant.AgnosticTenantId;
        sharedPublished.IsLatest = false;
        sharedPublished.IsPublished = true;
        var sharedDraft = Definition("definition", "shared-draft", name: "Shared draft", stringData: "shared-2");
        sharedDraft.TenantId = Tenant.AgnosticTenantId;
        sharedDraft.Version = 2;
        sharedDraft.IsPublished = false;
        var own = Definition("definition", "own", name: "Own", stringData: "own");
        own.TenantId = "tenant-a";
        own.IsPublished = true;
        await _store.SaveManyAsync([sharedPublished, sharedDraft, own]);

        using var tenant = _tenantAccessor.PushContext(new Tenant { Id = "tenant-a" });
        using var grant = SharedTenantWriteScope.Enter<WorkflowDefinition>();
        var proposed = (await _store.FindAsync(new() { Id = sharedDraft.Id }))!;
        proposed.IsPublished = true;
        proposed.IsLatest = true;

        Assert.True(await _store.TryPublishAsync(proposed, versions => versions.Count == 2 && versions.All(version => version.TenantId == Tenant.AgnosticTenantId)));

        var savedPublished = (await _store.FindAsync(new() { Id = sharedPublished.Id }))!;
        var savedDraft = (await _store.FindAsync(new() { Id = sharedDraft.Id }))!;
        var savedOwn = (await _store.FindAsync(new() { Id = own.Id }))!;
        Assert.False(savedPublished.IsPublished);
        Assert.False(savedPublished.IsLatest);
        Assert.True(savedDraft.IsPublished);
        Assert.True(savedDraft.IsLatest);
        Assert.True(savedOwn.IsPublished);
        Assert.True(savedOwn.IsLatest);
    }

    [Fact]
    public async Task PromotionPreservesLegacyDefaultTenantIdentifiers()
    {
        var published = Definition("definition", "published", name: "Published", stringData: "graph-1");
        published.IsPublished = true;
        var draft = Definition("definition", "draft", name: "Draft", stringData: "graph-2");
        draft.Version = 2;
        draft.IsLatest = false;
        await _store.SaveManyAsync([published, draft]);
        using var connection = new SqliteConnection($"Data Source={_databasePath};Pooling=False");
        await connection.OpenAsync();
        await connection.ExecuteAsync("update WorkflowDefinitions set TenantId = '' where Id = 'published';");
        await connection.ExecuteAsync("update WorkflowDefinitions set TenantId = null where Id = 'draft';");

        var proposed = (await _store.FindAsync(new() { Id = draft.Id }))!;
        proposed.IsLatest = true;
        Assert.True(await _store.TryPromoteExistingDraftAsync(proposed, versions => versions.Count == 2));

        var saved = (await _store.FindManyAsync(new() { DefinitionId = "definition" })).ToList();
        Assert.Equal(published.Id, Assert.Single(saved, version => version.IsPublished).Id);
        Assert.Equal(draft.Id, Assert.Single(saved, version => version.IsLatest).Id);
        var tenantIds = (await connection.QueryAsync<string?>("select TenantId from WorkflowDefinitions order by Id;")).ToArray();
        Assert.Equal(new string?[] { null, "" }, tenantIds);
    }

    [Fact(DisplayName = "A missing definition is NotFound")]
    public async Task TryUpdateLatestAsync_WhenNothingMatchesTheFilter_ReturnsNotFound()
    {
        using var tenantScope = _tenantAccessor.PushContext(new Tenant { Id = "tenant-a" });

        var result = await _store.TryUpdateLatestAsync(
            LatestOf("missing"),
            _ => true,
            current => current);

        Assert.Equal(WorkflowDefinitionUpdateOutcome.NotFound, result.Outcome);
        Assert.Null(result.Definition);
    }

    [Fact(DisplayName = "A match that fails is Conflict and the stored row is unchanged")]
    public async Task TryUpdateLatestAsync_WhenTheRowDoesNotMatch_ReturnsConflictAndWritesNothing()
    {
        using var tenantScope = _tenantAccessor.PushContext(new Tenant { Id = "tenant-a" });
        await _store.SaveAsync(Definition("def-1", "id-1", name: "Original", stringData: "graph-v2"));

        var result = await _store.TryUpdateLatestAsync(
            LatestOf("def-1"),
            loaded => loaded.StringData == "graph-v1",
            loaded =>
            {
                var next = loaded.ShallowClone();
                next.StringData = "should-not-be-saved";
                return next;
            });

        Assert.Equal(WorkflowDefinitionUpdateOutcome.Conflict, result.Outcome);
        Assert.Null(result.Definition);

        var stored = await _store.FindAsync(LatestOf("def-1"));
        Assert.Equal("graph-v2", stored!.StringData);
        Assert.Equal("Original", stored.Name);
    }

    [Fact(DisplayName = "A loaded row that is no longer IsLatest is Conflict and writes nothing")]
    public async Task TryUpdateLatestAsync_WhenTheLoadedRowIsNoLongerLatest_ReturnsConflictAndWritesNothing()
    {
        using var tenantScope = _tenantAccessor.PushContext(new Tenant { Id = "tenant-a" });
        var published = Definition("def-1", "id-1", name: "Published", stringData: "graph-v1");
        published.IsPublished = true;
        await _store.SaveAsync(published);

        var winner = await _store.TryUpdateLatestAsync(
            LatestOf("def-1"),
            _ => true,
            loaded =>
            {
                var draft = loaded.ShallowClone();
                draft.Id = "id-2";
                draft.Version = loaded.Version + 1;
                draft.IsPublished = false;
                draft.StringData = "winner-draft";
                return draft;
            });

        Assert.Equal(WorkflowDefinitionUpdateOutcome.Updated, winner.Outcome);

        var loser = await _store.TryUpdateLatestAsync(
            new WorkflowDefinitionFilter { Id = published.Id },
            _ => true,
            loaded =>
            {
                var draft = loaded.ShallowClone();
                draft.Id = "id-3";
                draft.Version = loaded.Version + 1;
                draft.IsPublished = false;
                draft.StringData = "should-not-be-saved";
                return draft;
            });

        Assert.Equal(WorkflowDefinitionUpdateOutcome.Conflict, loser.Outcome);
        Assert.Null(loser.Definition);

        var stored = await _store.FindAsync(LatestOf("def-1"));
        Assert.Equal("id-2", stored!.Id);
        Assert.Equal("winner-draft", stored.StringData);
    }

    [Fact(DisplayName = "A matching latest row is updated and the callback sees that just-loaded row")]
    public async Task TryUpdateLatestAsync_WhenTheRowMatches_SavesTheUpdateBuiltFromTheLoadedRow()
    {
        using var tenantScope = _tenantAccessor.PushContext(new Tenant { Id = "tenant-a" });
        await _store.SaveAsync(Definition("def-1", "id-1", name: "Original", stringData: "graph-v1"));

        var result = await _store.TryUpdateLatestAsync(
            LatestOf("def-1"),
            loaded => loaded.StringData == "graph-v1",
            loaded =>
            {
                var next = loaded.ShallowClone();
                next.StringData = "graph-v2";
                next.Name = loaded.Name + "-kept";
                return next;
            });

        Assert.Equal(WorkflowDefinitionUpdateOutcome.Updated, result.Outcome);
        Assert.Equal("graph-v2", result.Definition!.StringData);
        Assert.Equal("Original-kept", result.Definition.Name);

        var stored = await _store.FindAsync(LatestOf("def-1"));
        Assert.Equal("graph-v2", stored!.StringData);
        Assert.Equal("Original-kept", stored.Name);
        Assert.Equal("id-1", stored.Id);
    }

    [Fact(DisplayName = "A new draft from a published version unmarks the old latest")]
    public async Task TryUpdateLatestAsync_WhenANewDraftIsCreated_UnmarksThePreviousLatest()
    {
        using var tenantScope = _tenantAccessor.PushContext(new Tenant { Id = "tenant-a" });
        var published = Definition("def-1", "id-1", name: "Published", stringData: "graph-v1");
        published.IsPublished = true;
        await _store.SaveAsync(published);

        var result = await _store.TryUpdateLatestAsync(
            LatestOf("def-1"),
            _ => true,
            loaded =>
            {
                var draft = loaded.ShallowClone();
                draft.Id = "id-2";
                draft.Version = loaded.Version + 1;
                draft.IsPublished = false;
                draft.StringData = "draft-graph";
                return draft;
            });

        Assert.Equal(WorkflowDefinitionUpdateOutcome.Updated, result.Outcome);
        Assert.Equal("id-2", result.Definition!.Id);

        var latest = await _store.FindAsync(LatestOf("def-1"));
        Assert.Equal("id-2", latest!.Id);
        Assert.True(latest.IsLatest);

        var versions = (await _store.FindManyAsync(new WorkflowDefinitionFilter { DefinitionId = "def-1" })).ToList();
        Assert.Equal(2, versions.Count);
        Assert.Equal(1, versions.Count(x => x.IsLatest));
        Assert.False(versions.Single(x => x.Id == "id-1").IsLatest);
    }

    public void Dispose()
    {
        File.Delete(_databasePath);
    }

    private static WorkflowDefinitionFilter LatestOf(string definitionId) =>
        new() { DefinitionId = definitionId, VersionOptions = VersionOptions.Latest };

    private static WorkflowDefinition Definition(string definitionId, string id, string name, string stringData) =>
        new()
        {
            Id = id,
            DefinitionId = definitionId,
            Name = name,
            StringData = stringData,
            Version = 1,
            IsLatest = true,
            MaterializerName = "Json"
        };

    private sealed class JsonPayloadSerializer : IPayloadSerializer
    {
        public string Serialize(object payload) => JsonSerializer.Serialize(payload);

        public JsonElement SerializeToElement(object payload) => JsonSerializer.SerializeToElement(payload);

        public object Deserialize(string serializedData) => JsonSerializer.Deserialize<object>(serializedData)!;

        public object Deserialize(string serializedData, Type type) => JsonSerializer.Deserialize(serializedData, type)!;

        public object Deserialize(JsonElement serializedData) => serializedData.Deserialize<object>()!;

        public T Deserialize<T>(string serializedData) => JsonSerializer.Deserialize<T>(serializedData)!;

        public T Deserialize<T>(JsonElement serializedData) => serializedData.Deserialize<T>()!;

        public JsonSerializerOptions GetOptions() => new();
    }

    private sealed class TestTenantAccessor : ITenantAccessor
    {
        public string TenantId => Tenant?.Id ?? Tenant.DefaultTenantId;
        public Tenant? Tenant { get; private set; }

        public IDisposable PushContext(Tenant? tenant)
        {
            var previousTenant = Tenant;
            Tenant = tenant;
            return new Restore(() => Tenant = previousTenant);
        }

        private sealed class Restore(Action restore) : IDisposable
        {
            public void Dispose() => restore();
        }
    }
}
