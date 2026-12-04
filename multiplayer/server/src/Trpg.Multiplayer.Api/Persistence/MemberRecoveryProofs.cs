using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Trpg.Multiplayer.Api.Persistence;

internal sealed class MemberRecoveryProofs
{
    private readonly ConcurrentDictionary<(Guid RoomId, Guid PlayerId), string> verifiers = new();

    internal string Issue(Guid roomId, Guid playerId)
    {
        var proof = Generate(roomId, playerId);
        verifiers[(roomId, playerId)] = Verifier(proof);
        return proof;
    }

    internal string? Get(Guid roomId, Guid playerId) => verifiers.GetValueOrDefault((roomId, playerId));

    internal void Set(Guid roomId, Guid playerId, string verifier) => verifiers[(roomId, playerId)] = verifier;

    internal void Remove(Guid roomId, Guid playerId) => verifiers.TryRemove((roomId, playerId), out _);

    internal static string Generate(Guid roomId, Guid playerId) =>
        $"{roomId:N}.{playerId:N}.{Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant()}";

    internal static string Verifier(string proof) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(proof))).ToLowerInvariant();

    internal static bool TryReadIdentity(string? proof, out Guid roomId, out Guid playerId)
    {
        roomId = Guid.Empty;
        playerId = Guid.Empty;
        return proof is { Length: 130 } && proof[32] == '.' && proof[65] == '.'
            && Guid.TryParseExact(proof.AsSpan(0, 32), "N", out roomId) && roomId != Guid.Empty
            && Guid.TryParseExact(proof.AsSpan(33, 32), "N", out playerId) && playerId != Guid.Empty
            && CheckpointValidator.IsLowercaseHexSha256(proof[66..]);
    }

    internal static bool Matches(string proof, string? verifier) =>
        CheckpointValidator.IsLowercaseHexSha256(verifier)
        && CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.ASCII.GetBytes(proof)), Convert.FromHexString(verifier!));
}
