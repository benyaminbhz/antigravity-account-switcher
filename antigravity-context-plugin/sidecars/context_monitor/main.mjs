import http from 'node:http';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const SETTINGS_DIR = path.join(os.homedir(), '.gemini', 'accounts');
const SETTINGS_PATH = path.join(SETTINGS_DIR, 'settings.json');
const HEARTBEAT_PATH = path.join(SETTINGS_DIR, 'sidecar-heartbeat.json');
const DAEMON_DIR = path.join(os.homedir(), '.gemini', 'antigravity', 'daemon');

const DEFAULT_SETTINGS = {
  ContextMonitorEnabled: true,
  FloatingHudVisible: false,
  HudLeft: -1,
  HudTop: -1,
  SelectedCascadeId: '',
  AutoFollowConversation: true,
  InAppOverlayMode: true,
  AutoCompactEnabled: false,
  AutoCompactMode: 'pct',
  AutoCompactThresholdPct: 60,
  AutoCompactThresholdTokens: 250000,
  ThemeBase: 'dark',
  LastAutoCompactByCascade: {}
};

// Incremental per-cascade cache of user-input tasks: cascadeId -> { fetchedCount, userTasks: [{ stepIndex, title }] }
const stepCache = new Map();

function readSettings() {
  try {
    if (!fs.existsSync(SETTINGS_PATH)) return { ...DEFAULT_SETTINGS, LastAutoCompactByCascade: {} };
    const raw = fs.readFileSync(SETTINGS_PATH, 'utf8').replace(/^\uFEFF/, '');
    const parsed = JSON.parse(raw);
    return {
      ...DEFAULT_SETTINGS,
      ...parsed,
      LastAutoCompactByCascade: {
        ...(DEFAULT_SETTINGS.LastAutoCompactByCascade),
        ...(parsed && typeof parsed.LastAutoCompactByCascade === 'object' && parsed.LastAutoCompactByCascade ? parsed.LastAutoCompactByCascade : {})
      }
    };
  } catch {
    return { ...DEFAULT_SETTINGS, LastAutoCompactByCascade: {} };
  }
}

function writeSettings(next) {
  try {
    if (!fs.existsSync(SETTINGS_DIR)) fs.mkdirSync(SETTINGS_DIR, { recursive: true });
    const tmp = `${SETTINGS_PATH}.tmp.${process.pid}`;
    fs.writeFileSync(tmp, JSON.stringify(next, null, 2), 'utf8');
    fs.renameSync(tmp, SETTINGS_PATH);
  } catch {}
}

function writeHeartbeat(cascadeId) {
  try {
    if (!fs.existsSync(SETTINGS_DIR)) fs.mkdirSync(SETTINGS_DIR, { recursive: true });
    const tmp = `${HEARTBEAT_PATH}.tmp.${process.pid}`;
    fs.writeFileSync(tmp, JSON.stringify({ lastPollMs: Date.now(), cascadeId: cascadeId || '' }), 'utf8');
    fs.renameSync(tmp, HEARTBEAT_PATH);
  } catch {}
}

function updateSettings(patch) {
  const cur = readSettings();
  const next = { ...cur };
  if (typeof patch.AutoCompactEnabled === 'boolean') next.AutoCompactEnabled = patch.AutoCompactEnabled;
  if (patch.AutoCompactMode === 'pct' || patch.AutoCompactMode === 'tokens') next.AutoCompactMode = patch.AutoCompactMode;
  if (Number.isFinite(Number(patch.AutoCompactThresholdPct))) {
    next.AutoCompactThresholdPct = Math.max(15, Math.min(95, Math.round(Number(patch.AutoCompactThresholdPct))));
  }
  if (Number.isFinite(Number(patch.AutoCompactThresholdTokens))) {
    next.AutoCompactThresholdTokens = Math.max(25000, Math.min(950000, Math.round(Number(patch.AutoCompactThresholdTokens))));
  }
  if (typeof patch.AutoFollowConversation === 'boolean') next.AutoFollowConversation = patch.AutoFollowConversation;
  if (typeof patch.SelectedCascadeId === 'string') next.SelectedCascadeId = patch.SelectedCascadeId;
  if (patch.ThemeBase === 'dark' || patch.ThemeBase === 'light') next.ThemeBase = patch.ThemeBase;
  writeSettings(next);
  return next;
}

function discoverLs() {
  const envAddr = process.env.ANTIGRAVITY_LS_ADDRESS || '';
  const envCsrf = process.env.ANTIGRAVITY_CSRF_TOKEN || '';
  if (envAddr && envCsrf) {
    const parts = envAddr.split(':');
    const port = Number(parts[parts.length - 1]) || 0;
    if (port > 0) return { port, csrf: envCsrf };
  }
  try {
    if (!fs.existsSync(DAEMON_DIR)) return null;
    const files = fs.readdirSync(DAEMON_DIR)
      .filter(f => /^hub_.*\.json$/i.test(f))
      .map(f => ({ p: path.join(DAEMON_DIR, f), t: fs.statSync(path.join(DAEMON_DIR, f)).mtimeMs }))
      .sort((a, b) => b.t - a.t);
    for (const f of files) {
      try {
        const d = JSON.parse(fs.readFileSync(f.p, 'utf8').replace(/^\uFEFF/, ''));
        if (d.httpPort && d.csrfToken && d.pid) {
          try {
            process.kill(d.pid, 0);
            return { port: d.httpPort, csrf: d.csrfToken };
          } catch {}
        }
      } catch {}
    }
  } catch {}
  return null;
}

function lsRpc(ls, method, body) {
  return new Promise((resolve, reject) => {
    const payload = Buffer.from(JSON.stringify(body || {}), 'utf8');
    const req = http.request({
      hostname: '127.0.0.1',
      port: ls.port,
      path: `/exa.language_server_pb.LanguageServerService/${method}`,
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        'Connect-Protocol-Version': '1',
        'x-codeium-csrf-token': ls.csrf,
        'Content-Length': payload.length
      }
    }, res => {
      const chunks = [];
      res.on('data', c => chunks.push(c));
      res.on('end', () => {
        const txt = Buffer.concat(chunks).toString('utf8');
        if (res.statusCode < 200 || res.statusCode >= 300) {
          return reject(new Error(`LS HTTP ${res.statusCode}: ${txt.slice(0, 200)}`));
        }
        try {
          resolve(txt ? JSON.parse(txt) : {});
        } catch (e) {
          reject(e);
        }
      });
    });
    req.on('error', reject);
    req.setTimeout(8000, () => req.destroy(new Error('LS timeout')));
    req.write(payload);
    req.end();
  });
}

function cleanUserPromptText(step) {
  const ui = step && step.userInput;
  if (!ui) return '';
  let raw = '';
  if (typeof ui.userResponse === 'string' && ui.userResponse.trim()) {
    raw = ui.userResponse;
  } else if (Array.isArray(ui.items)) {
    raw = ui.items.map(it => (it && typeof it.text === 'string' ? it.text : '')).filter(Boolean).join(' ');
  }
  if (!raw) return '';
  const m = raw.match(/<USER_REQUEST>\s*([\s\S]*?)\s*<\/USER_REQUEST>/i);
  if (m && m[1]) raw = m[1];
  raw = raw
    .replace(/<CONTEXT_SUMMARY>[\s\S]*?<\/CONTEXT_SUMMARY>/gi, '')
    .replace(/<ADDITIONAL_METADATA>[\s\S]*?<\/ADDITIONAL_METADATA>/gi, '')
    .replace(/<SYSTEM_MESSAGE>[\s\S]*?<\/SYSTEM_MESSAGE>/gi, '')
    .trim();
  const firstLine = (raw.split(/\r?\n/).map(s => s.trim()).find(Boolean) || '').replace(/\s+/g, ' ');
  return firstLine.length > 72 ? firstLine.slice(0, 69) + '...' : firstLine;
}

async function getIncrementalUserTasks(ls, cascadeId, totalSteps) {
  let cache = stepCache.get(cascadeId);
  if (!cache || totalSteps < cache.fetchedCount) {
    cache = { fetchedCount: 0, userTasks: [] };
    stepCache.set(cascadeId, cache);
  }
  if (totalSteps > cache.fetchedCount) {
    let offset = cache.fetchedCount;
    let safety = 0;
    while (offset < totalSteps && safety < 20) {
      safety++;
      const res = await lsRpc(ls, 'GetCascadeTrajectorySteps', {
        cascadeId,
        stepOffset: offset
      });
      const steps = Array.isArray(res.steps) ? res.steps : [];
      if (steps.length === 0) break;
      for (let i = 0; i < steps.length; i++) {
        const s = steps[i];
        const absIdx = offset + i;
        if (s && s.type === 'CORTEX_STEP_TYPE_USER_INPUT') {
          const title = cleanUserPromptText(s);
          if (title) {
            cache.userTasks.push({ stepIndex: absIdx, title });
          }
        }
      }
      offset += steps.length;
      cache.fetchedCount = offset;
      if (steps.length < 50 && offset < totalSteps) break;
    }
  }
  return cache.userTasks;
}

function buildPerTaskBreakdown(userTasks, generatorMetadata) {
  const calls = [];
  for (const g of generatorMetadata || []) {
    const cm = g && g.chatModel;
    const u = cm && cm.usage;
    if (!u) continue;
    const indices = Array.isArray(g.stepIndices) && g.stepIndices.length > 0 ? g.stepIndices : [0];
    const stepIdx = Number(indices[0]) || 0;
    const inp = Number(u.inputTokens) || 0;
    const cache = Number(u.cacheReadTokens) || 0;
    const out = Number(u.outputTokens) || 0;
    calls.push({
      stepIdx,
      inputTokens: inp,
      cacheReadTokens: cache,
      outputTokens: out,
      totalContext: inp + cache + out
    });
  }
  if (calls.length === 0) return [];

  const tasksSource = userTasks.length > 0
    ? userTasks
    : [{ stepIndex: 0, title: 'Current Conversation' }];

  const result = [];
  let prevEndContext = 0;

  for (let i = 0; i < tasksSource.length; i++) {
    const t = tasksSource[i];
    const minStep = i === 0 ? 0 : t.stepIndex;
    const maxStep = i + 1 < tasksSource.length ? tasksSource[i + 1].stepIndex : Number.MAX_SAFE_INTEGER;
    const matched = calls.filter(c => c.stepIdx >= minStep && c.stepIdx < maxStep);
    if (matched.length === 0) continue;

    let sumIn = 0;
    let sumOut = 0;
    let sumCache = 0;
    for (const c of matched) {
      sumIn += c.inputTokens;
      sumOut += c.outputTokens;
      sumCache += c.cacheReadTokens;
    }
    const endContext = matched[matched.length - 1].totalContext;
    const contextDelta = endContext - prevEndContext;
    prevEndContext = endContext;

    result.push({
      taskNumber: i + 1,
      title: t.title,
      callCount: matched.length,
      freshInputTokens: sumIn,
      outputTokens: sumOut,
      cacheReadTokens: sumCache,
      newTokensUsed: sumIn + sumOut,
      endContextTokens: endContext,
      contextDeltaTokens: contextDelta
    });
  }
  return result.reverse();
}

async function triggerCompactRpc(ls, cascadeId) {
  if (!ls || !cascadeId) return { ok: false, error: 'No active conversation' };
  try {
    await lsRpc(ls, 'SendUserCascadeMessage', {
      cascadeId,
      items: [{ item: { slashCommand: { info: { name: 'compact', type: 1 }, argumentValues: {} } } }]
    });
    return { ok: true };
  } catch (e1) {
    try {
      await lsRpc(ls, 'SendUserCascadeMessage', {
        cascadeId,
        items: [{ item: { text: '/compact' } }]
      });
      return { ok: true };
    } catch (e2) {
      return { ok: false, error: e1.message || e2.message };
    }
  }
}

async function evaluateAutoCompactIfNeeded(ls, telemetry) {
  const settings = readSettings();
  if (!settings.AutoCompactEnabled) return null;
  if (!telemetry.connected || !telemetry.cascadeId || telemetry.isRunning) return null;
  if (telemetry.totalContextTokens <= 0) return null;

  const hitThreshold = settings.AutoCompactMode === 'tokens'
    ? telemetry.totalContextTokens >= settings.AutoCompactThresholdTokens
    : telemetry.contextUsedPercent >= settings.AutoCompactThresholdPct;

  if (!hitThreshold) return null;

  const last = settings.LastAutoCompactByCascade[telemetry.cascadeId];
  const nowMs = Date.now();
  if (last) {
    const lastMs = Date.parse(last.timestampUtc || '') || 0;
    if (telemetry.stepCount <= (Number(last.stepCount) || 0) + 1 || (nowMs - lastMs) < 75000) {
      return null;
    }
  }

  settings.LastAutoCompactByCascade[telemetry.cascadeId] = {
    stepCount: telemetry.stepCount,
    timestampUtc: new Date(nowMs).toISOString()
  };
  writeSettings(settings);

  const res = await triggerCompactRpc(ls, telemetry.cascadeId);
  return res.ok ? `Auto-Compacted at ${telemetry.contextUsedPercent.toFixed(1)}%` : `Auto-Compact failed: ${res.error}`;
}

async function collectState(preferredCascadeId, skipAutoCompact = false) {
  const settings = readSettings();
  const ls = discoverLs();
  if (!ls) {
    return { connected: false, error: 'Language server offline', settings, conversations: [], tasks: [] };
  }

  const [trajRes, cfgRes] = await Promise.all([
    lsRpc(ls, 'GetAllCascadeTrajectories', { metadata: { ideName: 'antigravity', extensionName: 'antigravity' } }),
    lsRpc(ls, 'GetCascadeModelConfigData', {}).catch(() => ({}))
  ]);

  const modelLabels = {};
  for (const c of cfgRes.clientModelConfigs || []) {
    const m = c && c.modelOrAlias && c.modelOrAlias.model;
    if (m && c.label) modelLabels[m] = c.label;
  }

  const summaries = trajRes.trajectorySummaries || {};
  const conversations = Object.entries(summaries).map(([id, info]) => ({
    cascadeId: id,
    title: (info.summary || '(Untitled)').trim(),
    status: info.status || '',
    isRunning: info.status === 'CASCADE_RUN_STATUS_RUNNING',
    stepCount: Number(info.stepCount) || 0,
    lastModifiedMs: Date.parse(info.lastModifiedTime || '') || 0
  })).sort((a, b) => b.lastModifiedMs - a.lastModifiedMs);

  let target = null;
  if (!settings.AutoFollowConversation && settings.SelectedCascadeId) {
    target = conversations.find(c => c.cascadeId === settings.SelectedCascadeId);
  }
  if (!target && preferredCascadeId) {
    target = conversations.find(c => c.cascadeId === preferredCascadeId);
  }
  if (!target && conversations.length > 0) target = conversations[0];

  if (!target) {
    return { connected: true, settings, conversations, tasks: [], error: 'No active conversations' };
  }

  const gmRes = await lsRpc(ls, 'GetCascadeTrajectoryGeneratorMetadata', { cascadeId: target.cascadeId });
  const gmList = Array.isArray(gmRes.generatorMetadata) ? gmRes.generatorMetadata : [];
  let latestCm = null;
  for (let i = gmList.length - 1; i >= 0; i--) {
    if (gmList[i] && gmList[i].chatModel && gmList[i].chatModel.usage) {
      latestCm = gmList[i].chatModel;
      break;
    }
  }

  const usage = (latestCm && latestCm.usage) || {};
  const inputTokens = Number(usage.inputTokens) || 0;
  const cacheReadTokens = Number(usage.cacheReadTokens) || 0;
  const outputTokens = Number(usage.outputTokens) || 0;
  const totalContextTokens = inputTokens + cacheReadTokens + outputTokens;
  const modelId = (latestCm && latestCm.model) || '';
  const modelDisplayName = modelLabels[modelId] || (latestCm && latestCm.modelDisplayName) || modelId || 'Unknown';
  const contextLimitTokens = /claude/i.test(modelId + ' ' + modelDisplayName) ? 200000 : 1000000;
  const contextUsedPercent = Math.min(100, Math.round((totalContextTokens * 1000) / contextLimitTokens) / 10);

  const userTasks = await getIncrementalUserTasks(ls, target.cascadeId, target.stepCount);
  const tasks = buildPerTaskBreakdown(userTasks, gmList);

  const telemetry = {
    connected: true,
    cascadeId: target.cascadeId,
    conversationTitle: target.title,
    isRunning: target.isRunning,
    stepCount: target.stepCount,
    modelDisplayName,
    inputTokens,
    cacheReadTokens,
    outputTokens,
    totalContextTokens,
    contextLimitTokens,
    contextUsedPercent,
    cacheHitPercent: (inputTokens + cacheReadTokens) > 0
      ? Math.round((cacheReadTokens * 1000) / (inputTokens + cacheReadTokens)) / 10
      : 0,
    conversations,
    tasks,
    settings,
    autoCompactNotice: ''
  };

  if (!skipAutoCompact) {
    try {
      const notice = await evaluateAutoCompactIfNeeded(ls, telemetry);
      if (notice) telemetry.autoCompactNotice = notice;
    } catch {}
  }

  return telemetry;
}

const HTML_PAGE = `<!doctype html>
<html lang="en" data-pds-theme="dark">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width,initial-scale=1" />
<title>Context &amp; Compact</title>
<script src="/preload.js"></script>
<style>
  html[data-pds-theme="dark"], :root {
    --pds-bg: #0D0D0F;
    --pds-card: rgba(21, 21, 24, 0.92);
    --pds-sub: #1C1C20;
    --pds-elevated: #28282E;
    --pds-border: #303036;
    --pds-border-strong: #4A4A52;
    --pds-ink: #F5F5F4;
    --pds-ink-2: #B8B5AD;
    --pds-ink-3: #8E8B84;
    --pds-bar: #ECECE9;
    --pds-red: #E51937;
    --pds-red-top: #F22442;
    --pds-red-bot: #C8102B;
    --pds-red-glow: rgba(229, 25, 55, 0.16);
    --pds-dot: rgba(245, 245, 244, 0.055);
    --pds-aura-neu: rgba(245, 245, 244, 0.035);
    --pds-select-bg: #1C1C20;
  }
  html[data-pds-theme="light"] {
    --pds-bg: #F3F1EC;
    --pds-card: rgba(252, 251, 248, 0.94);
    --pds-sub: #EAE6DF;
    --pds-elevated: #FFFFFF;
    --pds-border: #CFCAC0;
    --pds-border-strong: #9E988E;
    --pds-ink: #161616;
    --pds-ink-2: #4F4C46;
    --pds-ink-3: #6E6A63;
    --pds-bar: #222224;
    --pds-red: #D91430;
    --pds-red-top: #E51937;
    --pds-red-bot: #B80E26;
    --pds-red-glow: rgba(229, 25, 55, 0.10);
    --pds-dot: rgba(23, 23, 23, 0.06);
    --pds-aura-neu: rgba(23, 23, 23, 0.035);
    --pds-select-bg: #EAE6DF;
  }
  * { box-sizing: border-box; }
  html, body {
    margin: 0 !important;
    padding: 0 !important;
    background: var(--pds-bg) !important;
    color: var(--pds-ink) !important;
    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif !important;
    font-size: 12.5px;
    line-height: 1.45;
    min-height: 100vh;
  }
  .pds-ambient {
    position: fixed; inset: 0; pointer-events: none; z-index: 0; overflow: hidden;
  }
  .pds-aura-r {
    position: absolute; width: 340px; height: 340px; top: -120px; right: -90px;
    border-radius: 50%;
    background: radial-gradient(circle, var(--pds-red-glow) 0%, transparent 70%);
    animation: pdsDrift 22s ease-in-out infinite alternate;
    will-change: transform;
  }
  .pds-aura-n {
    position: absolute; width: 280px; height: 280px; bottom: -110px; left: -80px;
    border-radius: 50%;
    background: radial-gradient(circle, var(--pds-aura-neu) 0%, transparent 72%);
    animation: pdsDrift 28s ease-in-out infinite alternate-reverse;
    will-change: transform;
  }
  .pds-texture {
    position: fixed; inset: 0; pointer-events: none; z-index: 1;
    background-image:
      radial-gradient(var(--pds-dot) 1px, transparent 1px),
      url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='160' height='160'%3E%3Cfilter id='n'%3E%3CfeTurbulence type='fractalNoise' baseFrequency='0.85' numOctaves='2' stitchTiles='stitch'/%3E%3C/filter%3E%3Crect width='100%25' height='100%25' filter='url(%23n)' opacity='0.045'/%3E%3C/svg%3E");
    background-size: 18px 18px, 160px 160px;
  }
  @keyframes pdsDrift {
    0%   { transform: translate3d(0, 0, 0) scale(1); }
    50%  { transform: translate3d(-28px, 22px, 0) scale(1.06); }
    100% { transform: translate3d(18px, -16px, 0) scale(0.96); }
  }
  @media (prefers-reduced-motion: reduce) {
    .pds-aura-r, .pds-aura-n { animation: none !important; }
  }
  .pds-shell { position: relative; z-index: 2; padding: 14px; color: var(--pds-ink); }
  .pds-topbar {
    display: flex; align-items: center; justify-content: space-between;
    margin-bottom: 12px; padding: 0 2px;
  }
  .pds-brand { display: flex; align-items: center; gap: 8px; font-weight: 700; font-size: 13px; color: var(--pds-ink); }
  .pds-brand-mark { width: 6px; height: 15px; border-radius: 2px; background: var(--pds-red); flex-shrink: 0; }
  .pds-card {
    background: var(--pds-card); border: 1px solid var(--pds-border);
    border-radius: 11px; padding: 13px; margin-bottom: 11px; color: var(--pds-ink);
  }
  .pds-row { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
  .pds-title { font-size: 13px; font-weight: 700; color: var(--pds-ink); }
  .pds-subtext { color: var(--pds-ink-2); font-size: 11.5px; }
  .pds-hint { color: var(--pds-ink-3); font-size: 11px; }
  .pds-select-wrap { position: relative; margin-top: 6px; }
  .pds-select {
    width: 100%; appearance: none; -webkit-appearance: none;
    background-color: var(--pds-select-bg) !important;
    color: var(--pds-ink) !important;
    border: 1px solid var(--pds-border); border-radius: 7px;
    padding: 6px 28px 6px 9px; font-size: 11.5px; font-family: inherit; cursor: pointer;
  }
  .pds-select:focus { outline: none; border-color: var(--pds-border-strong); }
  .pds-select option { background-color: var(--pds-select-bg); color: var(--pds-ink); }
  .pds-select-chev {
    position: absolute; right: 9px; top: 50%; transform: translateY(-50%);
    pointer-events: none; color: var(--pds-ink-2); font-size: 10px;
  }
  .pds-pct { font-size: 23px; font-weight: 800; color: var(--pds-ink); letter-spacing: -0.02em; }
  .pds-pct.critical { color: var(--pds-red); }
  .pds-bar-wrap {
    position: relative; height: 9px; background: var(--pds-sub);
    border: 1px solid var(--pds-border); border-radius: 99px;
    overflow: hidden; margin: 9px 0 11px;
  }
  .pds-bar-fill { height: 100%; background: var(--pds-bar); border-radius: 99px; transition: width .25s ease; }
  .pds-bar-fill.critical { background: var(--pds-red); }
  .pds-bar-marker {
    position: absolute; top: 0; bottom: 0; width: 2px;
    background: var(--pds-red); z-index: 2; display: none;
  }
  .pds-btn-compact {
    width: 100%; height: 38px; border-radius: 9px; padding: 0 14px;
    font-size: 12.5px; font-weight: 600; font-family: inherit; cursor: pointer;
    display: inline-flex; align-items: center; justify-content: center; gap: 7px;
    color: #FFFFFF;
    background: linear-gradient(180deg, var(--pds-red-top) 0%, var(--pds-red-bot) 100%);
    border: 1px solid var(--pds-red);
    box-shadow: inset 0 1px 0 rgba(255,255,255,0.22), 0 4px 14px rgba(229, 25, 55, 0.24);
    transition: filter 0.15s ease, transform 0.1s ease;
  }
  .pds-btn-compact:hover:not(:disabled) { filter: brightness(1.07); }
  .pds-btn-compact:active:not(:disabled) { transform: translateY(1px); }
  .pds-btn-compact:disabled,
  .pds-btn-compact.is-busy {
    background: var(--pds-sub);
    border-color: var(--pds-border);
    color: var(--pds-ink-2);
    box-shadow: none;
    cursor: not-allowed;
    opacity: 1;
  }
  .pds-busy-dot {
    width: 6px; height: 6px; border-radius: 50%; background: var(--pds-red); display: inline-block;
  }
  .pds-pill {
    display: inline-flex; align-items: center; gap: 5px;
    border: 1px solid var(--pds-border); background: var(--pds-sub); color: var(--pds-ink-2);
    border-radius: 7px; padding: 4px 9px; font-size: 11px; font-weight: 600;
    font-family: inherit; cursor: pointer; transition: border-color 0.15s ease, background 0.15s ease;
  }
  .pds-pill:hover { border-color: var(--pds-border-strong); color: var(--pds-ink); }
  .pds-pill.active {
    background: var(--pds-elevated);
    color: var(--pds-ink);
    border-color: var(--pds-border-strong);
    font-weight: 700;
  }
  .pds-pill.active::before {
    content: "";
    width: 5px; height: 5px; border-radius: 50%;
    background: var(--pds-red); flex-shrink: 0;
  }
  .pds-switch {
    display: inline-flex; align-items: center; gap: 6px;
    border: 1px solid var(--pds-border); background: var(--pds-sub); color: var(--pds-ink-2);
    border-radius: 99px; padding: 3px 9px; font-size: 11px; font-weight: 600;
    font-family: inherit; cursor: pointer;
  }
  .pds-switch-dot {
    width: 6px; height: 6px; border-radius: 50%; background: var(--pds-ink-3);
  }
  .pds-switch.on {
    background: var(--pds-elevated); border-color: var(--pds-border-strong); color: var(--pds-ink);
  }
  .pds-switch.on .pds-switch-dot { background: var(--pds-red); }
  .pds-presets { display: flex; gap: 6px; flex-wrap: wrap; margin-top: 9px; }
  .pds-input {
    width: 68px; background: var(--pds-sub); color: var(--pds-ink);
    border: 1px solid var(--pds-border); border-radius: 7px;
    padding: 4px 7px; font-size: 11.5px; font-family: inherit;
  }
  .pds-input:focus { outline: none; border-color: var(--pds-border-strong); }
  .pds-task {
    background: var(--pds-sub); border: 1px solid var(--pds-border);
    border-radius: 9px; padding: 9px 10px; margin-top: 8px;
  }
  .pds-task-head { display: flex; align-items: flex-start; justify-content: space-between; gap: 8px; }
  .pds-task-left { display: flex; align-items: baseline; gap: 6px; min-width: 0; flex: 1; }
  .pds-task-num {
    font-size: 10.5px; font-weight: 700; color: var(--pds-ink-2);
    background: var(--pds-elevated); border: 1px solid var(--pds-border);
    border-radius: 5px; padding: 1px 5px; flex-shrink: 0;
  }
  .pds-task-title { font-size: 12px; font-weight: 600; color: var(--pds-ink); word-break: break-word; }
  .pds-badge {
    display: inline-flex; align-items: center; gap: 5px;
    font-size: 10.5px; font-weight: 700; padding: 2px 7px;
    border-radius: 6px; white-space: nowrap; flex-shrink: 0;
    background: var(--pds-elevated); border: 1px solid var(--pds-border); color: var(--pds-ink-2);
  }
  .pds-badge.compacted { color: var(--pds-ink); border-color: var(--pds-border-strong); }
  .pds-badge.compacted::before {
    content: ""; width: 5px; height: 5px; border-radius: 50%; background: var(--pds-red);
  }
  .pds-task-bar { height: 4px; background: var(--pds-bg); border-radius: 99px; margin-top: 7px; overflow: hidden; }
  .pds-task-bar-fill { height: 100%; background: var(--pds-bar); opacity: 0.6; }
</style>
</head>
<body>
  <div class="pds-ambient" aria-hidden="true">
    <div class="pds-aura-r"></div>
    <div class="pds-aura-n"></div>
  </div>
  <div class="pds-texture" aria-hidden="true"></div>

  <div class="pds-shell">
    <div class="pds-topbar">
      <div class="pds-brand"><span class="pds-brand-mark"></span><span>Context &amp; Compact</span></div>
      <button type="button" class="pds-pill" id="themeToggleBtn">Dark</button>
    </div>

    <div class="pds-card">
      <div class="pds-row">
        <div>
          <div class="pds-title" id="modelName">Context Window</div>
          <div class="pds-subtext" id="tokenNumbers" style="margin-top:2px;">Loading...</div>
        </div>
        <div class="pds-pct" id="pctLabel">--%</div>
      </div>
      <div class="pds-bar-wrap">
        <div class="pds-bar-fill" id="barFill" style="width:0%"></div>
        <div class="pds-bar-marker" id="barMarker"></div>
      </div>
      <button type="button" class="pds-btn-compact" id="compactBtn">Compact Now (/compact)</button>
      <div class="pds-hint" id="compactStatus" style="margin-top:6px;"></div>
      <div style="margin-top:10px;">
        <div class="pds-row">
          <span class="pds-subtext">Conversation</span>
          <button type="button" class="pds-switch on" id="autoFollowBtn"><span class="pds-switch-dot"></span><span>Auto-follow</span></button>
        </div>
        <div class="pds-select-wrap">
          <select class="pds-select" id="convSelect"></select>
          <span class="pds-select-chev">&#9662;</span>
        </div>
      </div>
    </div>

    <div class="pds-card">
      <div class="pds-row">
        <div>
          <div class="pds-title">Auto-Compact</div>
          <div class="pds-subtext" id="acSummary" style="margin-top:2px;">Off</div>
        </div>
        <button type="button" class="pds-pill" id="acToggleBtn">OFF</button>
      </div>
      <div class="pds-row" style="margin-top:10px;">
        <div style="display:flex;gap:6px;">
          <button type="button" class="pds-pill active" id="modePctBtn">% Percent</button>
          <button type="button" class="pds-pill" id="modeTokBtn">k Tokens</button>
        </div>
        <div style="display:flex;align-items:center;gap:5px;">
          <input class="pds-input" id="customValInput" type="number" />
          <button type="button" class="pds-pill" id="applyCustomBtn">Set</button>
        </div>
      </div>
      <div class="pds-presets" id="presetsRow"></div>
    </div>

    <div class="pds-card">
      <div class="pds-row">
        <div class="pds-title">Per-Task Token Usage</div>
        <span class="pds-subtext" id="taskCountBadge">0 tasks</span>
      </div>
      <div id="tasksList" style="margin-top:4px;"></div>
    </div>
  </div>

<script>
(function() {
  const sc = window.sidecar;
  const apiFetch = (url, opts) => sc ? sc.fetch(url, opts) : fetch(url, opts);
  const hostConvId = (sc && sc.conversationId) || '';

  let latestState = null;

  const fmtK = (n) => {
    const num = Number(n) || 0;
    if (Math.abs(num) >= 1000000) return (num / 1000000).toFixed(2) + 'M';
    if (Math.abs(num) >= 1000) return (num / 1000).toFixed(1) + 'k';
    return String(Math.round(num));
  };

  function applyTheme(theme) {
    const t = theme === 'light' ? 'light' : 'dark';
    document.documentElement.setAttribute('data-pds-theme', t);
    const btn = document.getElementById('themeToggleBtn');
    if (btn) btn.textContent = t === 'light' ? 'Light' : 'Dark';
  }

  async function saveSettings(patch) {
    const res = await apiFetch('/api/settings', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(patch)
    });
    const data = await res.json();
    if (latestState && data.settings) {
      latestState.settings = data.settings;
      applyTheme(data.settings.ThemeBase);
      renderAutoCompact(data.settings, latestState.contextLimitTokens || 1000000);
    }
  }

  function renderAutoCompact(s, limit) {
    const toggleBtn = document.getElementById('acToggleBtn');
    toggleBtn.textContent = s.AutoCompactEnabled ? 'ON' : 'OFF';
    toggleBtn.classList.toggle('active', !!s.AutoCompactEnabled);

    const isTok = s.AutoCompactMode === 'tokens';
    document.getElementById('modePctBtn').classList.toggle('active', !isTok);
    document.getElementById('modeTokBtn').classList.toggle('active', isTok);

    const customInp = document.getElementById('customValInput');
    if (document.activeElement !== customInp) {
      customInp.value = isTok ? Math.round((s.AutoCompactThresholdTokens || 250000) / 1000) : (s.AutoCompactThresholdPct || 60);
    }

    document.getElementById('acSummary').textContent = s.AutoCompactEnabled
      ? (isTok ? 'Auto-compacts at ' + fmtK(s.AutoCompactThresholdTokens) + ' tokens' : 'Auto-compacts at ' + s.AutoCompactThresholdPct + '%')
      : 'Disabled (manual compact only)';

    const presetsRow = document.getElementById('presetsRow');
    presetsRow.innerHTML = '';
    const list = isTok ? [100, 150, 200, 300, 500] : [30, 45, 60, 75, 85];
    for (const v of list) {
      const b = document.createElement('button');
      b.type = 'button';
      b.className = 'pds-pill' + ((isTok ? Math.round(s.AutoCompactThresholdTokens / 1000) === v : s.AutoCompactThresholdPct === v) ? ' active' : '');
      b.textContent = isTok ? (v + 'k') : (v + '%');
      b.onclick = () => saveSettings(isTok
        ? { AutoCompactEnabled: true, AutoCompactMode: 'tokens', AutoCompactThresholdTokens: v * 1000 }
        : { AutoCompactEnabled: true, AutoCompactMode: 'pct', AutoCompactThresholdPct: v });
      presetsRow.appendChild(b);
    }

    const marker = document.getElementById('barMarker');
    if (s.AutoCompactEnabled) {
      const mPct = isTok ? Math.min(98, Math.max(2, ((s.AutoCompactThresholdTokens || 250000) * 100) / (limit || 1000000))) : s.AutoCompactThresholdPct;
      marker.style.display = 'block';
      marker.style.left = mPct + '%';
    } else {
      marker.style.display = 'none';
    }
  }

  function renderState(st) {
    latestState = st;
    const cBtn = document.getElementById('compactBtn');
    if (!st.connected) {
      document.getElementById('modelName').textContent = 'Offline';
      document.getElementById('tokenNumbers').textContent = st.error || 'Waiting for Antigravity...';
      cBtn.disabled = true;
      cBtn.classList.add('is-busy');
      cBtn.textContent = 'Offline — Waiting for Antigravity';
      return;
    }

    const pct = st.contextUsedPercent || 0;
    const isCritical = pct >= 80;
    if (st.settings && st.settings.ThemeBase) applyTheme(st.settings.ThemeBase);
    document.getElementById('modelName').textContent = st.modelDisplayName || 'Context Window';
    document.getElementById('tokenNumbers').textContent =
      fmtK(st.totalContextTokens) + ' / ' + fmtK(st.contextLimitTokens) +
      '  •  Cache ' + (st.cacheHitPercent || 0).toFixed(0) + '%';
    const pctEl = document.getElementById('pctLabel');
    pctEl.textContent = pct.toFixed(1) + '%';
    pctEl.classList.toggle('critical', isCritical);

    const fill = document.getElementById('barFill');
    fill.style.width = Math.min(100, pct) + '%';
    fill.classList.toggle('critical', isCritical);

    const busy = !st.cascadeId || st.isRunning;
    cBtn.disabled = busy;
    cBtn.classList.toggle('is-busy', busy);
    if (st.isRunning) {
      cBtn.innerHTML = '<span class="pds-busy-dot"></span><span>Generating... (Compact when idle)</span>';
      document.getElementById('compactStatus').textContent = '';
    } else {
      cBtn.textContent = 'Compact Now (/compact)';
      document.getElementById('compactStatus').textContent = st.autoCompactNotice || '';
    }

    if (sc && sc.ui && typeof sc.ui.setTabTitle === 'function') {
      sc.ui.setTabTitle('Ctx ' + Math.round(pct) + '%');
    }

    const sel = document.getElementById('convSelect');
    sel.innerHTML = '';
    for (const c of st.conversations || []) {
      const opt = document.createElement('option');
      opt.value = c.cascadeId;
      opt.textContent = (c.isRunning ? '● ' : '') + c.title + ' (' + c.stepCount + ' steps)';
      if (c.cascadeId === st.cascadeId) opt.selected = true;
      sel.appendChild(opt);
    }
    if (st.cascadeId && sel.value !== st.cascadeId) sel.value = st.cascadeId;

    const afOn = !!(st.settings && st.settings.AutoFollowConversation);
    document.getElementById('autoFollowBtn').classList.toggle('on', afOn);
    if (st.settings) renderAutoCompact(st.settings, st.contextLimitTokens);

    const tasks = st.tasks || [];
    document.getElementById('taskCountBadge').textContent = tasks.length + ' task(s)';
    const listEl = document.getElementById('tasksList');
    listEl.innerHTML = '';
    if (tasks.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'pds-subtext';
      empty.textContent = 'No tasks recorded in this conversation yet.';
      listEl.appendChild(empty);
      return;
    }

    const maxNew = Math.max(1, ...tasks.map(t => t.newTokensUsed || 1));
    for (const t of tasks) {
      const item = document.createElement('div');
      item.className = 'pds-task';

      const top = document.createElement('div');
      top.className = 'pds-task-head';

      const left = document.createElement('div');
      left.className = 'pds-task-left';
      const numEl = document.createElement('span');
      numEl.className = 'pds-task-num';
      numEl.dir = 'ltr';
      numEl.textContent = '#' + t.taskNumber;
      const title = document.createElement('span');
      title.className = 'pds-task-title';
      title.dir = 'auto';
      title.textContent = t.title;
      left.appendChild(numEl);
      left.appendChild(title);

      const badge = document.createElement('span');
      const isNeg = t.contextDeltaTokens < 0;
      badge.className = 'pds-badge' + (isNeg ? ' compacted' : '');
      badge.textContent = isNeg
        ? (fmtK(t.contextDeltaTokens) + ' saved')
        : ('+' + fmtK(t.contextDeltaTokens) + ' ctx');

      top.appendChild(left);
      top.appendChild(badge);

      const sub = document.createElement('div');
      sub.className = 'pds-subtext';
      sub.style.marginTop = '4px';
      sub.textContent =
        'New: ' + fmtK(t.newTokensUsed) +
        ' (In ' + fmtK(t.freshInputTokens) + ' + Out ' + fmtK(t.outputTokens) + ')' +
        '  •  Cache: ' + fmtK(t.cacheReadTokens) +
        '  •  ' + t.callCount + ' call(s)';

      const bar = document.createElement('div');
      bar.className = 'pds-task-bar';
      const barFill = document.createElement('div');
      barFill.className = 'pds-task-bar-fill';
      barFill.style.width = Math.max(4, Math.round((t.newTokensUsed * 100) / maxNew)) + '%';
      bar.appendChild(barFill);

      item.appendChild(top);
      item.appendChild(sub);
      item.appendChild(bar);
      listEl.appendChild(item);
    }
  }

  async function refresh() {
    try {
      const q = hostConvId ? ('?cascadeId=' + encodeURIComponent(hostConvId)) : '';
      const res = await apiFetch('/api/state' + q, { method: 'GET' });
      const data = await res.json();
      renderState(data);
    } catch {}
  }

  document.getElementById('compactBtn').onclick = async () => {
    if (!latestState || !latestState.cascadeId) return;
    const cBtn = document.getElementById('compactBtn');
    cBtn.disabled = true;
    cBtn.classList.add('is-busy');
    document.getElementById('compactStatus').textContent = 'Sending /compact...';
    const res = await apiFetch('/api/compact', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ cascadeId: latestState.cascadeId })
    });
    const out = await res.json();
    document.getElementById('compactStatus').textContent = out.ok ? 'Compaction triggered!' : (out.error || 'Failed');
    setTimeout(refresh, 1200);
  };

  document.getElementById('themeToggleBtn').onclick = () => {
    const cur = (latestState && latestState.settings && latestState.settings.ThemeBase) || 'dark';
    saveSettings({ ThemeBase: cur === 'light' ? 'dark' : 'light' });
  };
  document.getElementById('acToggleBtn').onclick = () => {
    const cur = latestState && latestState.settings ? latestState.settings.AutoCompactEnabled : false;
    saveSettings({ AutoCompactEnabled: !cur });
  };
  document.getElementById('modePctBtn').onclick = () => saveSettings({ AutoCompactMode: 'pct' });
  document.getElementById('modeTokBtn').onclick = () => saveSettings({ AutoCompactMode: 'tokens' });
  document.getElementById('applyCustomBtn').onclick = () => {
    const val = Number(document.getElementById('customValInput').value);
    const isTok = latestState && latestState.settings && latestState.settings.AutoCompactMode === 'tokens';
    if (!Number.isFinite(val)) return;
    saveSettings(isTok
      ? { AutoCompactEnabled: true, AutoCompactMode: 'tokens', AutoCompactThresholdTokens: val * 1000 }
      : { AutoCompactEnabled: true, AutoCompactMode: 'pct', AutoCompactThresholdPct: val });
  };
  document.getElementById('convSelect').onchange = (e) => {
    saveSettings({ AutoFollowConversation: false, SelectedCascadeId: e.target.value }).then(refresh);
  };
  document.getElementById('autoFollowBtn').onclick = () => {
    const cur = !!(latestState && latestState.settings && latestState.settings.AutoFollowConversation);
    saveSettings({ AutoFollowConversation: !cur }).then(refresh);
  };

  refresh();
  setInterval(refresh, 3500);
})();
</script>
</body>
</html>`;

async function runSelfTest() {
  const st = await collectState('', true);
  console.log('CONNECTED=' + st.connected);
  console.log('CASCADE=' + (st.cascadeId || ''));
  console.log('MODEL=' + (st.modelDisplayName || ''));
  console.log('TOTAL_TOKENS=' + (st.totalContextTokens || 0) + '/' + (st.contextLimitTokens || 0) + ' (' + (st.contextUsedPercent || 0) + '%)');
  console.log('TASKS_PARSED=' + (st.tasks ? st.tasks.length : 0));
  for (const t of (st.tasks || []).slice(0, 5)) {
    console.log(`  TASK #${t.taskNumber} calls=${t.callCount} new=${t.newTokensUsed} ctxDelta=${t.contextDeltaTokens} title="${t.title}"`);
  }
  process.exit(st.connected && st.tasks && st.tasks.length > 0 ? 0 : 2);
}

if (process.argv.includes('--self-test')) {
  runSelfTest();
} else {
  const { SidecarApp } = await import('sidecar_sdk');
  const app = new SidecarApp();

  app.page('/', () => HTML_PAGE);
  app.page('/full', () => HTML_PAGE);

  app.api('/api/state', async (data) => {
    const cid = typeof data.cascadeId === 'string' ? data.cascadeId : '';
    const st = await collectState(cid, false);
    writeHeartbeat((st && st.cascadeId) || cid);
    return st;
  }, 'GET');

  app.api('/api/compact', async (data) => {
    const ls = discoverLs();
    const cid = typeof data.cascadeId === 'string' ? data.cascadeId : '';
    return await triggerCompactRpc(ls, cid);
  }, 'POST');

  app.api('/api/settings', async (data) => {
    const next = updateSettings(data || {});
    return { ok: true, settings: next };
  }, 'POST');

  // Background auto-compact monitor loop even when the side pane is closed
  setInterval(() => {
    collectState('', false).catch(() => {});
  }, 4500);

  await app.run();
}
