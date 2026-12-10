import http from 'node:http';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const SETTINGS_DIR = path.join(os.homedir(), '.gemini', 'accounts');
const SETTINGS_PATH = path.join(SETTINGS_DIR, 'settings.json');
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
<html lang="en" data-theme="dark">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width,initial-scale=1" />
<title>Context &amp; Compact</title>
<script src="/preload.js"></script>
<style>
  :root, [data-theme="dark"] {
    --bg: #0c0c0d;
    --card: rgba(22, 22, 24, 0.86);
    --sub: #1e1e21;
    --border: #2c2c30;
    --fg: #f5f5f4;
    --muted: #9e9c96;
    --bar: #e5e5e3;
    --red: #dc2626;
    --red-hover: #ef4444;
    --red-tint: rgba(220, 38, 38, 0.14);
    --dot: rgba(245, 245, 244, 0.055);
    --aura-red: rgba(220, 38, 38, 0.14);
    --aura-neu: rgba(245, 245, 244, 0.03);
  }
  [data-theme="light"] {
    --bg: #f3f1ec;
    --card: rgba(250, 249, 246, 0.88);
    --sub: #eae6df;
    --border: #d5d0c6;
    --fg: #171717;
    --muted: #66625b;
    --bar: #262626;
    --red: #dc2626;
    --red-hover: #b91c1c;
    --red-tint: rgba(220, 38, 38, 0.11);
    --dot: rgba(23, 23, 23, 0.06);
    --aura-red: rgba(220, 38, 38, 0.10);
    --aura-neu: rgba(23, 23, 23, 0.035);
  }
  * { box-sizing: border-box; }
  body {
    margin: 0; padding: 12px;
    background: var(--bg); color: var(--fg);
    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif;
    font-size: 12.5px; line-height: 1.4;
    min-height: 100vh;
  }
  .ambient-stage {
    position: fixed; inset: 0; pointer-events: none; z-index: 0; overflow: hidden;
  }
  .aura-r {
    position: absolute; width: 340px; height: 340px; top: -120px; right: -90px;
    border-radius: 50%;
    background: radial-gradient(circle, var(--aura-red) 0%, transparent 70%);
    animation: drift 22s ease-in-out infinite alternate;
    will-change: transform;
  }
  .aura-n {
    position: absolute; width: 280px; height: 280px; bottom: -110px; left: -80px;
    border-radius: 50%;
    background: radial-gradient(circle, var(--aura-neu) 0%, transparent 72%);
    animation: drift 28s ease-in-out infinite alternate-reverse;
    will-change: transform;
  }
  .texture-overlay {
    position: fixed; inset: 0; pointer-events: none; z-index: 1;
    background-image:
      radial-gradient(var(--dot) 1px, transparent 1px),
      url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='160' height='160'%3E%3Cfilter id='n'%3E%3CfeTurbulence type='fractalNoise' baseFrequency='0.85' numOctaves='2' stitchTiles='stitch'/%3E%3C/filter%3E%3Crect width='100%25' height='100%25' filter='url(%23n)' opacity='0.045'/%3E%3C/svg%3E");
    background-size: 18px 18px, 160px 160px;
  }
  @keyframes drift {
    0%   { transform: translate3d(0, 0, 0) scale(1); }
    50%  { transform: translate3d(-28px, 22px, 0) scale(1.06); }
    100% { transform: translate3d(18px, -16px, 0) scale(0.96); }
  }
  @media (prefers-reduced-motion: reduce) {
    .aura-r, .aura-n { animation: none !important; }
  }
  .shell { position: relative; z-index: 2; }
  .topbar {
    display: flex; align-items: center; justify-content: space-between;
    margin-bottom: 10px; padding: 2px 2px 4px;
  }
  .brand-row { display: flex; align-items: center; gap: 7px; font-weight: 700; font-size: 13px; }
  .brand-dot { width: 7px; height: 15px; border-radius: 2px; background: var(--red); }
  .card {
    background: var(--card); border: 1px solid var(--border);
    border-radius: 10px; padding: 12px; margin-bottom: 10px;
  }
  .row { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
  .title { font-size: 13px; font-weight: 700; }
  .muted { color: var(--muted); font-size: 11px; }
  select {
    width: 100%; background: var(--sub); color: var(--fg);
    border: 1px solid var(--border); border-radius: 6px;
    padding: 5px 8px; font-size: 11.5px; margin-top: 6px;
  }
  .big-pct { font-size: 22px; font-weight: 800; color: var(--fg); }
  .big-pct.critical { color: var(--red); }
  .bar-wrap {
    position: relative; height: 9px; background: var(--sub);
    border: 1px solid var(--border); border-radius: 99px;
    overflow: hidden; margin: 8px 0;
  }
  .bar-fill { height: 100%; background: var(--bar); border-radius: 99px; transition: width .25s ease; }
  .bar-fill.critical { background: var(--red); }
  .bar-marker {
    position: absolute; top: 0; bottom: 0; width: 2px;
    background: var(--red); z-index: 2; display: none;
  }
  .btn {
    border: 1px solid var(--border); border-radius: 7px; padding: 7px 12px;
    font-size: 12px; font-weight: 600; cursor: pointer;
    background: var(--sub); color: var(--fg);
  }
  .btn:disabled { opacity: 0.45; cursor: not-allowed; }
  .btn-compact {
    width: 100%; background: var(--red); border-color: var(--red); color: #fff;
    padding: 8px 12px; font-size: 12.5px; margin-top: 4px;
  }
  .btn-compact:hover:not(:disabled) { background: var(--red-hover); }
  .pill {
    border: 1px solid var(--border); background: var(--sub); color: var(--muted);
    border-radius: 6px; padding: 3px 8px; font-size: 11px; cursor: pointer;
  }
  .pill.active { background: var(--red-tint); color: var(--red); border-color: var(--red); font-weight: 700; }
  .presets { display: flex; gap: 5px; flex-wrap: wrap; margin-top: 8px; }
  .custom-input {
    width: 72px; background: var(--sub); color: var(--fg);
    border: 1px solid var(--border); border-radius: 6px;
    padding: 3px 6px; font-size: 11px;
  }
  .task-item {
    background: var(--sub); border: 1px solid var(--border);
    border-radius: 8px; padding: 8px 10px; margin-top: 7px;
  }
  .task-title { font-size: 12px; font-weight: 600; color: var(--fg); word-break: break-word; }
  .badge {
    font-size: 10.5px; font-weight: 700; padding: 2px 6px;
    border-radius: 5px; white-space: nowrap;
    background: var(--card); border: 1px solid var(--border); color: var(--muted);
  }
  .badge.compacted { background: var(--red-tint); border-color: var(--red); color: var(--red); }
  .task-bar { height: 4px; background: var(--bg); border-radius: 99px; margin-top: 6px; overflow: hidden; }
  .task-bar-fill { height: 100%; background: var(--bar); opacity: 0.55; }
  label.chk { display: inline-flex; align-items: center; gap: 5px; font-size: 11px; cursor: pointer; }
</style>
</head>
<body>
  <div class="ambient-stage" aria-hidden="true">
    <div class="aura-r"></div>
    <div class="aura-n"></div>
  </div>
  <div class="texture-overlay" aria-hidden="true"></div>

  <div class="shell">
    <div class="topbar">
      <div class="brand-row"><span class="brand-dot"></span><span>Context &amp; Compact</span></div>
      <button class="pill" id="themeToggleBtn">Dark</button>
    </div>

    <div class="card">
      <div class="row">
        <div>
          <div class="title" id="modelName">Context Window</div>
          <div class="muted" id="tokenNumbers">Loading...</div>
        </div>
        <div class="big-pct" id="pctLabel">--%</div>
      </div>
      <div class="bar-wrap">
        <div class="bar-fill" id="barFill" style="width:0%"></div>
        <div class="bar-marker" id="barMarker"></div>
      </div>
      <button class="btn btn-compact" id="compactBtn">Compact Now (/compact)</button>
      <div class="muted" id="compactStatus" style="margin-top:6px;"></div>
      <div style="margin-top:8px;">
        <div class="row">
          <span class="muted">Conversation</span>
          <label class="chk"><input type="checkbox" id="autoFollowChk" checked /> Auto-follow</label>
        </div>
        <select id="convSelect"></select>
      </div>
    </div>

    <div class="card">
      <div class="row">
        <div>
          <div class="title">Auto-Compact</div>
          <div class="muted" id="acSummary">Off</div>
        </div>
        <button class="pill" id="acToggleBtn">OFF</button>
      </div>
      <div class="row" style="margin-top:8px;">
        <div style="display:flex;gap:5px;">
          <button class="pill active" id="modePctBtn">% Percent</button>
          <button class="pill" id="modeTokBtn">k Tokens</button>
        </div>
        <div style="display:flex;align-items:center;gap:4px;">
          <input class="custom-input" id="customValInput" type="number" />
          <button class="pill" id="applyCustomBtn">Set</button>
        </div>
      </div>
      <div class="presets" id="presetsRow"></div>
    </div>

    <div class="card">
      <div class="row">
        <div class="title">Per-Task Token Usage</div>
        <span class="muted" id="taskCountBadge">0 tasks</span>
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
    document.documentElement.setAttribute('data-theme', t);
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
      b.className = 'pill' + ((isTok ? Math.round(s.AutoCompactThresholdTokens / 1000) === v : s.AutoCompactThresholdPct === v) ? ' active' : '');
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
    if (!st.connected) {
      document.getElementById('modelName').textContent = 'Offline';
      document.getElementById('tokenNumbers').textContent = st.error || 'Waiting for Antigravity...';
      document.getElementById('compactBtn').disabled = true;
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

    const cBtn = document.getElementById('compactBtn');
    cBtn.disabled = !st.cascadeId || st.isRunning;
    if (st.isRunning) {
      document.getElementById('compactStatus').textContent = 'Generating response... Compact unlocks when idle.';
    } else if (st.autoCompactNotice) {
      document.getElementById('compactStatus').textContent = st.autoCompactNotice;
    }

    if (sc && sc.ui && typeof sc.ui.setTabTitle === 'function') {
      sc.ui.setTabTitle('Ctx ' + Math.round(pct) + '%');
    }

    const sel = document.getElementById('convSelect');
    const prevVal = sel.value;
    sel.innerHTML = '';
    for (const c of st.conversations || []) {
      const opt = document.createElement('option');
      opt.value = c.cascadeId;
      opt.textContent = (c.isRunning ? '● ' : '') + c.title + ' (' + c.stepCount + ' steps)';
      if (c.cascadeId === st.cascadeId) opt.selected = true;
      sel.appendChild(opt);
    }
    if (st.cascadeId && sel.value !== st.cascadeId) sel.value = st.cascadeId;

    document.getElementById('autoFollowChk').checked = !!(st.settings && st.settings.AutoFollowConversation);
    if (st.settings) renderAutoCompact(st.settings, st.contextLimitTokens);

    const tasks = st.tasks || [];
    document.getElementById('taskCountBadge').textContent = tasks.length + ' task(s)';
    const listEl = document.getElementById('tasksList');
    listEl.innerHTML = '';
    if (tasks.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'muted';
      empty.textContent = 'No tasks recorded in this conversation yet.';
      listEl.appendChild(empty);
      return;
    }

    const maxNew = Math.max(1, ...tasks.map(t => t.newTokensUsed || 1));
    for (const t of tasks) {
      const item = document.createElement('div');
      item.className = 'task-item';

      const top = document.createElement('div');
      top.className = 'row';
      const title = document.createElement('div');
      title.className = 'task-title';
      title.textContent = '#' + t.taskNumber + '  ' + t.title;

      const badge = document.createElement('span');
      const isNeg = t.contextDeltaTokens < 0;
      badge.className = 'badge' + (isNeg ? ' compacted' : '');
      badge.textContent = isNeg
        ? ('Compacted ' + fmtK(t.contextDeltaTokens))
        : ('+' + fmtK(t.contextDeltaTokens) + ' ctx');

      top.appendChild(title);
      top.appendChild(badge);

      const sub = document.createElement('div');
      sub.className = 'muted';
      sub.style.marginTop = '3px';
      sub.textContent =
        'New: ' + fmtK(t.newTokensUsed) +
        ' (In ' + fmtK(t.freshInputTokens) + ' + Out ' + fmtK(t.outputTokens) + ')' +
        '  •  Cache: ' + fmtK(t.cacheReadTokens) +
        '  •  ' + t.callCount + ' call(s)';

      const bar = document.createElement('div');
      bar.className = 'task-bar';
      const barFill = document.createElement('div');
      barFill.className = 'task-bar-fill';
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
    document.getElementById('compactBtn').disabled = true;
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
  document.getElementById('autoFollowChk').onchange = (e) => {
    saveSettings({ AutoFollowConversation: e.target.checked }).then(refresh);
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
    return await collectState(cid, false);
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
