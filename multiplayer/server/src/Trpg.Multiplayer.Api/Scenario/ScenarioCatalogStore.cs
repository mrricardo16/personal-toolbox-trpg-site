using System.Collections.ObjectModel;

namespace Trpg.Multiplayer.Api.Scenario;

/// <summary>
/// Server-trusted caller identity constructed only by authenticated room/session adapters
/// after verifying IPlayerSessionStore and IRoomStore under RoomMutationDeliveryGate.
/// Never populated from client-supplied JSON role fields.
/// </summary>
public sealed record ScenarioCallerContext
{
    private ScenarioCallerContext(
        Guid roomId,
        Guid playerId,
        bool isAuthenticatedMember,
        bool isRoomHost)
    {
        RoomId = roomId;
        PlayerId = playerId;
        IsAuthenticatedMember = isAuthenticatedMember;
        IsRoomHost = isRoomHost;
    }

    public Guid RoomId { get; }

    public Guid PlayerId { get; }

    public bool IsAuthenticatedMember { get; }

    public bool IsRoomHost { get; }

    public static ScenarioCallerContext ForHost(Guid roomId, Guid playerId)
    {
        if (roomId == Guid.Empty)
        {
            throw new ArgumentException("RoomId must be a non-empty canonical GUID.", nameof(roomId));
        }

        if (playerId == Guid.Empty)
        {
            throw new ArgumentException("PlayerId must be a non-empty canonical GUID.", nameof(playerId));
        }

        return new ScenarioCallerContext(roomId, playerId, isAuthenticatedMember: true, isRoomHost: true);
    }

    public static ScenarioCallerContext ForMember(Guid roomId, Guid playerId)
    {
        if (roomId == Guid.Empty)
        {
            throw new ArgumentException("RoomId must be a non-empty canonical GUID.", nameof(roomId));
        }

        if (playerId == Guid.Empty)
        {
            throw new ArgumentException("PlayerId must be a non-empty canonical GUID.", nameof(playerId));
        }

        return new ScenarioCallerContext(roomId, playerId, isAuthenticatedMember: true, isRoomHost: false);
    }

    public static ScenarioCallerContext Unauthenticated(Guid roomId, Guid playerId) =>
        new(roomId, playerId, isAuthenticatedMember: false, isRoomHost: false);
}

public interface IScenarioCatalogStore
{
    ScenarioCatalogResult<ScenarioPackage> Register(ScenarioPackage package);

    bool TryGet(string scenarioId, int version, out ScenarioPackage? package);

    bool TryGetExact(ScenarioRef scenarioRef, out ScenarioPackage? package);

    IReadOnlyList<ScenarioPackage> ListAll();

    ScenarioCatalogResult<ScenarioPackage> PinToRoom(Guid roomId, ScenarioRef scenarioRef);

    bool TryGetPinnedForRoom(Guid roomId, out ScenarioPackage? package);

    bool ReleaseRoomPin(Guid roomId);
}

public sealed class InMemoryScenarioCatalogStore : IScenarioCatalogStore
{
    private readonly object syncRoot = new();
    private readonly int maxDistinctScenarios;
    private readonly int maxVersionsPerScenario;
    private readonly int maxTotalPackages;
    private readonly int maxPinnedRooms;

    private readonly Dictionary<(string ScenarioId, int Version), ScenarioPackage> packagesByKey = new();
    private readonly Dictionary<string, HashSet<int>> versionsByScenarioId = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, ScenarioRef> pinnedByRoom = new();

    public InMemoryScenarioCatalogStore(
        int maxDistinctScenarios = ScenarioLimits.DefaultMaxDistinctScenarios,
        int maxVersionsPerScenario = ScenarioLimits.DefaultMaxVersionsPerScenario,
        int maxTotalPackages = ScenarioLimits.DefaultMaxTotalPackages,
        int maxPinnedRooms = ScenarioLimits.DefaultMaxPinnedRooms)
    {
        if (maxDistinctScenarios < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDistinctScenarios));
        }

        if (maxVersionsPerScenario < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxVersionsPerScenario));
        }

        if (maxTotalPackages < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTotalPackages));
        }

        if (maxPinnedRooms < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxPinnedRooms));
        }

        this.maxDistinctScenarios = maxDistinctScenarios;
        this.maxVersionsPerScenario = maxVersionsPerScenario;
        this.maxTotalPackages = maxTotalPackages;
        this.maxPinnedRooms = maxPinnedRooms;
    }

    public ScenarioCatalogResult<ScenarioPackage> Register(ScenarioPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (!ScenarioRef.IsValid(package.Ref) || package.Definition is null)
        {
            return ScenarioCatalogResult<ScenarioPackage>.Failure(ScenarioCatalogErrorCode.InvalidScenarioRef);
        }

        lock (syncRoot)
        {
            var key = (package.Ref.ScenarioId, package.Ref.Version);
            if (packagesByKey.TryGetValue(key, out var existing))
            {
                if (string.Equals(existing.Ref.ContentSha256, package.Ref.ContentSha256, StringComparison.Ordinal))
                {
                    return ScenarioCatalogResult<ScenarioPackage>.Success(existing, wasAlreadyPresent: true);
                }

                return ScenarioCatalogResult<ScenarioPackage>.Failure(ScenarioCatalogErrorCode.VersionConflict);
            }

            if (packagesByKey.Count >= maxTotalPackages)
            {
                return ScenarioCatalogResult<ScenarioPackage>.Failure(ScenarioCatalogErrorCode.CatalogCapacityReached);
            }

            if (!versionsByScenarioId.TryGetValue(package.Ref.ScenarioId, out var versions))
            {
                if (versionsByScenarioId.Count >= maxDistinctScenarios)
                {
                    return ScenarioCatalogResult<ScenarioPackage>.Failure(ScenarioCatalogErrorCode.CatalogCapacityReached);
                }

                versions = [];
                versionsByScenarioId[package.Ref.ScenarioId] = versions;
            }
            else if (versions.Count >= maxVersionsPerScenario)
            {
                return ScenarioCatalogResult<ScenarioPackage>.Failure(ScenarioCatalogErrorCode.CatalogCapacityReached);
            }

            packagesByKey[key] = package;
            versions.Add(package.Ref.Version);
            return ScenarioCatalogResult<ScenarioPackage>.Success(package, wasAlreadyPresent: false);
        }
    }

    public bool TryGet(string scenarioId, int version, out ScenarioPackage? package)
    {
        if (!ScenarioIdentifiers.IsValidId(scenarioId) || version < 1)
        {
            package = null;
            return false;
        }

        lock (syncRoot)
        {
            if (packagesByKey.TryGetValue((scenarioId, version), out var found))
            {
                package = found;
                return true;
            }
        }

        package = null;
        return false;
    }

    public bool TryGetExact(ScenarioRef scenarioRef, out ScenarioPackage? package)
    {
        if (!ScenarioRef.IsValid(scenarioRef))
        {
            package = null;
            return false;
        }

        lock (syncRoot)
        {
            if (packagesByKey.TryGetValue((scenarioRef.ScenarioId, scenarioRef.Version), out var found)
                && string.Equals(found.Ref.ContentSha256, scenarioRef.ContentSha256, StringComparison.Ordinal))
            {
                package = found;
                return true;
            }
        }

        package = null;
        return false;
    }

    public IReadOnlyList<ScenarioPackage> ListAll()
    {
        lock (syncRoot)
        {
            var ordered = packagesByKey.Values
                .OrderBy(item => item.Ref.ScenarioId, StringComparer.Ordinal)
                .ThenBy(item => item.Ref.Version)
                .ToArray();
            return new ReadOnlyCollection<ScenarioPackage>(ordered);
        }
    }

    public ScenarioCatalogResult<ScenarioPackage> PinToRoom(Guid roomId, ScenarioRef scenarioRef)
    {
        if (roomId == Guid.Empty || !ScenarioRef.IsValid(scenarioRef))
        {
            return ScenarioCatalogResult<ScenarioPackage>.Failure(ScenarioCatalogErrorCode.InvalidScenarioRef);
        }

        lock (syncRoot)
        {
            if (!packagesByKey.TryGetValue((scenarioRef.ScenarioId, scenarioRef.Version), out var package))
            {
                return ScenarioCatalogResult<ScenarioPackage>.Failure(ScenarioCatalogErrorCode.ScenarioNotFound);
            }

            if (!string.Equals(package.Ref.ContentSha256, scenarioRef.ContentSha256, StringComparison.Ordinal))
            {
                return ScenarioCatalogResult<ScenarioPackage>.Failure(ScenarioCatalogErrorCode.ContentHashMismatch);
            }

            if (pinnedByRoom.TryGetValue(roomId, out var existingPin))
            {
                if (existingPin == package.Ref)
                {
                    return ScenarioCatalogResult<ScenarioPackage>.Success(package, wasAlreadyPresent: true);
                }

                return ScenarioCatalogResult<ScenarioPackage>.Failure(ScenarioCatalogErrorCode.RoomAlreadyPinned);
            }

            if (pinnedByRoom.Count >= maxPinnedRooms)
            {
                return ScenarioCatalogResult<ScenarioPackage>.Failure(ScenarioCatalogErrorCode.CatalogCapacityReached);
            }

            pinnedByRoom[roomId] = package.Ref;
            return ScenarioCatalogResult<ScenarioPackage>.Success(package, wasAlreadyPresent: false);
        }
    }

    public bool TryGetPinnedForRoom(Guid roomId, out ScenarioPackage? package)
    {
        if (roomId == Guid.Empty)
        {
            package = null;
            return false;
        }

        lock (syncRoot)
        {
            if (pinnedByRoom.TryGetValue(roomId, out var scenarioRef)
                && packagesByKey.TryGetValue((scenarioRef.ScenarioId, scenarioRef.Version), out var found)
                && string.Equals(found.Ref.ContentSha256, scenarioRef.ContentSha256, StringComparison.Ordinal))
            {
                package = found;
                return true;
            }
        }

        package = null;
        return false;
    }

    public bool ReleaseRoomPin(Guid roomId)
    {
        if (roomId == Guid.Empty)
        {
            return false;
        }

        lock (syncRoot)
        {
            return pinnedByRoom.Remove(roomId);
        }
    }
}

public static class ScenarioProjectionMapper
{
    public static ScenarioMetadataSnapshot ToMetadataSnapshot(ScenarioMetadata metadata) => new(
        metadata.Era,
        metadata.Difficulty,
        metadata.Themes,
        metadata.EstimatedMinutes,
        metadata.RecommendedSkills);

    public static ScenarioBriefingSnapshot ToBriefingSnapshot(ScenarioBriefing briefing) => new(
        briefing.Subtitle,
        briefing.Era,
        briefing.PlayerRole,
        briefing.Premise,
        briefing.KnownFacts,
        briefing.Objectives,
        briefing.Opening,
        briefing.ContentNote);

    public static ScenarioPublicSummary ToPublicSummary(ScenarioPackage package)
    {
        var def = package.Definition;
        return new ScenarioPublicSummary(
            package.Ref,
            def.SchemaVersion,
            def.Title,
            def.System,
            ToMetadataSnapshot(def.Metadata),
            ToBriefingSnapshot(def.Briefing),
            def.Scenes.Count,
            def.Scenes.Count(scene => scene.IsEnding));
    }

    /// <summary>
    /// Builds a host/author import preview strictly without hidden keeper text or private clue text.
    /// Hidden fields remain server-only.
    /// </summary>
    public static ScenarioAuthorImportPreview ToAuthorImportPreview(
        ScenarioRef scenarioRef,
        ScenarioDefinition definition,
        bool wasAlreadyPresent)
    {
        var sceneSummaries = definition.Scenes
            .Select(scene => new ScenarioAuthorSceneSummary(
                scene.SceneId,
                scene.Title,
                scene.IsEnding,
                scene.EndingOutcome,
                HasKeeperNotes: scene.KeeperNotes is not null,
                Actions: new ReadOnlyCollection<ScenarioAuthorActionSummary>(
                    scene.Actions
                        .Select(action => new ScenarioAuthorActionSummary(
                            action.ActionId,
                            action.Label,
                            action.SkillId,
                            ScenarioSkillCatalog.ToRuntimeCheckKey(action.SkillId),
                            action.Difficulty,
                            HasPrivateClueReward: action.PrivateClueReward is not null,
                            action.GrantsPublicEventId))
                        .ToArray()),
                Exits: new ReadOnlyCollection<ScenarioAuthorExitSummary>(
                    scene.Exits
                        .Select(exit => new ScenarioAuthorExitSummary(
                            exit.ExitId,
                            exit.Label,
                            exit.TargetSceneId,
                            exit.RequiredPublicEventIds))
                        .ToArray()),
                Npcs: new ReadOnlyCollection<ScenarioAuthorNpcSummary>(
                    scene.Npcs
                        .Select(npc => new ScenarioAuthorNpcSummary(
                            npc.NpcId,
                            npc.Name,
                            npc.PublicDescriptor,
                            npc.Attitude,
                            HasKeeperNotes: npc.KeeperNotes is not null))
                        .ToArray())))
            .ToArray();

        return new ScenarioAuthorImportPreview(
            scenarioRef,
            definition.SchemaVersion,
            wasAlreadyPresent,
            definition.Title,
            definition.System,
            definition.InitialSceneId,
            HasKeeperGuide: definition.KeeperGuide is not null,
            ToMetadataSnapshot(definition.Metadata),
            ToBriefingSnapshot(definition.Briefing),
            definition.Scenes.Count,
            definition.Scenes.Count(scene => scene.IsEnding),
            definition.Scenes.Sum(scene => scene.Actions.Count),
            definition.Scenes.Sum(scene => scene.Exits.Count),
            definition.PublicEvents.Count,
            definition.Scenes.Sum(scene => scene.Actions.Count(action => action.PrivateClueReward is not null)),
            new ReadOnlyCollection<ScenarioAuthorSceneSummary>(sceneSummaries));
    }
}

public interface IScenarioManagementService
{
    ScenarioCatalogResult<ScenarioAuthorImportPreview> PreviewImport(
        ScenarioCallerContext caller,
        ReadOnlyMemory<byte> utf8Json);

    ScenarioCatalogResult<ScenarioAuthorImportPreview> Import(
        ScenarioCallerContext caller,
        ReadOnlyMemory<byte> utf8Json,
        DateTimeOffset? importedAtUtc = null);

    ScenarioCatalogResult<IReadOnlyList<ScenarioPublicSummary>> ListCatalog(
        ScenarioCallerContext caller);

    ScenarioCatalogResult<ScenarioPublicSummary> PinToRoom(
        ScenarioCallerContext caller,
        ScenarioRef scenarioRef);

    ScenarioCatalogResult<ScenarioPublicSummary?> GetPinnedSummary(
        ScenarioCallerContext caller);
}

public sealed class ScenarioManagementService(IScenarioCatalogStore catalogStore) : IScenarioManagementService
{
    private readonly IScenarioCatalogStore catalogStore = catalogStore ?? throw new ArgumentNullException(nameof(catalogStore));

    public ScenarioCatalogResult<ScenarioAuthorImportPreview> PreviewImport(
        ScenarioCallerContext caller,
        ReadOnlyMemory<byte> utf8Json)
    {
        var authError = ValidateHostCaller(caller);
        if (authError.HasValue)
        {
            return ScenarioCatalogResult<ScenarioAuthorImportPreview>.Failure(authError.Value);
        }

        var parsed = ScenarioJsonImporter.ParseAndValidate(utf8Json);
        if (!parsed.IsSuccess)
        {
            return ScenarioCatalogResult<ScenarioAuthorImportPreview>.Failure(
                ScenarioCatalogErrorCode.ValidationFailed,
                parsed.Error);
        }

        var existingMatch = catalogStore.TryGet(parsed.Ref!.ScenarioId, parsed.Ref.Version, out var existing);
        if (existingMatch && existing is not null
            && !string.Equals(existing.Ref.ContentSha256, parsed.Ref.ContentSha256, StringComparison.Ordinal))
        {
            return ScenarioCatalogResult<ScenarioAuthorImportPreview>.Failure(
                ScenarioCatalogErrorCode.VersionConflict);
        }

        var preview = ScenarioProjectionMapper.ToAuthorImportPreview(
            parsed.Ref,
            parsed.Definition!,
            wasAlreadyPresent: existingMatch);
        return ScenarioCatalogResult<ScenarioAuthorImportPreview>.Success(preview, wasAlreadyPresent: existingMatch);
    }

    public ScenarioCatalogResult<ScenarioAuthorImportPreview> Import(
        ScenarioCallerContext caller,
        ReadOnlyMemory<byte> utf8Json,
        DateTimeOffset? importedAtUtc = null)
    {
        var authError = ValidateHostCaller(caller);
        if (authError.HasValue)
        {
            return ScenarioCatalogResult<ScenarioAuthorImportPreview>.Failure(authError.Value);
        }

        var parsed = ScenarioJsonImporter.ParseAndValidate(utf8Json);
        if (!parsed.IsSuccess)
        {
            return ScenarioCatalogResult<ScenarioAuthorImportPreview>.Failure(
                ScenarioCatalogErrorCode.ValidationFailed,
                parsed.Error);
        }

        var package = new ScenarioPackage(
            parsed.Ref!,
            parsed.Definition!,
            importedAtUtc ?? DateTimeOffset.UtcNow,
            caller.PlayerId);

        var registered = catalogStore.Register(package);
        if (!registered.IsSuccess)
        {
            return ScenarioCatalogResult<ScenarioAuthorImportPreview>.Failure(
                registered.Error!.Code,
                registered.Error.ValidationError);
        }

        var preview = ScenarioProjectionMapper.ToAuthorImportPreview(
            registered.Value!.Ref,
            registered.Value.Definition,
            registered.WasAlreadyPresent);
        return ScenarioCatalogResult<ScenarioAuthorImportPreview>.Success(preview, registered.WasAlreadyPresent);
    }

    public ScenarioCatalogResult<IReadOnlyList<ScenarioPublicSummary>> ListCatalog(ScenarioCallerContext caller)
    {
        var authError = ValidateMemberCaller(caller);
        if (authError.HasValue)
        {
            return ScenarioCatalogResult<IReadOnlyList<ScenarioPublicSummary>>.Failure(authError.Value);
        }

        var summaries = catalogStore.ListAll()
            .Select(ScenarioProjectionMapper.ToPublicSummary)
            .ToArray();
        return ScenarioCatalogResult<IReadOnlyList<ScenarioPublicSummary>>.Success(
            new ReadOnlyCollection<ScenarioPublicSummary>(summaries));
    }

    public ScenarioCatalogResult<ScenarioPublicSummary> PinToRoom(
        ScenarioCallerContext caller,
        ScenarioRef scenarioRef)
    {
        var authError = ValidateHostCaller(caller);
        if (authError.HasValue)
        {
            return ScenarioCatalogResult<ScenarioPublicSummary>.Failure(authError.Value);
        }

        var pinned = catalogStore.PinToRoom(caller.RoomId, scenarioRef);
        if (!pinned.IsSuccess)
        {
            return ScenarioCatalogResult<ScenarioPublicSummary>.Failure(pinned.Error!.Code);
        }

        return ScenarioCatalogResult<ScenarioPublicSummary>.Success(
            ScenarioProjectionMapper.ToPublicSummary(pinned.Value!),
            pinned.WasAlreadyPresent);
    }

    public ScenarioCatalogResult<ScenarioPublicSummary?> GetPinnedSummary(ScenarioCallerContext caller)
    {
        var authError = ValidateMemberCaller(caller);
        if (authError.HasValue)
        {
            return ScenarioCatalogResult<ScenarioPublicSummary?>.Failure(authError.Value);
        }

        if (!catalogStore.TryGetPinnedForRoom(caller.RoomId, out var package) || package is null)
        {
            return ScenarioCatalogResult<ScenarioPublicSummary?>.Success(null);
        }

        return ScenarioCatalogResult<ScenarioPublicSummary?>.Success(
            ScenarioProjectionMapper.ToPublicSummary(package));
    }

    private static ScenarioCatalogErrorCode? ValidateMemberCaller(ScenarioCallerContext? caller)
    {
        if (caller is null
            || !caller.IsAuthenticatedMember
            || caller.RoomId == Guid.Empty
            || caller.PlayerId == Guid.Empty)
        {
            return ScenarioCatalogErrorCode.Unauthorized;
        }

        return null;
    }

    private static ScenarioCatalogErrorCode? ValidateHostCaller(ScenarioCallerContext? caller)
    {
        var memberError = ValidateMemberCaller(caller);
        if (memberError.HasValue)
        {
            return memberError;
        }

        return caller!.IsRoomHost ? null : ScenarioCatalogErrorCode.HostRequired;
    }
}
