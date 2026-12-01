namespace Trpg.Multiplayer.Api.Gameplay;

internal sealed class CommittedCombatTransitionException(
    MultiplayerGameState state,
    Exception innerException) : Exception("Combat transition committed but its response or publication failed.", innerException)
{
    public MultiplayerGameState State { get; } = state;
}
