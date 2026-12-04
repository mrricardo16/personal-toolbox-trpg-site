export const playerSessionStorageKey = 'trpg-multiplayer:player-session';

export interface PlayerSession {
  roomId: string;
  playerId: string;
  playerSessionToken: string;
}

export function savePlayerSession(session: PlayerSession): boolean {
  try {
    sessionStorage.setItem(playerSessionStorageKey, JSON.stringify(session));
    return true;
  } catch {
    // The in-memory App session remains usable when browser storage is blocked.
    return false;
  }
}

export function restorePlayerSession(): PlayerSession | null {
  let raw: string | null = null;
  try {
    raw = sessionStorage.getItem(playerSessionStorageKey);
  } catch {
    return null;
  }
  if (!raw) {
    return null;
  }

  try {
    const parsed = JSON.parse(raw) as Partial<PlayerSession>;
    if (typeof parsed.roomId !== 'string'
      || typeof parsed.playerId !== 'string'
      || typeof parsed.playerSessionToken !== 'string'
      || !parsed.roomId
      || !parsed.playerId
      || !parsed.playerSessionToken) {
      return null;
    }

    return {
      roomId: parsed.roomId,
      playerId: parsed.playerId,
      playerSessionToken: parsed.playerSessionToken,
    };
  } catch {
    return null;
  }
}

export function clearPlayerSession(): void {
  try {
    sessionStorage.removeItem(playerSessionStorageKey);
  } catch {
    // Clearing is best effort; no secret is written to another storage layer.
  }
}
