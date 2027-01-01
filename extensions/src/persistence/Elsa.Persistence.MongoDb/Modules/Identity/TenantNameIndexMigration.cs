using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Elsa.Persistence.MongoDb.Modules.Identity;

/// <summary>
/// Names of the unique name indexes on identity collections.
/// </summary>
internal static class TenantNameIndexes
{
    /// <summary>
    /// The store-wide unique index on Name that earlier versions created.
    /// </summary>
    public const string LegacyNameUnique = "Name_1";

    /// <summary>
    /// The per-tenant unique index on (TenantId, Name) that replaces <see cref="LegacyNameUnique"/>.
    /// </summary>
    public const string TenantIdNameUnique = "TenantId_1_Name_1";

    /// <summary>
    /// The server error code for a missing index (<c>IndexNotFound</c>).
    /// </summary>
    public const int IndexNotFoundCode = 27;
}

/// <summary>
/// Names of the unique role name indexes.
/// </summary>
internal static class IdentityRoleIndexes
{
    /// <summary>
    /// The store-wide unique index on <c>Role.Name</c> that earlier versions created.
    /// </summary>
    public const string LegacyNameUnique = TenantNameIndexes.LegacyNameUnique;

    /// <summary>
    /// The per-tenant unique index on (TenantId, Name) that replaces <see cref="LegacyNameUnique"/>.
    /// </summary>
    public const string TenantIdNameUnique = TenantNameIndexes.TenantIdNameUnique;

    /// <summary>
    /// The server error code for a missing index (<c>IndexNotFound</c>).
    /// </summary>
    public const int IndexNotFoundCode = TenantNameIndexes.IndexNotFoundCode;
}

/// <summary>
/// Makes identity names unique per tenant rather than across the store (elsa-core#8615, #8617).
/// </summary>
/// <remarks>
/// The compound unique index is created before the legacy store-wide <c>Name_1</c> index is dropped, so the
/// collection is never without name uniqueness, and existing data always fits it because <c>Name_1</c> was
/// stricter. <c>CreateOne</c> is a no-op when that index already exists and waits when an identical build is
/// still running, so <c>listIndexes</c> listing an in-progress build cannot drop <c>Name_1</c> early. When
/// several nodes start together, a node that finds <c>Name_1</c> already dropped (IndexNotFound) carries on
/// instead of failing to start.
/// </remarks>
internal static class TenantNameIndexMigration
{
    private const string TenantIdField = "TenantId";
    private const string NameField = "Name";

    /// <summary>
    /// What the existing indexes say about per-tenant name uniqueness.
    /// </summary>
    private enum TenantNameIndexState
    {
        /// <summary>No index on (TenantId, Name) exists yet, so the unique one can be created.</summary>
        Missing,

        /// <summary>A plain unique index on (TenantId, Name) exists, in any key direction and under any name.</summary>
        Unique,

        /// <summary>
        /// An ascending (TenantId, Name) index exists that is not plain unique. MongoDB refuses a second index with the
        /// same keys, so the unique one cannot be created until the operator drops it.
        /// </summary>
        Weak
    }

    public static async Task EnsureAsync<T>(
        IMongoCollection<T> collection,
        IndexKeysDefinitionBuilder<T> indexBuilder,
        ILogger logger,
        string entitySingular,
        CancellationToken cancellationToken)
    {
        var existingIndexes = await ListIndexesAsync(collection, cancellationToken);
        var (state, stateIndex) = GetTenantNameIndexState(existingIndexes);

        switch (state)
        {
            case TenantNameIndexState.Weak:
                // If a store-wide unique Name index still protects names, keep it and warn. Otherwise nothing
                // enforces name uniqueness, so refuse to start rather than let a tenant save duplicate names.
                var weakIndexName = GetIndexName(stateIndex!);
                var storeWideIndex = existingIndexes.FirstOrDefault(IsStoreWideUniqueNameIndex);

                if (storeWideIndex == null)
                {
                    throw new InvalidOperationException(
                        $"The {entitySingular} index '{weakIndexName}' on (TenantId, Name) is not a plain unique index, and no other index keeps {entitySingular} names unique. " +
                        $"Drop '{weakIndexName}' (and remove any duplicate {entitySingular} names within a tenant), then restart so the unique index '{TenantNameIndexes.TenantIdNameUnique}' can be created.");
                }

                logger.LogWarning(
                    $"The {entitySingular} index '{{IndexName}}' on (TenantId, Name) is not a plain unique index, so the store-wide unique index '{{LegacyIndexName}}' is kept and {entitySingular} names stay unique across tenants. Drop '{{IndexName}}' and restart to make {entitySingular} names unique per tenant.",
                    weakIndexName,
                    GetIndexName(storeWideIndex),
                    weakIndexName);
                await CreateTenantIdIndexAsync(collection, indexBuilder, cancellationToken);
                return;

            case TenantNameIndexState.Unique:
                logger.LogDebug($"{Label(entitySingular)} unique index '{{IndexName}}' on (TenantId, Name) is already present.", GetIndexName(stateIndex!));
                break;

            case TenantNameIndexState.Missing:
                break;
        }

        // CreateOne for our named unique index: no-op when that exact index is ready, waits when the same
        // build is still running. Skip when uniqueness is already a different (TenantId, Name) unique index,
        // or when TenantId_1_Name_1 exists with other keys.
        if (state == TenantNameIndexState.Missing || IsReadyTenantNameUniqueIndex(stateIndex))
        {
            await CreateTenantNameUniqueIndexAsync(collection, indexBuilder, cancellationToken);
        }

        if (state == TenantNameIndexState.Missing)
        {
            logger.LogDebug($"Created {entitySingular} unique index '{{IndexName}}' on (TenantId, Name).", TenantNameIndexes.TenantIdNameUnique);
        }

        await DropLegacyNameIndexAsync(collection, existingIndexes, logger, entitySingular, cancellationToken);
        WarnAboutOtherStoreWideNameIndexes(existingIndexes, logger, entitySingular);
        await CreateTenantIdIndexAsync(collection, indexBuilder, cancellationToken);
    }

    private static (TenantNameIndexState State, BsonDocument? Index) GetTenantNameIndexState(IReadOnlyCollection<BsonDocument> existingIndexes)
    {
        // Any unique index on (TenantId, Name) enforces per-tenant uniqueness, whatever the key directions. Only an
        // ascending one blocks creating TenantId_1_Name_1, because MongoDB refuses a second index with the same keys.
        var unique = existingIndexes.FirstOrDefault(x => HasTenantIdNameKey(x, ascendingOnly: false) && IsPlainUnique(x));

        if (unique != null)
        {
            return (TenantNameIndexState.Unique, unique);
        }

        var weak = existingIndexes.FirstOrDefault(x => HasTenantIdNameKey(x, ascendingOnly: true));
        return weak == null ? (TenantNameIndexState.Missing, null) : (TenantNameIndexState.Weak, weak);
    }

    private static async Task DropLegacyNameIndexAsync<T>(IMongoCollection<T> collection, IEnumerable<BsonDocument> existingIndexes, ILogger logger, string entitySingular, CancellationToken cancellationToken)
    {
        if (!existingIndexes.Any(x => GetIndexName(x) == TenantNameIndexes.LegacyNameUnique))
        {
            logger.LogDebug($"{Label(entitySingular)} unique index '{{IndexName}}' was not found.", TenantNameIndexes.LegacyNameUnique);
            return;
        }

        try
        {
            await collection.Indexes.DropOneAsync(TenantNameIndexes.LegacyNameUnique, cancellationToken);
            logger.LogInformation($"Dropped the store-wide {entitySingular} unique index '{{IndexName}}'; {entitySingular} names are now unique per tenant through '{{TenantIndexName}}'.", TenantNameIndexes.LegacyNameUnique, TenantNameIndexes.TenantIdNameUnique);
        }
        catch (MongoCommandException exception) when (IsIndexNotFound(exception))
        {
            logger.LogDebug($"{Label(entitySingular)} unique index '{{IndexName}}' was already dropped.", TenantNameIndexes.LegacyNameUnique);
        }
    }

    /// <summary>
    /// Only <c>Name_1</c> is dropped automatically. A store-wide unique Name index under another name was created by
    /// someone else, so it is left alone, but it keeps names unique across tenants, so say so.
    /// </summary>
    private static void WarnAboutOtherStoreWideNameIndexes(IEnumerable<BsonDocument> existingIndexes, ILogger logger, string entitySingular)
    {
        foreach (var index in existingIndexes.Where(x => IsStoreWideUniqueNameIndex(x) && GetIndexName(x) != TenantNameIndexes.LegacyNameUnique))
        {
            logger.LogWarning(
                $"The {entitySingular} index '{{IndexName}}' keeps {entitySingular} names unique across the whole store, so tenants still cannot share a {entitySingular} name. Drop '{{IndexName}}' to make {entitySingular} names unique per tenant through '{{TenantIndexName}}'.",
                GetIndexName(index),
                GetIndexName(index),
                TenantNameIndexes.TenantIdNameUnique);
        }
    }

    private static bool IsReadyTenantNameUniqueIndex(BsonDocument? index) =>
        index != null
        && string.Equals(GetIndexName(index), TenantNameIndexes.TenantIdNameUnique, StringComparison.Ordinal)
        && HasTenantIdNameKey(index, ascendingOnly: true)
        && IsPlainUnique(index);

    private static Task CreateTenantNameUniqueIndexAsync<T>(IMongoCollection<T> collection, IndexKeysDefinitionBuilder<T> indexBuilder, CancellationToken cancellationToken) =>
        collection.Indexes.CreateOneAsync(
            new CreateIndexModel<T>(
                indexBuilder.Ascending(TenantIdField).Ascending(NameField),
                new CreateIndexOptions
                {
                    Unique = true,
                    Name = TenantNameIndexes.TenantIdNameUnique
                }),
            cancellationToken: cancellationToken);

    private static Task CreateTenantIdIndexAsync<T>(IMongoCollection<T> collection, IndexKeysDefinitionBuilder<T> indexBuilder, CancellationToken cancellationToken) =>
        collection.Indexes.CreateOneAsync(new CreateIndexModel<T>(indexBuilder.Ascending(TenantIdField)), cancellationToken: cancellationToken);

    private static bool IsStoreWideUniqueNameIndex(BsonDocument index) => HasNameOnlyKey(index) && IsPlainUnique(index);

    private static bool IsIndexNotFound(MongoCommandException exception) =>
        exception.Code == TenantNameIndexes.IndexNotFoundCode
        || string.Equals(exception.CodeName, "IndexNotFound", StringComparison.Ordinal)
        || exception.InnerException is MongoCommandException inner && IsIndexNotFound(inner);

    private static async Task<List<BsonDocument>> ListIndexesAsync<T>(IMongoCollection<T> collection, CancellationToken cancellationToken)
    {
        using var cursor = await collection.Indexes.ListAsync(cancellationToken);
        return await cursor.ToListAsync(cancellationToken);
    }

    private static string? GetIndexName(BsonDocument index) =>
        index.TryGetValue("name", out var name) && name.BsonType == BsonType.String ? name.AsString : null;

    /// <summary>
    /// Whether the index keys are exactly TenantId, then Name: ascending only, or in any direction.
    /// </summary>
    private static bool HasTenantIdNameKey(BsonDocument index, bool ascendingOnly)
    {
        if (!index.TryGetValue("key", out var key) || key is not BsonDocument keyDocument || keyDocument.ElementCount != 2)
        {
            return false;
        }

        return IsKey(keyDocument.GetElement(0), TenantIdField, ascendingOnly) && IsKey(keyDocument.GetElement(1), NameField, ascendingOnly);
    }

    /// <summary>
    /// Whether the index keys are exactly Name, in either direction. Like the legacy store-wide index, a unique one keeps
    /// names unique across the store.
    /// </summary>
    private static bool HasNameOnlyKey(BsonDocument index) =>
        index.TryGetValue("key", out var key) && key is BsonDocument keyDocument && keyDocument.ElementCount == 1 && IsKey(keyDocument.GetElement(0), NameField, ascendingOnly: false);

    private static bool IsKey(BsonElement element, string field, bool ascendingOnly) =>
        string.Equals(element.Name, field, StringComparison.Ordinal)
        && element.Value.IsNumeric
        && (ascendingOnly ? element.Value.ToDouble() > 0 : element.Value.ToDouble() != 0);

    /// <summary>
    /// Whether the index is unique over every document, rather than non-unique or limited by a partial filter.
    /// </summary>
    private static bool IsPlainUnique(BsonDocument index) =>
        index.TryGetValue("unique", out var unique) && unique.ToBoolean() && !index.Contains("partialFilterExpression");

    private static string Label(string entitySingular) => char.ToUpperInvariant(entitySingular[0]) + entitySingular[1..];
}
