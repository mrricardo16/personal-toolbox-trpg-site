import fs from 'node:fs';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { spawn, spawnSync } from 'node:child_process';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);

export const DEFAULT_PLAYWRIGHT_PATH = 'E:/automated-testing/node_modules/playwright';
export const DEFAULT_CHROME_PATH = 'C:/Program Files/Google/Chrome/Application/chrome.exe';

export function resolveRepoRoot() {
  // multiplayer/browser-tests/phase5c/lib -> repo root (4 levels up)
  return path.resolve(__dirname, '..', '..', '..', '..');
}

export function resolvePhase5cDir() {
  return path.resolve(__dirname, '..');
}

export function parseCliArgs(argv) {
  const args = {
    lane: 'all', // all | production | fixture
    playwrightPath: process.env.PLAYWRIGHT_PATH || DEFAULT_PLAYWRIGHT_PATH,
    chromePath: process.env.CHROME_PATH || DEFAULT_CHROME_PATH,
    outDir: '',
    headed: false,
    keepTemp: false,
    fixtureDelayMs: 1200,
    help: false,
  };

  for (let i = 0; i < argv.length; i += 1) {
    const token = argv[i];
    const next = () => {
      if (i + 1 >= argv.length) {
        throw new Error(`Missing value for argument: ${token}`);
      }
      i += 1;
      return argv[i];
    };

    switch (token) {
      case '--lane':
        args.lane = next();
        break;
      case '--playwright-path':
        args.playwrightPath = next();
        break;
      case '--chrome-path':
        args.chromePath = next();
        break;
      case '--out-dir':
        args.outDir = next();
        break;
      case '--fixture-delay-ms': {
        const parsed = Number.parseInt(next(), 10);
        if (!Number.isFinite(parsed) || parsed < 0 || parsed > 10000) {
          throw new Error('--fixture-delay-ms must be an integer between 0 and 10000.');
        }
        args.fixtureDelayMs = parsed;
        break;
      }
      case '--headed':
        args.headed = true;
        break;
      case '--keep-temp':
        args.keepTemp = true;
        break;
      case '--help':
      case '-h':
        args.help = true;
        break;
      default:
        throw new Error(`Unknown argument: ${token}`);
    }
  }

  if (!['all', 'production', 'fixture'].includes(args.lane)) {
    throw new Error(`Invalid --lane value "${args.lane}". Expected: all | production | fixture.`);
  }

  return args;
}

export function makeTimestamp() {
  const now = new Date();
  const pad = (n) => String(n).padStart(2, '0');
  return [
    now.getFullYear(),
    pad(now.getMonth() + 1),
    pad(now.getDate()),
    '-',
    pad(now.getHours()),
    pad(now.getMinutes()),
    pad(now.getSeconds()),
  ].join('');
}

export function getFreePort(host = '127.0.0.1') {
  return new Promise((resolve, reject) => {
    const server = net.createServer();
    server.unref();
    server.on('error', reject);
    server.listen(0, host, () => {
      const address = server.address();
      if (!address || typeof address === 'string') {
        server.close(() => reject(new Error('Failed to allocate loopback port.')));
        return;
      }
      const { port } = address;
      server.close((err) => {
        if (err) reject(err);
        else resolve(port);
      });
    });
  });
}

export function loadPlaywright(playwrightPath) {
  const resolved = path.resolve(playwrightPath);
  if (!fs.existsSync(resolved)) {
    throw new Error(`Playwright module path does not exist: ${resolved}`);
  }
  const req = createRequire(import.meta.url);
  return req(resolved);
}

export class Redactor {
  constructor() {
    this._secrets = new Set();
  }

  register(secret) {
    if (typeof secret === 'string' && secret.trim().length >= 4) {
      this._secrets.add(secret);
    }
  }

  sanitize(text) {
    let output = String(text ?? '');
    for (const secret of this._secrets) {
      if (output.includes(secret)) {
        output = output.split(secret).join('[REDACTED]');
      }
    }
    // Redact any 3-segment hex recovery proof or Bearer token pattern defensively.
    output = output.replace(/\b[0-9a-f]{32}\.[0-9a-f]{32}\.[0-9a-f]{64}\b/gi, '[REDACTED_RECOVERY_PROOF]');
    output = output.replace(/Bearer\s+[A-Za-z0-9._~+/=-]{12,}/gi, 'Bearer [REDACTED_TOKEN]');
    return output;
  }
}

export class AssertionRecorder {
  constructor(redactor) {
    this.redactor = redactor;
    this.records = [];
  }

  record(lane, id, description, passed, details = '') {
    const safeDetails = this.redactor.sanitize(details);
    const entry = {
      lane,
      id,
      description,
      passed: Boolean(passed),
      ...(safeDetails ? { details: safeDetails } : {}),
    };
    this.records.push(entry);
    const tag = entry.passed ? 'PASS' : 'FAIL';
    const suffix = safeDetails ? ` (${safeDetails})` : '';
    console.log(`[${lane}] [${tag}] ${id}: ${description}${suffix}`);
    return entry;
  }

  assert(lane, id, description, condition, details = '') {
    const ok = Boolean(condition);
    this.record(lane, id, description, ok, details);
    if (!ok) {
      throw new Error(`Assertion failed [${lane}/${id}] ${description}${details ? `: ${this.redactor.sanitize(details)}` : ''}`);
    }
  }

  summary() {
    const passed = this.records.filter((r) => r.passed).length;
    const failed = this.records.filter((r) => !r.passed).length;
    return { total: this.records.length, passed, failed };
  }
}

export class ManagedProcessRegistry {
  constructor(redactor) {
    this.redactor = redactor;
    this._children = new Map(); // pid -> { name, child, exited }
  }

  spawnManaged(name, command, args, options = {}) {
    const child = spawn(command, args, {
      stdio: ['ignore', 'pipe', 'pipe'],
      windowsHide: true,
      ...options,
    });

    const entry = {
      name,
      child,
      pid: child.pid,
      exited: false,
      exitCode: null,
      logs: [],
    };

    const capture = (chunk, stream) => {
      const lines = this.redactor.sanitize(chunk.toString('utf8')).split(/\r?\n/);
      for (const line of lines) {
        if (!line.trim()) continue;
        entry.logs.push(`[${stream}] ${line}`);
        if (entry.logs.length > 200) {
          entry.logs.shift();
        }
      }
    };

    child.stdout?.on('data', (chunk) => capture(chunk, 'out'));
    child.stderr?.on('data', (chunk) => capture(chunk, 'err'));
    child.on('exit', (code) => {
      entry.exited = true;
      entry.exitCode = code;
    });

    if (entry.pid) {
      this._children.set(entry.pid, entry);
    }
    return entry;
  }

  async stopProcess(entry) {
    if (!entry || !entry.pid) return;
    if (!entry.exited) {
      killPidTree(entry.pid, entry.child);
      const deadline = Date.now() + 5000;
      while (!entry.exited && Date.now() < deadline) {
        await sleep(100);
      }
    }
    this._children.delete(entry.pid);
  }

  async stopAll() {
    const entries = [...this._children.values()].reverse();
    for (const entry of entries) {
      await this.stopProcess(entry);
    }
  }
}

function killPidTree(pid, child) {
  if (!Number.isInteger(pid) || pid <= 0) return;
  if (process.platform === 'win32') {
    spawnSync('taskkill', ['/PID', String(pid), '/T', '/F'], {
      stdio: 'ignore',
      windowsHide: true,
    });
    return;
  }
  try {
    child?.kill('SIGTERM');
  } catch {
    // Process may have already exited.
  }
}

export function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

export async function waitForHttpReady(url, { timeoutMs = 30_000, expectJsonOk = false, procEntry = null } = {}) {
  const deadline = Date.now() + timeoutMs;
  let lastError = 'not ready';
  while (Date.now() < deadline) {
    if (procEntry?.exited) {
      const tail = (procEntry.logs || []).slice(-20).join('\n');
      throw new Error(`Owned process "${procEntry.name}" exited prematurely (code=${procEntry.exitCode}).\n${tail}`);
    }
    try {
      const res = await fetch(url, { method: 'GET', signal: AbortSignal.timeout(2000) });
      if (res.ok) {
        if (!expectJsonOk) return;
        const body = await res.json();
        if (body && body.status === 'ok') return;
        lastError = `unexpected health payload`;
      } else {
        lastError = `HTTP ${res.status}`;
      }
    } catch (err) {
      lastError = err instanceof Error ? err.message : String(err);
    }
    await sleep(250);
  }
  const tail = (procEntry?.logs || []).slice(-20).join('\n');
  throw new Error(`Timed out waiting for ${url} (${lastError}).\n${tail}`);
}

export async function startProductionKestrel({ repoRoot, apiPort, sqlitePath, registry }) {
  const apiProjectDir = path.join(repoRoot, 'multiplayer', 'server', 'src', 'Trpg.Multiplayer.Api');
  const existingDll = path.join(apiProjectDir, 'bin', 'Debug', 'net8.0', 'Trpg.Multiplayer.Api.dll');
  const env = {
    ...process.env,
    ASPNETCORE_URLS: `http://127.0.0.1:${apiPort}`,
    ASPNETCORE_ENVIRONMENT: 'Production',
    CampaignPersistence__DatabasePath: sqlitePath,
    DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER: '1',
    MSBUILDDISABLENODEREUSE: '1',
  };

  let entry;
  if (fs.existsSync(existingDll)) {
    entry = registry.spawnManaged('kestrel-production', 'dotnet', [existingDll], {
      cwd: apiProjectDir,
      env,
    });
  } else {
    const csproj = path.join(apiProjectDir, 'Trpg.Multiplayer.Api.csproj');
    entry = registry.spawnManaged(
      'kestrel-production',
      'dotnet',
      ['run', '--no-restore', '--project', csproj, '--no-launch-profile'],
      { cwd: apiProjectDir, env },
    );
  }

  await waitForHttpReady(`http://127.0.0.1:${apiPort}/health`, {
    timeoutMs: 45_000,
    expectJsonOk: true,
    procEntry: entry,
  });
  return entry;
}

export async function startKestrelFromDll({ name, dllPath, cwd, apiPort, sqlitePath, extraEnv = {}, registry }) {
  const env = {
    ...process.env,
    ASPNETCORE_URLS: `http://127.0.0.1:${apiPort}`,
    ASPNETCORE_ENVIRONMENT: 'Production',
    CampaignPersistence__DatabasePath: sqlitePath,
    DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER: '1',
    MSBUILDDISABLENODEREUSE: '1',
    ...extraEnv,
  };

  const entry = registry.spawnManaged(name, 'dotnet', [dllPath], { cwd, env });
  await waitForHttpReady(`http://127.0.0.1:${apiPort}/health`, {
    timeoutMs: 30_000,
    expectJsonOk: true,
    procEntry: entry,
  });
  return entry;
}

export async function startVite({ repoRoot, vitePort, apiPort, registry }) {
  const clientDir = path.join(repoRoot, 'multiplayer', 'client');
  const viteBin = path.join(clientDir, 'node_modules', 'vite', 'bin', 'vite.js');
  if (!fs.existsSync(viteBin)) {
    throw new Error(`Existing Vite binary not found: ${viteBin}`);
  }

  const env = {
    ...process.env,
    VITE_SERVER_ORIGIN: `http://127.0.0.1:${apiPort}`,
  };

  const entry = registry.spawnManaged(
    'vite-dev',
    process.execPath,
    [viteBin, '--host', '127.0.0.1', '--port', String(vitePort), '--strictPort'],
    { cwd: clientDir, env },
  );

  await waitForHttpReady(`http://127.0.0.1:${vitePort}/`, {
    timeoutMs: 30_000,
    expectJsonOk: false,
    procEntry: entry,
  });
  return entry;
}

function copyDirectoryExcluding(srcDir, dstDir, excludedNames) {
  fs.mkdirSync(dstDir, { recursive: true });
  for (const item of fs.readdirSync(srcDir, { withFileTypes: true })) {
    if (excludedNames.has(item.name)) continue;
    const srcPath = path.join(srcDir, item.name);
    const dstPath = path.join(dstDir, item.name);
    if (item.isDirectory()) {
      copyDirectoryExcluding(srcPath, dstPath, excludedNames);
    } else if (item.isFile()) {
      fs.copyFileSync(srcPath, dstPath);
    }
  }
}

export function prepareIsolatedFixtureServer({ repoRoot, tempRoot }) {
  // Ensure tempRoot is strictly outside repoRoot.
  const normalizedRepo = path.resolve(repoRoot).toLowerCase();
  const normalizedTemp = path.resolve(tempRoot).toLowerCase();
  if (normalizedTemp === normalizedRepo || normalizedTemp.startsWith(normalizedRepo + path.sep)) {
    throw new Error(`Isolated fixture server directory must live outside repo root: ${tempRoot}`);
  }

  const srcApiDir = path.join(repoRoot, 'multiplayer', 'server', 'src', 'Trpg.Multiplayer.Api');
  const dstApiDir = path.join(tempRoot, 'Trpg.Multiplayer.Api');
  copyDirectoryExcluding(srcApiDir, dstApiDir, new Set(['bin', 'obj', '.git']));

  const gatewayTemplate = path.join(resolvePhase5cDir(), 'fixture', 'Phase5CDeterministicFixtureGateway.cs');
  const dstGatewayPath = path.join(dstApiDir, 'Ai', 'Gateway', 'Phase5CDeterministicFixtureGateway.cs');
  fs.copyFileSync(gatewayTemplate, dstGatewayPath);

  // Patch ONLY IAiCompletionGateway registration in the disposable copy's Program.cs.
  const programPath = path.join(dstApiDir, 'Program.cs');
  const originalProgram = fs.readFileSync(programPath, 'utf8');
  const anchor = 'builder.Services.AddSecureAiTransport();';
  if (!originalProgram.includes(anchor)) {
    throw new Error('Could not locate AddSecureAiTransport() anchor in isolated Program.cs copy.');
  }

  const usingLine = 'using Microsoft.Extensions.DependencyInjection.Extensions;';
  const replacement = [
    anchor,
    'builder.Services.RemoveAll<IAiCompletionGateway>();',
    'builder.Services.AddSingleton<IAiCompletionGateway, Phase5CDeterministicFixtureGateway>();',
  ].join('\n');

  let patchedProgram = originalProgram.replace(anchor, replacement);
  if (!patchedProgram.includes(usingLine)) {
    patchedProgram = `${usingLine}\n${patchedProgram}`;
  }
  fs.writeFileSync(programPath, patchedProgram, 'utf8');

  const csprojPath = path.join(dstApiDir, 'Trpg.Multiplayer.Api.csproj');
  const buildResult = spawnSync(
    'dotnet',
    [
      'build',
      csprojPath,
      '--nologo',
      '-v:minimal',
      '-m:1',
      '/nodeReuse:false',
      '-p:RestoreIgnoreFailedSources=true',
    ],
    {
      cwd: dstApiDir,
      encoding: 'utf8',
      windowsHide: true,
      timeout: 120_000,
      env: {
        ...process.env,
        DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER: '1',
        DOTNET_SKIP_FIRST_TIME_EXPERIENCE: '1',
        MSBUILDDISABLENODEREUSE: '1',
      },
    },
  );

  if (buildResult.status !== 0) {
    const detail = [buildResult.stdout, buildResult.stderr].filter(Boolean).join('\n').trim();
    throw new Error(`Isolated fixture server build failed (exit=${buildResult.status}):\n${detail}`);
  }

  const dllPath = path.join(dstApiDir, 'bin', 'Debug', 'net8.0', 'Trpg.Multiplayer.Api.dll');
  if (!fs.existsSync(dllPath)) {
    throw new Error(`Isolated fixture server DLL not found after build: ${dllPath}`);
  }

  return { dstApiDir, dllPath };
}

export async function captureSafeScreenshot(page, screenshotPath) {
  const safety = await page.evaluate(() => {
    const proofCard = document.querySelector('[data-testid="recovery-proof-card"]');
    const proofValue = document.querySelector('[data-testid="recovery-proof-value"]');
    const resumeProofInput = document.querySelector('#recovery-proof');
    const aiKeyInput = document.querySelector('#ai-key');

    const isVisible = (el) => {
      if (!el) return false;
      const rect = el.getBoundingClientRect();
      const style = window.getComputedStyle(el);
      return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';
    };

    return {
      proofCardVisible: isVisible(proofCard),
      proofValueVisible: isVisible(proofValue),
      resumeProofNonEmpty: Boolean(resumeProofInput && 'value' in resumeProofInput && String(resumeProofInput.value).length > 0),
      aiKeyNonEmpty: Boolean(aiKeyInput && 'value' in aiKeyInput && String(aiKeyInput.value).length > 0),
    };
  });

  if (safety.proofCardVisible || safety.proofValueVisible || safety.resumeProofNonEmpty || safety.aiKeyNonEmpty) {
    throw new Error(
      `Refused to capture screenshot "${path.basename(screenshotPath)}" because recovery proof or credential input is present/visible (${JSON.stringify(safety)}).`,
    );
  }

  fs.mkdirSync(path.dirname(screenshotPath), { recursive: true });
  await page.screenshot({ path: screenshotPath, fullPage: true });
}

export function safeRemoveDir(dirPath) {
  if (!dirPath) return;
  try {
    fs.rmSync(dirPath, { recursive: true, force: true, maxRetries: 3, retryDelay: 200 });
  } catch {
    // Best-effort temp cleanup.
  }
}

export function createTempWorkDir(prefix) {
  return fs.mkdtempSync(path.join(os.tmpdir(), prefix));
}
