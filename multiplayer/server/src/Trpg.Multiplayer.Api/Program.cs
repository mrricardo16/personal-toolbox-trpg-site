using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;
using Trpg.Multiplayer.Api.Realtime;
using Trpg.Multiplayer.Api;
using Trpg.Multiplayer.Api.Ai;
using Trpg.Multiplayer.Api.Ai.Transport;
using Trpg.Multiplayer.Api.Ai.Runtime;
using Trpg.Multiplayer.Api.Ai.Gateway;
using Trpg.Multiplayer.Api.Characters;
using Trpg.Multiplayer.Api.Scenario;
using Trpg.Multiplayer.Api.Persistence;

if (args.Length > 0 && string.Equals(args[0], CheckpointMigrationCli.CommandName, StringComparison.Ordinal))
{
    Environment.ExitCode = await CheckpointMigrationCli.RunFromProcessAsync(args[1..]);
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSignalR();
builder.Services.AddSecureAiTransport();
builder.Services.AddSingleton<IRoomStore, InMemoryRoomStore>();
builder.Services.AddSingleton<IGameStateStore, InMemoryGameStateStore>();
builder.Services.AddSingleton<IDiceRoller, SecureDiceRoller>();
builder.Services.AddSingleton<ICheckResolutionEngine, CocCheckResolutionEngine>();
builder.Services.AddSingleton<IHpDamageEngine, CocHpDamageEngine>();
builder.Services.AddSingleton<IRoomCredentialStore, InMemoryRoomCredentialStore>();
builder.Services.AddSingleton<IHostAddressResolver, DnsHostAddressResolver>();
builder.Services.AddSingleton<IAiEndpointPolicy, AiEndpointPolicy>();
builder.Services.AddSingleton<IAiConnectionTester, AiConnectionTester>();
builder.Services.AddSingleton<IRoomConnectionTestGate, InMemoryRoomConnectionTestGate>();
builder.Services.AddSingleton<RoomCoordinator>();
builder.Services.AddSingleton<GameCoordinator>();
builder.Services.AddSingleton<IGameCoordinator>(services => services.GetRequiredService<GameCoordinator>());
builder.Services.AddSingleton<IInternalCombatResolutionCoordinator>(services => services.GetRequiredService<GameCoordinator>());
builder.Services.AddSingleton<IInternalNpcCombatTurnExecutor>(services => services.GetRequiredService<GameCoordinator>());
builder.Services.AddSingleton<IInternalInvestigationCoordinator>(services => services.GetRequiredService<GameCoordinator>());
builder.Services.AddSingleton<ICombatEncounterCatalog>(CombatEncounterCatalog.CreateBuiltIn());
builder.Services.AddSingleton<CombatStartOperationStore>();
builder.Services.AddSingleton<NpcCombatTurnDriver>();
builder.Services.AddSingleton<ICombatContinuationCoordinator, CombatContinuationCoordinator>();
builder.Services.AddSingleton<ICombatEncounterStartCoordinator, CombatEncounterStartCoordinator>();
builder.Services.AddSingleton<IPlayerCombatIntentCoordinator, PlayerCombatIntentCoordinator>();
builder.Services.AddSingleton<RoomMutationDeliveryGate>();
builder.Services.AddSingleton<IPlayerSessionStore, InMemoryPlayerSessionStore>();
builder.Services.AddSingleton<IInviteCodeGenerator, RandomInviteCodeGenerator>();
builder.Services.AddSingleton<IInviteCodeRegistry, InMemoryInviteCodeRegistry>();
builder.Services.AddSingleton<IPlayerConnectionRegistry, InMemoryPlayerConnectionRegistry>();
builder.Services.AddSingleton<IRoomRealtimeNotifier, SignalRRoomRealtimeNotifier>();
builder.Services.AddSingleton<IGameRealtimeNotifier, SignalRGameRealtimeNotifier>();

builder.Services.AddSingleton<NarrativeChangeNotifier>();
builder.Services.AddSingleton<AiNarrativeRuntimeOrchestrator>(services => new AiNarrativeRuntimeOrchestrator(
    services.GetRequiredService<IRoomStore>(),
    services.GetRequiredService<IGameStateStore>(),
    services.GetRequiredService<RoomMutationDeliveryGate>(),
    completionExecutor: null,
    credentials: services.GetRequiredService<IRoomCredentialStore>(),
    gateway: services.GetRequiredService<IAiCompletionGateway>(),
    sessions: services.GetRequiredService<IPlayerSessionStore>(),
    notifier: services.GetRequiredService<NarrativeChangeNotifier>()));
builder.Services.AddSingleton<IAiNarrativeRuntimeOrchestrator>(services =>
    services.GetRequiredService<AiNarrativeRuntimeOrchestrator>());

builder.Services.AddSingleton<Coc7RollTicketService>();
builder.Services.AddSingleton<ICoc7RollTicketService>(services => services.GetRequiredService<Coc7RollTicketService>());
builder.Services.AddSingleton<Coc7CharacterCreationService>();
builder.Services.AddSingleton<ICoc7CharacterCreationService>(services => services.GetRequiredService<Coc7CharacterCreationService>());
builder.Services.AddSingleton<RoomCharacterSheetStore>();
builder.Services.AddSingleton<RoomScenarioCatalog>();
builder.Services.AddSingleton<MemberRecoveryProofs>();
builder.Services.AddSingleton<CampaignCheckpointRuntime>();
builder.Services.AddSingleton<CampaignResumeRuntime>();
builder.Services.AddConfiguredCampaignPersistence(builder.Configuration);

var app = builder.Build();

if (app.Services.GetService<ICampaignCheckpointRepository>() is { } checkpoints)
{
    var initialized = await checkpoints.InitializeAsync();
    if (!initialized.IsSuccess)
    {
        throw new InvalidOperationException(initialized.ErrorCode);
    }
}

app.MapGet("/health", () => Results.Json(new { status = "ok" }));
app.MapRoomEndpoints();
app.MapGameEndpoints();
app.MapNarrativeEndpoints();
app.MapCharacterRoomEndpoints();
app.MapScenarioRoomEndpoints();
app.MapCampaignCheckpointEndpoints();
app.MapHub<RoomHub>("/hubs/room");

app.Run();

public partial class Program;
