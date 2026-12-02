# Phase 3I — Browser playability acceptance (2026-12-02)

Baseline: Phase 3H `bfbe58daeb7f47db25fea3e85707f2a385330f46`, remote CI 46823459920 completed successfully. Browser acceptance executed on authorized local Windows device with existing Playwright and installed Chrome, three isolated browser contexts (Host, Alice, Bob). No project dependency or production server source changes.

## Executed browser scenarios

Production server (127.0.0.1:5088) and Vite UI (127.0.0.1:5188), real HTTP and SignalR, no configured API key:
1. Create/join and three-player live roster.
2. Ready state broadcast.
3. Host initializes shared game and each browser loads narrative state.
4. Private investigation attempt is visible only to its owner.
5. Shared scene travel to loading bay.
6. Multi-player action count synchronizes; duplicate action disabled; non-host cannot generate; missing credential disables generation and now shows guidance.
7. Browser reload restores room session and action batch.
8. Host closes room; all three return to home.

Isolated local test host (5089/5189) replaces only completion gateway with deterministic synthetic fixture in a temporary clone without Git remote. Real HTTP, game logic, SignalR, Vue and browser flows retained; no real model API:
1. Save synthetic credential through UI.
2. Generate and observe pending notification on another browser.
3. Same fixture narration appears on all three browsers; batch resets.
4. Reload restores in-memory history.
5. Second round appends ordered history.
6. Start combat after choosing encounter and investigators; narrative action input disabled, history retained. Host closure also confirmed.

Initial fixture script timed out because it attempted to select investigators before selecting an encounter. Corrected test sequencing; no product logic or test gate weakened. Both browser scripts passed again after UI patch, with no page exceptions. Real-provider smoke test, multi-device external network, persistent save/load and long campaign testing remain outside this verified scope.

## UI changes

Replace outdated Phase 2B banner with Multiplayer / AI Keeper. Clarify public action text is sent to AI and may appear in public narration; raw submitted actions are not directly listed to other viewers. Provide Host guidance for disabled generation (active combat, missing key, empty batch, or unavailable). Preserve server canGenerate authority and all existing controls. One new component regression test.

Final actual verification: server 1012/1012 (unchanged server source), client 118/118, TypeScript/Vite production build PASS, both browser suites PASS (8 + 6 scenarios), protected scope unchanged and original 595b 44-file manifest unchanged. Existing Phase 3H single-player offline/format evidence retained because affected files are strictly client UI/test/docs.

Evidence retained locally under %LOCALAPPDATA%/trpg-phase3h-browser-runs/: production-browser-final.txt, fixture-browser-ui-final.txt, browser-gate.txt, ui-regression.txt, server-regression.txt, 01-lobby.png through 07-combat-history.png, local browser scripts. Screenshots/logs/test-only clone and synthetic credential are not committed. Real provider API has not been invoked. Remote CI for this UI correction must be checked separately.
