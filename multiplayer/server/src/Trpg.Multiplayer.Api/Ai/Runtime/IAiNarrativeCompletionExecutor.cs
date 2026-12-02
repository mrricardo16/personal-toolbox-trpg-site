using Trpg.Multiplayer.Api.Ai.Context;
using Trpg.Multiplayer.Api.Ai.Gateway;

namespace Trpg.Multiplayer.Api.Ai.Runtime;

/// <summary>
/// Fakeable completion execution boundary used by <see cref="AiNarrativeRuntimeOrchestrator"/>.
/// Production wiring (deferred to parent integration) maps this abstraction to room AI configuration,
/// ephemeral room credentials, and connection-protected <see cref="IAiCompletionGateway"/> execution.
/// Unit tests inject deterministic fakes with zero external service access.
/// </summary>
internal interface IAiNarrativeCompletionExecutor
{
    Task<AiCompletionResult> ExecuteAsync(
        Guid roomId,
        AiNarrativeContext context,
        CancellationToken cancellationToken);
}
