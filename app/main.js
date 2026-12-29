'use strict';
// GTA Tool – Hauptprozess (Fenster, Dialoge, Backend, Blender, Dateiüberwachung)

const { app, BrowserWindow, ipcMain, dialog, shell, Menu, safeStorage, clipboard } = require('electron');
const path = require('path');
const fs = require('fs');
const os = require('os');
const { spawn } = require('child_process');
const detect = require('./detect');
const sftp = require('./sftp');
const report = require('./report');
const serverpack = require('./serverpack');

const isPacked = app.isPackaged;
const ROOT = isPacked ? process.resourcesPath : path.join(__dirname, '..');
const BACKEND_EXE = isPacked
  ? path.join(ROOT, 'backend', 'GtaBackend.exe')
  : path.join(ROOT, 'build', 'backend', 'GtaBackend.exe');
const TEXCONV = isPacked ? path.join(ROOT, 'tools', 'texconv.exe') : path.join(ROOT, 'tools', 'texconv.exe');
const BRIDGE = path.join(ROOT, 'blender', 'gta_tool_bridge.py');
const TEMP_ROOT = path.join(os.tmpdir(), 'GTATool');

const startView = process.argv.includes('--vehicle-studio') ? 'vehicles' : process.argv.includes('--clothing-studio') ? 'clothing' : process.argv.includes('--mlo-studio') ? 'mlo' : process.argv.includes('--anim-studio') ? 'anim' : process.argv.includes('--prop-studio') ? 'prop' : process.argv.includes('--weapon-studio') ? 'weapon' : process.argv.includes('--animal-studio') ? 'animal' : process.argv.includes('--wheel-studio') ? 'wheel' : process.argv.includes('--island-studio') ? 'island' : process.argv.includes('--tattoo-studio') ? 'tattoo' : process.argv.includes('--hair-studio') ? 'hair' : process.argv.includes('--map-studio') ? 'map' : process.argv.includes('--ped-studio') ? 'ped' : process.argv.includes('--check-studio') ? 'check' : 'start';
const startFiles = process.argv.slice(1).filter((a) => !a.startsWith('--') && /\.(rpf|yft|ytd|meta)$/i.test(a) && fs.existsSync(a));

let win = null;
let forceQuit = false;   // Update-Neustart: keine Rückfrage beim Schließen
if (process.env.GTA_TOOL_HIDDEN) {
  app.commandLine.appendSwitch('disable-backgrounding-occluded-windows');
  app.commandLine.appendSwitch('disable-renderer-backgrounding');
}

// ------------------------------------------------------------------ Einstellungen

const settingsFile = () => path.join(app.getPath('userData'), 'settings.json');
let settings = {};
function loadSettings() {
  const read = (f) => { try { const s = JSON.parse(fs.readFileSync(f, 'utf8')); return s && typeof s === 'object' ? s : null; } catch { return null; } };
  settings = read(settingsFile()) || read(`${settingsFile()}.bak`) || {};
  let changed = false;
  if (!settings.gtaPath) { settings.gtaPath = detectGta(); changed = true; }
  if (!settings.blenderPath) { settings.blenderPath = detectBlender(); changed = true; }
  if (!settings.audioEditor) { const ae = detectAudacity(); if (ae) { settings.audioEditor = ae; changed = true; } }
  if (!settings.imageEditor) { const pdn = detectPaintNet(); if (pdn) { settings.imageEditor = pdn; changed = true; } else if (settings.imageEditor === undefined) { settings.imageEditor = ''; changed = true; } }
  if (changed) saveSettings();
}
function saveSettings() {
  fs.mkdirSync(path.dirname(settingsFile()), { recursive: true });
  // Erst vollständig schreiben, dann austauschen – sonst wären nach einem Absturz mitten im Schreiben alle Server und Pfade weg
  const file = settingsFile(), tmp = `${file}.neu`;
  const text = JSON.stringify(settings, null, 2);
  try {
    fs.writeFileSync(tmp, text);
    try { fs.copyFileSync(file, `${file}.bak`); } catch { /* noch keine vorhanden */ }
    fs.renameSync(tmp, file);
  } catch (e) {
    logLine(`[einstellungen] ${e.message}`);
    fs.writeFileSync(file, text);
  }
}

/** Ordnername einer Resource (wie im Backend: Session.SafeName). */
// Gleiche Regel wie ExportMerge.ResName im Backend: Name bleibt exakt, nur für Ordner unzulässige Zeichen werden ersetzt.
const safeResourceName = (n) => String(n || '').trim().replace(/[^\x21-\x7E]|[<>:"/\\|?*]/g, '_').replace(/\.+$/, '') || 'resource';

/** Letzten Export-Ordner merken – aber nicht die Zwischenablage für SFTP-Exporte. */
function rememberExportDir(dir) {
  if (!dir || path.resolve(dir).toLowerCase().startsWith(path.resolve(TEMP_ROOT).toLowerCase())) return;
  settings.lastResourceDir = dir; settings.lastExportDir = dir; saveSettings();
}

// ------------------------------------------------------------------ Einrichtung (GTA, Blender, Sollumz)

let setupStatus = null;
let setupRunning = null;

/**
 * Sucht GTA V, Blender und Sollumz – auch außerhalb der Standardpfade. Gespeicherte, gültige Pfade bleiben.
 * force: auch suchen, wenn alles gesetzt ist (z. B. Knopf „Erneut suchen“).
 */
function runSetupCheck({ force }) {
  if (setupRunning) return setupRunning;
  setupRunning = (async () => {
    const cur = force ? { gtaPath: settings.gtaPath, blenderPath: settings.blenderPath } : settings;
    const st = await detect.checkAll(cur);
    let changed = false;
    let gtaChanged = false;
    if (st.gta.ok && st.gta.path !== settings.gtaPath) { settings.gtaPath = st.gta.path; changed = true; gtaChanged = true; }
    if (st.blender.ok && st.blender.path !== settings.blenderPath) { settings.blenderPath = st.blender.path; changed = true; }
    if (changed) saveSettings();
    if (gtaChanged && backend) await loadKeys();
    setupStatus = { ...st, dismissed: !!settings.setupDismissed };
    send('setup', setupStatus);
    return setupStatus;
  })().finally(() => { setupRunning = null; });
  return setupRunning;
}

// ------------------------------------------------------------------ Updates (GitHub-Releases)

let autoUpdater = null;
const updateState = { available: null, downloaded: false, progress: 0, error: null, checking: false };
function initUpdater() {
  if (!isPacked || autoUpdater) return autoUpdater;
  try {
    ({ autoUpdater } = require('electron-updater'));
  } catch (e) { logLine(`[update] nicht verfügbar: ${e.message}`); return null; }
  autoUpdater.autoDownload = true;
  autoUpdater.autoInstallOnAppQuit = true;
  autoUpdater.logger = { info: (m) => logLine(`[update] ${m}`), warn: (m) => logLine(`[update] ${m}`), error: (m) => logLine(`[update] ${m}`), debug: () => {} };
  autoUpdater.on('update-available', (i) => { updateState.available = i.version; updateState.error = null; send('update', { state: 'available', version: i.version }); });
  autoUpdater.on('update-not-available', () => { updateState.available = null; send('update', { state: 'none' }); });
  autoUpdater.on('download-progress', (p) => { updateState.progress = Math.round(p.percent || 0); send('update', { state: 'progress', percent: updateState.progress }); });
  autoUpdater.on('update-downloaded', (i) => { updateState.downloaded = true; updateState.available = i.version; send('update', { state: 'downloaded', version: i.version, notes: typeof i.releaseNotes === 'string' ? i.releaseNotes : '' }); });
  autoUpdater.on('error', (e) => { updateState.error = e ? e.message : 'unbekannt'; logLine(`[update] Fehler: ${updateState.error}`); send('update', { state: 'error', error: updateState.error }); });
  return autoUpdater;
}

async function checkForUpdates(manual) {
  // Nur die per Installer installierte Version aktualisiert sich (win-unpacked = Testversion)
  const installed = isPacked && fs.existsSync(path.join(path.dirname(process.execPath), 'Uninstall GTA Tool.exe'));
  if (!installed) return { ok: false, reason: 'Automatische Updates gibt es nur in der installierten Version (Setup).' };
  const u = initUpdater();
  if (!u) return { ok: false, reason: 'Der Update-Dienst ist nicht verfügbar.' };
  if (updateState.downloaded) return { ok: true, downloaded: true, version: updateState.available };
  updateState.checking = true;
  try {
    const r = await u.checkForUpdates();
    const v = r && r.updateInfo ? r.updateInfo.version : null;
    const newer = v && v !== app.getVersion() && r.isUpdateAvailable !== false;
    return { ok: true, available: newer ? v : null, current: app.getVersion() };
  } catch (e) {
    if (manual) return { ok: false, reason: `Update-Prüfung fehlgeschlagen: ${e.message}` };
    return { ok: false };
  } finally { updateState.checking = false; }
}

function detectGta() {
  const candidates = [];
  for (const drive of ['C', 'D', 'E', 'F', 'G']) {
    candidates.push(
      `${drive}:\\GTA V\\Grand Theft Auto V Legacy`,
      `${drive}:\\GTA V`,
      `${drive}:\\Program Files\\Rockstar Games\\Grand Theft Auto V`,
      `${drive}:\\Program Files\\Rockstar Games\\Grand Theft Auto V Legacy`,
      `${drive}:\\Program Files (x86)\\Steam\\steamapps\\common\\Grand Theft Auto V`,
      `${drive}:\\Program Files (x86)\\Steam\\steamapps\\common\\Grand Theft Auto V Legacy`,
      `${drive}:\\SteamLibrary\\steamapps\\common\\Grand Theft Auto V`,
      `${drive}:\\SteamLibrary\\steamapps\\common\\Grand Theft Auto V Legacy`,
      `${drive}:\\Program Files\\Epic Games\\GTAV`,
      `${drive}:\\Games\\Grand Theft Auto V`,
    );
  }
  return candidates.find((c) => fs.existsSync(path.join(c, 'GTA5.exe'))) || '';
}

/** Letzten Import-Ordner merken: bei Dateien deren Ordner, bei gewählten Ordnern den Ordner darüber. */
function rememberImport(paths) {
  const first = (paths || [])[0];
  if (!first) return;
  try {
    const dir = path.dirname(first);
    if (dir && fs.existsSync(dir)) { settings.lastImportDir = dir; saveSettings(); }
  } catch { /* egal */ }
}

function detectPaintNet() {
  const c = [
    'C:\\Program Files\\paint.net\\paintdotnet.exe',
    'C:\\Program Files (x86)\\paint.net\\paintdotnet.exe',
    path.join(process.env.LOCALAPPDATA || '', 'Microsoft', 'WindowsApps', 'paintdotnet.exe'),
  ];
  return c.find((f) => { try { return fs.existsSync(f); } catch { return false; } }) || '';
}

function detectAudacity() {
  const c = ['C:\\Program Files\\Audacity\\Audacity.exe', 'C:\\Program Files (x86)\\Audacity\\Audacity.exe'];
  return c.find((f) => { try { return fs.existsSync(f); } catch { return false; } }) || '';
}

function openInAudioEditor(file) {
  const editor = settings.audioEditor && fs.existsSync(settings.audioEditor) ? settings.audioEditor : detectAudacity();
  if (editor) {
    spawn(editor, [file], { detached: true, stdio: 'ignore' }).unref();
    return Promise.resolve('');
  }
  return shell.openPath(file);
}

function openInEditor(file) {
  const editor = settings.imageEditor && fs.existsSync(settings.imageEditor) ? settings.imageEditor : detectPaintNet();
  if (editor) {
    spawn(editor, [file], { detached: true, stdio: 'ignore' }).unref();
    return Promise.resolve('');
  }
  return shell.openPath(file);
}

function detectBlender() {
  const base = 'C:\\Program Files\\Blender Foundation';
  try {
    const dirs = fs.readdirSync(base)
      .filter((d) => fs.existsSync(path.join(base, d, 'blender.exe')))
      .sort((a, b) => b.localeCompare(a, undefined, { numeric: true }));
    if (dirs.length) return path.join(base, dirs[0], 'blender.exe');
  } catch { /* nicht installiert */ }
  return '';
}

// ------------------------------------------------------------------ Backend

let backend = null;
let backendBuf = '';
let nextId = 1;
let backendStarts = 0;
const pending = new Map();
function failPending(text) {
  for (const p of pending.values()) p.reject(new Error(text));
  pending.clear();
}

function startBackend() {
  backendBuf = '';   // Rest einer abgebrochenen Zeile des vorigen Prozesses verwerfen
  const proc = spawn(BACKEND_EXE, [], {
    env: { ...process.env, GTA_TOOL_TEXCONV: TEXCONV },
    windowsHide: true,
  });
  backend = proc;
  proc.stdin.on('error', (e) => logLine(`[backend] Eingabe: ${e.message}`));
  proc.on('error', (e) => {
    // Programm fehlt oder wird blockiert (z. B. Virenscanner) – verständlich melden statt endlos neu zu starten
    logLine(`[backend] Start fehlgeschlagen: ${e.message}`);
    if (backend === proc) backend = null;
    failPending('Das Backend konnte nicht gestartet werden.');
    send('toast', { type: 'error', text: 'Das Backend (GtaBackend.exe) konnte nicht gestartet werden. Bitte das GTA Tool neu installieren und prüfen, ob ein Virenscanner die Datei blockiert.' });
  });
  // Die GTA-Schlüssel liegen nur im Backend-Prozess → nach einem Neustart erneut laden
  if (backendStarts++ > 0) loadKeys();
  backend.stdout.setEncoding('utf8');
  backend.stdout.on('data', (chunk) => {
    backendBuf += chunk;
    let i;
    while ((i = backendBuf.indexOf('\n')) >= 0) {
      const line = backendBuf.slice(0, i).trim();
      backendBuf = backendBuf.slice(i + 1);
      if (!line) continue;
      let msg;
      try { msg = JSON.parse(line); } catch { continue; }
      if (msg.event) {
        if (msg.event === 'progress') send('progress', msg.data);
        continue;
      }
      const p = pending.get(msg.id);
      if (!p) continue;
      pending.delete(msg.id);
      if (msg.error) p.reject(new Error(msg.error)); else p.resolve(msg.result);
    }
  });
  backend.stderr.setEncoding('utf8');
  backend.stderr.on('data', (d) => logLine('[backend] ' + d));
  backend.on('exit', (code) => {
    logLine(`[backend] beendet (${code})`);
    failPending('Das Backend wurde unerwartet beendet. Bitte die Aktion wiederholen.');
    backend = null;
    if (!app.isQuitting) setTimeout(startBackend, 500);
  });
}

function call(method, params = {}) {
  return new Promise((resolve, reject) => {
    if (!backend) return reject(new Error('Das Backend läuft nicht.'));
    const id = nextId++;
    pending.set(id, { resolve, reject });
    backend.stdin.write(JSON.stringify({ id, method, params }) + '\n');
  });
}

const logFile = () => path.join(app.getPath('userData'), 'gta-tool.log');
function logLine(text) {
  try {
    if (!logLine.checked) { logLine.checked = true; if (fs.existsSync(logFile()) && fs.statSync(logFile()).size > 5 * 1024 * 1024) fs.renameSync(logFile(), `${logFile()}.alt`); }
  } catch { /* egal */ }
  try { fs.appendFileSync(logFile(), `${new Date().toISOString()} ${text.trim()}\n`); } catch { /* egal */ }
}

function send(channel, data) {
  if (win && !win.isDestroyed()) win.webContents.send(channel, data);
}

async function loadKeys() {
  try {
    const st = await call('keys.load', { gtaPath: settings.gtaPath || '', aesKey: settings.keyFor === settings.gtaPath ? settings.aesKey : null });
    if (st.loaded && st.aesKey) { settings.aesKey = st.aesKey; settings.keyFor = settings.gtaPath; saveSettings(); }
    send('keys', st);
    return st;
  } catch (e) {
    const st = { loaded: false, error: e.message };
    send('keys', st);
    return st;
  }
}

// ------------------------------------------------------------------ Sitzung (kein Projekt!)

// Jede Oberfläche (Fahrzeuge, Kleidung) hat ihre eigene Sitzung; „sessionDir“ zeigt auf die aktive.
const sessions = { vehicles: null, clothing: null, mlo: null, anim: null, prop: null, weapon: null, animal: null, wheel: null, island: null, tattoo: null, hair: null, map: null, ped: null };
let activeStudio = 'vehicles';
Object.defineProperty(globalThis, 'sessionDir', {
  get: () => sessions[activeStudio],
  set: (v) => { sessions[activeStudio] = v; },
  configurable: true,
});
function newSessionDir() {
  cleanupSession();
  const stamp = new Date().toISOString().replace(/[:.]/g, '-');
  sessionDir = path.join(TEMP_ROOT, `sitzung-${stamp}`);
  fs.mkdirSync(sessionDir, { recursive: true });
  return sessionDir;
}

// Packs werden erst in einen Auswahl-Ordner gelesen. So lässt sich nur ein Teil übernehmen, und bei „Abbrechen“ bleibt alles Offene, wie es ist.
let stage = null;   // { dir, warnings }
function dropStage() {
  if (stage) { try { fs.rmSync(stage.dir, { recursive: true, force: true }); } catch { /* gesperrt */ } }
  stage = null;
}
async function stageOpen(paths) {
  dropStage();
  const dir = path.join(TEMP_ROOT, `sitzung-${new Date().toISOString().replace(/[:.]/g, '-')}-pack`);
  fs.mkdirSync(dir, { recursive: true });
  stage = { dir, warnings: [] };
  try {
    const r = await call('session.open', { paths, sessionDir: dir });
    stage.warnings = r.warnings || [];
    return r;
  } catch (e) { dropStage(); throw e; }
}
/** Auswahl übernehmen. keep: Liste der gewünschten Teile oder null = alles. add: zur offenen Sitzung dazulegen. */
async function stageTake(method, keep, add) {
  if (!stage) throw new Error('Das Pack ist nicht mehr geöffnet. Bitte noch einmal öffnen.');
  const notes = [];
  let warnings = stage.warnings;
  if (keep) {
    const r = await call(method, { sessionDir: stage.dir, keep });
    const gone = r.removed.map((f) => path.basename(f).toLowerCase());
    warnings = warnings.filter((w) => !gone.some((g) => w.toLowerCase().startsWith(g)));
    if (r.scripts.length) notes.push(`Zusätzliche Skripte aus dem Pack werden bei einer Auswahl nicht mitgenommen: ${r.scripts.slice(0, 5).join(', ')}${r.scripts.length > 5 ? ' …' : ''}. Brauchst du sie, lade das ganze Pack.`);
  }
  if (add && sessionDir) {
    const r = await call('pack.merge', { from: stage.dir, sessionDir });
    warnings = [...warnings, ...r.warnings];
    dropStage();
  } else { cleanupSession(); sessionDir = stage.dir; stage = null; }
  return { warnings, notes };
}
function cleanupAllSessions() {
  dropStage();
  stopAllWatchers();
  for (const k of Object.keys(sessions)) {
    if (sessions[k]) { try { fs.rmSync(sessions[k], { recursive: true, force: true }); } catch { /* gesperrt */ } }
    sessions[k] = null;
  }
}
function cleanupSession() {
  if (sessionDir) { try { fs.rmSync(sessionDir, { recursive: true, force: true }); } catch { /* gesperrt */ } }
  sessionDir = null;
}
function cleanupOldSessions() {
  let dirs = [];
  try { dirs = fs.readdirSync(TEMP_ROOT); } catch { /* gibt es noch nicht */ }
  for (const d of dirs) {
    // je Ordner einzeln: ein gesperrter Ordner darf das Aufräumen der übrigen nicht verhindern
    try {
      const full = path.join(TEMP_ROOT, d);
      const age = Date.now() - fs.statSync(full).mtimeMs;
      if (age > 24 * 3600 * 1000) fs.rmSync(full, { recursive: true, force: true });
    } catch { /* gesperrt */ }
  }
}
const openSession = () => { if (!sessionDir) throw new Error('Es ist nichts geöffnet. Bitte zuerst Dateien öffnen.'); return sessionDir; };
const backupDir = () => path.join(openSession(), 'backup');
const abs = (rel) => (path.isAbsolute(rel) ? rel : path.join(openSession(), rel));

// ------------------------------------------------------------------ Dateiüberwachung (Textur bearbeiten)

const watchers = new Map(); // key -> {stop}
function stopAllWatchers() {
  for (const w of watchers.values()) w.stop();
  watchers.clear();
}

function watchFile(key, file, onChange) {
  if (watchers.has(key)) watchers.get(key).stop();
  let last = fs.existsSync(file) ? fs.statSync(file).mtimeMs : 0;
  let timer = null;
  const listener = (cur) => {
    if (cur.mtimeMs > last) {
      last = cur.mtimeMs;
      clearTimeout(timer);
      timer = setTimeout(onChange, 1200); // Bildprogramme schreiben oft in mehreren Schritten
    }
  };
  fs.watchFile(file, { interval: 1000 }, listener);
  watchers.set(key, { stop: () => { fs.unwatchFile(file, listener); clearTimeout(timer); } });
}

// ------------------------------------------------------------------ Blender

const blenderSessions = new Map(); // model -> {proc}

/** Blender + Sollumz vorhanden? Sonst verständliche Meldung. */
function requireBlender() {
  if (!settings.blenderPath || !fs.existsSync(settings.blenderPath)) {
    throw new Error('Blender wurde nicht gefunden. Bitte Blender 4.2 oder neuer installieren (blender.org) oder in den Einstellungen den Pfad zu blender.exe angeben.');
  }
  const sz = detect.findSollumz(settings.blenderPath, detect.blenderVersionFromDir(settings.blenderPath));
  if (sz && sz.native === false) throw new Error('In Blender fehlt die Sollumz-Erweiterung „PyMateria“ – ohne kann Sollumz keine GTA-Dateien lesen oder speichern. In Blender: Bearbeiten → Einstellungen → Add-ons → Sollumz aufklappen → bei „PyMateria“ die Lizenz bestätigen und installieren, dann Blender neu starten.');
  if (!sz) throw new Error('Das Blender-Add-on Sollumz ist nicht installiert. Bitte Sollumz in Blender installieren (Bearbeiten → Einstellungen → Add-ons) – Download: github.com/Sollumz/Sollumz/releases');
}

async function openInBlender({ model, ytds }) {
  requireBlender();
  if (blenderSessions.has(model)) throw new Error(`${model} ist bereits in Blender geöffnet.`);
  const sd = sessionDir;
  const prep = await call('blender.prepare', { sessionDir: sd, model, ytds });
  const statusFile = path.join(prep.workDir, 'gta_tool_status.json');
  try { fs.rmSync(statusFile, { force: true }); } catch { /* egal */ }

  const proc = spawn(settings.blenderPath, ['--python', BRIDGE, '--', '--yft', prep.yft, '--export', prep.exportDir, '--status', statusFile], {
    detached: false,
    stdio: 'ignore',
  });
  const entry = { proc, lastExport: 0 };
  blenderSessions.set(model, entry);
  send('blender', { model, state: 'open' });

  let lastErr = null;
  const look = async () => {
    let st;
    try { st = JSON.parse(fs.readFileSync(statusFile, 'utf8')); } catch { return; }
    if (st.event === 'error' && st.error && st.error !== lastErr) {
      lastErr = st.error;
      send('blender', { model, state: 'error', error: st.error });
    }
    if (st.last && st.last > entry.lastExport) {
      entry.lastExport = st.last;
      try {
        const res = await call('blender.apply', { sessionDir: sd, exportDir: prep.exportDir, model, ytds, backupDir: path.join(sd, 'backup') });
        send('blender', { model, state: 'applied', files: res.applied, textures: res.textures || [], warnings: res.warnings || [] });
      } catch (e) {
        send('blender', { model, state: 'error', error: e.message });
      }
    }
  };
  let queue = Promise.resolve();   // nacheinander: „geschlossen“ erst melden, wenn das Übernehmen fertig ist
  const check = () => (queue = queue.then(look, look));
  const poll = setInterval(check, 1000);

  proc.on('exit', async () => {
    clearInterval(poll); await check().catch(() => {});
    blenderSessions.delete(model);
    send('blender', { model, state: 'closed' });
  });
  proc.on('error', (e) => {
    clearInterval(poll);
    blenderSessions.delete(model);
    send('blender', { model, state: 'error', error: `Blender konnte nicht gestartet werden: ${e.message}` });
  });
  return { ok: true, textures: prep.textures };
}

// ------------------------------------------------------------------ IPC

function handle(name, fn) {
  ipcMain.handle(name, async (_e, args) => {
    try { return { ok: true, data: await fn(args || {}) }; }
    catch (e) { logLine(`[${name}] ${e.stack || e.message}`); return { ok: false, error: e.message }; }
  });
}

function registerIpc() {
  handle('app:info', async () => ({ startView, startFiles, version: app.getVersion(), settings, packed: isPacked }));

  handle('settings:get', async () => settings);
  handle('settings:set', async (s) => {
    const gtaChanged = s.gtaPath !== undefined && s.gtaPath !== settings.gtaPath;
    settings = { ...settings, ...s };
    saveSettings();
    if (gtaChanged) await loadKeys();
    if (s.gtaPath !== undefined || s.blenderPath !== undefined) runSetupCheck({ force: false });
    return settings;
  });
  handle('keys:status', async () => call('keys.status'));

  handle('dialog:open', async ({ kind }) => {
    const opts = {
      folder: { title: 'Ordner importieren', properties: ['openDirectory', 'multiSelections'] },
      archive: { title: 'ZIP / RAR öffnen', properties: ['openFile', 'multiSelections'], filters: [{ name: 'Archive (.zip, .rar, .7z)', extensions: ['zip', 'rar', '7z'] }] },
      files: { title: 'Dateien öffnen', properties: ['openFile', 'multiSelections'], filters: [{ name: 'GTA-Dateien', extensions: ['yft', 'ytd', 'meta', 'xml', 'rpf', 'zip', 'rar', '7z', 'gxt2'] }, { name: 'Alle Dateien', extensions: ['*'] }] },
      propfiles: { title: 'Props öffnen', properties: ['openFile', 'multiSelections'], filters: [{ name: 'GTA-Props', extensions: ['ydr', 'yft', 'ytd', 'ytyp', 'ybn', 'rpf', 'zip', 'rar', '7z'] }, { name: 'Alle Dateien', extensions: ['*'] }] },
      weaponfiles: { title: 'Waffen öffnen', properties: ['openFile', 'multiSelections'], filters: [{ name: 'GTA-Waffen', extensions: ['ydr', 'ytd', 'meta', 'xml', 'rpf', 'zip', 'rar', '7z', 'gxt2'] }, { name: 'Alle Dateien', extensions: ['*'] }] },
      animfiles: { title: 'Animationen öffnen', properties: ['openFile', 'multiSelections'], filters: [{ name: 'GTA-Animationen', extensions: ['ycd', 'xml', 'rpf', 'zip', 'rar', '7z'] }, { name: 'Alle Dateien', extensions: ['*'] }] },
      wheelfiles: { title: 'Felgen öffnen', properties: ['openFile', 'multiSelections'], filters: [{ name: 'GTA-Felgen', extensions: ['ydr', 'meta', 'xml', 'rpf', 'zip', 'rar', '7z'] }] },
      wheel3d: { title: '3D-Modell der Felge wählen', properties: ['openFile'], filters: [{ name: '3D-Modell', extensions: ['glb', 'fbx', 'obj', 'stl'] }] },
      animalfiles: { title: 'Tier öffnen', properties: ['openFile', 'multiSelections'], filters: [{ name: 'GTA-Tiere', extensions: ['yft', 'ydd', 'ytd', 'ymt', 'ycd', 'meta', 'xml', 'rpf', 'zip', 'rar', '7z'] }, { name: 'Alle Dateien', extensions: ['*'] }] },
      hairfiles: { title: 'Frisuren oder Bärte öffnen', properties: ['openFile', 'multiSelections'], filters: [{ name: 'GTA-Haare', extensions: ['ydd', 'ytd', 'xml', 'rpf', 'zip', 'rar', '7z'] }, { name: 'Alle Dateien', extensions: ['*'] }] },
      pedfiles: { title: 'Figur öffnen', properties: ['openFile', 'multiSelections'], filters: [{ name: 'GTA-Figuren', extensions: ['yft', 'ydd', 'ytd', 'ymt', 'ycd', 'meta', 'xml', 'rpf', 'zip', 'rar', '7z'] }, { name: 'Alle Dateien', extensions: ['*'] }] },
      mapfiles: { title: 'Karte öffnen', properties: ['openFile', 'multiSelections'], filters: [{ name: 'GTA-Karten', extensions: ['ymap', 'ydr', 'ytd', 'ytyp', 'ybn', 'lua', 'rpf', 'zip', 'rar', '7z'] }] },
      model3d: { title: '3D-Modell wählen', properties: ['openFile'], filters: [{ name: '3D-Modelle (.glb, .gltf, .fbx, .obj, .stl, .blend)', extensions: ['glb', 'gltf', 'fbx', 'obj', 'stl', 'blend'] }] },
      images: { title: 'Bild wählen', properties: ['openFile', 'multiSelections'], filters: [{ name: 'Bilder', extensions: ['png', 'jpg', 'jpeg', 'tga', 'bmp', 'dds', 'tif', 'tiff'] }] },
      image: { title: 'Bild wählen', properties: ['openFile'], filters: [{ name: 'Bilder', extensions: ['png', 'jpg', 'jpeg', 'tga', 'bmp', 'dds', 'tif', 'tiff'] }] },
      liveimages: { title: 'Bild oder Logo wählen', properties: ['openFile', 'multiSelections'], filters: [{ name: 'Bilder', extensions: ['png', 'jpg', 'jpeg', 'webp', 'gif', 'svg', 'tga', 'bmp', 'dds', 'tif', 'tiff'] }] },
      yft: { title: 'Modell wählen', properties: ['openFile'], filters: [{ name: 'GTA-Modell', extensions: ['yft'] }] },
      ytd: { title: 'Texturdatei wählen', properties: ['openFile'], filters: [{ name: 'GTA-Texturen', extensions: ['ytd'] }] },
      resources: { title: 'Ordner „resources“ oder eine Resource wählen', properties: ['openDirectory'] },
      outdir: { title: 'Zielordner wählen', properties: ['openDirectory', 'createDirectory'] },
      ydr: { title: 'Modell wählen (.ydr)', properties: ['openFile'], filters: [{ name: 'GTA-Modell', extensions: ['ydr'] }] },
      partfile: { title: 'Teil wählen (.yft / .ydr)', properties: ['openFile', 'multiSelections'], filters: [{ name: 'GTA-Modell', extensions: ['yft', 'ydr'] }] },
      wav: { title: 'WAV-Datei wählen', properties: ['openFile'], filters: [{ name: 'WAV-Audio', extensions: ['wav'] }] },
      exe: { title: 'Programm wählen', properties: ['openFile'], filters: [{ name: 'Programm', extensions: ['exe'] }] },
      gta: { title: 'GTA-V-Ordner wählen (mit GTA5.exe)', properties: ['openDirectory'] },
    }[kind];
    const importKinds = ['folder', 'archive', 'partfile', 'files', 'animfiles', 'propfiles', 'weaponfiles', 'animalfiles', 'pedfiles', 'wheelfiles', 'wheel3d', 'hairfiles', 'model3d', 'images', 'image', 'liveimages', 'yft', 'ytd', 'wav', 'ydr'];
    const isImport = importKinds.includes(kind);
    const start = isImport ? settings.lastImportDir : kind === 'outdir' ? (settings.lastResourceDir || settings.lastExportDir) : kind === 'resources' ? settings.lastCheckDir : null;
    if (start && fs.existsSync(start)) opts.defaultPath = start;
    const r = await dialog.showOpenDialog(win, opts);
    if (r.canceled || !r.filePaths.length) return [];
    if (isImport) rememberImport(r.filePaths);
    if (kind === 'resources') { settings.lastCheckDir = r.filePaths[0]; saveSettings(); }
    if (kind === 'outdir') { settings.lastResourceDir = r.filePaths[0]; settings.lastExportDir = r.filePaths[0]; saveSettings(); }
    return r.filePaths;
  });

  /** Wird bei jedem Export mitgegeben: damit prüft das Backend, dass keine Original-Karte von GTA im Paket landet. */
  const gameArgs = () => ({ gtaPath: settings.gtaPath || '', worldCache: path.join(app.getPath('userData'), 'gta-welt2.json'), propsCache: path.join(app.getPath('userData'), 'gta-objekte.json') });
  handle('studio:set', async ({ studio }) => { if (sessions[studio] !== undefined) activeStudio = studio; return activeStudio; });

  // ------------------------------------------------ Server-Check
  const cancelFile = () => path.join(TEMP_ROOT, 'check-abbrechen');
  handle('check:scan', async ({ root }) => {
    fs.mkdirSync(TEMP_ROOT, { recursive: true });
    fs.rmSync(cancelFile(), { force: true });
    return call('check.scan', { root, cancelFile: cancelFile(), vanillaCache: path.join(app.getPath('userData'), 'gta-fahrzeugdaten.json') });
  });
  handle('check:cancel', async () => { fs.writeFileSync(cancelFile(), ''); return true; });
  handle('check:fix', async ({ what, ...args }) => {
    if (!['shrink', 'remove', 'manifest', 'renumber'].includes(what)) throw new Error('Unbekannte Reparatur.');
    return call(`check.${what}`, args);
  });
  handle('check:backups', async ({ root }) => call('check.backups', { root }));
  handle('check:undo', async ({ dir }) => call('check.undo', { dir }));
  handle('check:report', async ({ text }) => {
    const r = await dialog.showSaveDialog(win, { title: 'Bericht speichern', defaultPath: path.join(app.getPath('documents'), 'server-check.txt'), filters: [{ name: 'Textdatei', extensions: ['txt'] }] });
    if (r.canceled || !r.filePath) return null;
    fs.writeFileSync(r.filePath, `\uFEFF${text}`);
    return r.filePath;
  });
  /** Reparierte Resource zurück an ihren Platz auf dem Server. dir liegt im geladenen Ordner „local“, der „remoteDir“ entspricht. */
  handle('check:upload', async ({ id, dir, local, remoteDir }) => {
    const rel = path.relative(local, dir);
    if (!rel || rel.startsWith('..') || path.isAbsolute(rel)) throw new Error('Diese Resource wurde nicht vom Server geladen.');
    const up = path.dirname(rel).split(path.sep).filter((x) => x && x !== '.');
    const r = await sftp.upload(id, dir, path.posix.join(remoteDir, ...up));
    return { ...r, name: path.basename(dir) };
  });

  // ------------------------------------------------ MLO
  const propsCache = () => path.join(app.getPath('userData'), 'gta-objekte.json');
  const propsDir = () => path.join(app.getPath('userData'), 'gta-objekte');
  handle('mlo:open', async ({ paths, add }) => {
    rememberImport(paths);
    if (!add || !sessionDir) newSessionDir();
    const opened = await call('session.open', { paths, sessionDir });
    const m = await call('mlo.analyze', { sessionDir });
    // z. B. „kommt doppelt vor“, wenn zwei Ordner gleichnamige Dateien haben
    const extra = ((opened && opened.warnings) || []).filter((w) => !m.warnings.includes(w));
    return { ...m, warnings: [...extra, ...m.warnings], notes: (opened && opened.notes) || [] };
  });
  // „…:analyze“ immer mit der eigenen Sitzung: Blender meldet sich auch zurück, wenn gerade ein anderes Studio offen ist
  handle('mlo:analyze', async () => call('mlo.analyze', { sessionDir: sessions.mlo }));
  handle('mlo:scene', async ({ key }) => call('mlo.scene', { sessionDir, key, propsCache: propsCache() }));
  handle('mlo:gtaYtds', async ({ file }) => call('mlo.gtaYtds', { sessionDir, file, gtaPath: settings.gtaPath || '', propsCache: propsCache(), propsDir: propsDir() }));
  handle('mlo:archGlb', async ({ name, version }) => {
    const out = path.join(sessionDir, 'vorschau', 'mlo', `${name.replace(/[^\w.-]/g, '_')}-${version || 0}.glb`);
    if (!fs.existsSync(out)) {
      await call('mlo.archGlb', { sessionDir, name, gtaPath: settings.gtaPath || '', propsCache: propsCache(), propsDir: propsDir(), outFile: out });
    }
    return { glb: fs.readFileSync(out) };
  });
  handle('mlo:collision', async ({ ybn, pos, rot, clipMin, clipMax }) => {
    const out = path.join(sessionDir, 'vorschau', 'kollision', `${path.basename(ybn)}-${Date.now()}.glb`);
    const info = await call('mlo.collisionGlb', { ybn: abs(ybn), outFile: out, mloPos: pos || null, mloRot: rot || null, clipMin: clipMin || null, clipMax: clipMax || null });
    const glb = fs.readFileSync(out);
    fs.rm(out, { force: true }, () => {});
    return { ...info, glb };
  });
  // Rückgängig im MLO Studio: vor jeder Änderung am Interior wird die YTYP gemerkt. Hat etwas anderes die Datei inzwischen
  // geändert (Blender, neu gebaut …), passen die Stände nicht mehr zusammen und werden verworfen.
  const mloSteps = new Map();   // Datei -> { undo: [Buffer], redo: [Buffer], now: Buffer }
  const mloFile = (key) => path.join(sessionDir, String(key).split('|')[0]);
  const mloHist = (key) => {
    const f = mloFile(key), cur = fs.existsSync(f) ? fs.readFileSync(f) : null;
    let s = mloSteps.get(f);
    if (!s || !cur || !s.now.equals(cur)) { s = { undo: [], redo: [], now: cur }; if (cur) mloSteps.set(f, s); }
    return { f, s };
  };
  const mloEdit = (key, fn) => async () => {
    const { f, s } = mloHist(key), before = s.now;
    try { return await fn(); } finally {
      const after = fs.existsSync(f) ? fs.readFileSync(f) : null;
      if (after && before && !after.equals(before)) { s.undo.push(before); if (s.undo.length > 60) s.undo.shift(); s.redo = []; s.now = after; }
    }
  };
  const byNumber = (l) => [...l].sort((p, q) => String(q).localeCompare(String(p), 'de', { numeric: true }));   // hinten zuerst, dann bleiben die Nummern gültig
  handle('mlo:undoState', async ({ key }) => { const { s } = mloHist(key); return { undo: s.undo.length, redo: s.redo.length }; });
  handle('mlo:undo', async ({ key, redo }) => {
    const { f, s } = mloHist(key), from = redo ? s.redo : s.undo, to = redo ? s.undo : s.redo;
    if (!from.length) return { done: false };
    const next = from.pop();
    to.push(s.now); fs.writeFileSync(f, next); s.now = next;
    return { done: true };
  });
  const setOne = (a, i) => call('mlo.setEntity', { sessionDir, key: a.key, id: i.id, pos: i.pos || null, rot: i.rot || null, scale: i.scale || null, backupDir: backupDir() });
  handle('mlo:setEntity', async (a) => mloEdit(a.key, async () => { let r; for (const i of a.items || [a]) r = await setOne(a, i); return r; })());
  const addOne = (a, i) => call('mlo.addEntity', { sessionDir, key: a.key, name: i.name || '', pos: i.pos || null, rot: i.rot || null, room: i.room ?? -1, copyFrom: i.copyFrom || '', backupDir: backupDir() });
  handle('mlo:addEntity', async (a) => mloEdit(a.key, async () => { if (!a.items) return addOne(a, a); const ids = []; for (const i of a.items) ids.push((await addOne(a, i)).id); return { ids }; })());
  handle('mlo:deleteEntity', async (a) => mloEdit(a.key, async () => { let r; for (const id of byNumber(a.ids || [a.id])) r = await call('mlo.deleteEntity', { sessionDir, key: a.key, id, backupDir: backupDir() }); return r; })());
  handle('mlo:furnishInfo', async (a) => call('mlo.furnishInfo', { sessionDir: sessionDir || '', key: (a && a.key) || '' }));
  handle('mlo:furnish', async (a) => mloEdit(a.key, () => call('mlo.furnish', { sessionDir, key: a.key, room: a.room, preset: a.preset || '', level: a.level || 2, seed: a.seed || 1, propsCache: propsCache(), backupDir: backupDir() }))());
  handle('mlo:swapArchetype', async (a) => mloEdit(a.key, () => call('mlo.swapArchetype', { sessionDir, key: a.key, id: a.id || '', from: a.from || '', to: a.to, backupDir: backupDir() }))());
  handle('mlo:ownCopy', async (a) => {
    const root = openSession();
    if (!fs.existsSync(path.join(root, 'stream'))) throw new Error('Es ist kein MLO geöffnet.');
    return call('mlo.ownCopy', { sessionDir, key: a.key, id: a.id || '', all: a.all ? 'true' : 'false', from: a.from, name: a.name, gtaPath: settings.gtaPath || '', propsCache: propsCache(), propsDir: propsDir(), backupDir: backupDir() });
  });
  handle('mlo:setPlacement', async (a) => call('mlo.setPlacement', { ...gameArgs(), sessionDir, ymap: a.ymap, index: a.index || 0, pos: a.pos, rot: a.rot, backupDir: backupDir() }));
  handle('mlo:importModel', async ({ key }) => {
    const r = await dialog.showOpenDialog(win, { title: 'Eigenes Modell wählen (.ydr)', properties: ['openFile'], defaultPath: settings.lastImportDir, filters: [{ name: 'GTA-Modell', extensions: ['ydr'] }] });
    if (r.canceled) return null;
    rememberImport(r.filePaths);
    const ydr = r.filePaths[0];
    const sameYtd = path.join(path.dirname(ydr), path.basename(ydr, '.ydr') + '.ytd');
    let ytd = fs.existsSync(sameYtd) ? sameYtd : null;
    if (!ytd) {
      const t = await dialog.showOpenDialog(win, { title: 'Passende Texturdatei (.ytd) wählen – optional, „Abbrechen“ wenn eingebettet', properties: ['openFile'], defaultPath: path.dirname(ydr), filters: [{ name: 'GTA-Texturen', extensions: ['ytd'] }] });
      if (!t.canceled) ytd = t.filePaths[0];
    }
    return call('mlo.importModel', { sessionDir, key, ydr, ytd: ytd || '', backupDir: backupDir() });
  });
  // GTA-Welt für die 3D-Platzierung
  const worldCache = () => path.join(app.getPath('userData'), 'gta-welt2.json');
  const buildWorld = async () => {
    // Der Objekt-Katalog wird für die Fundstellen (Häuser, Wohnwagen …) gebraucht
    const st = await call('props.status', { cacheFile: propsCache() }).catch(() => null);
    if (!st || !st.built) await call('props.build', { gtaPath: settings.gtaPath || '', cacheFile: propsCache() });
    const r = await call('world.build', { gtaPath: settings.gtaPath || '', cacheFile: worldCache(), propsCache: propsCache() });
    try { fs.rmSync(path.join(app.getPath('userData'), 'gta-welt.json'), { force: true }); } catch { /* alter Zwischenspeicher, stört nicht */ }
    return r;
  };
  handle('world:status', async () => call('world.status', { cacheFile: worldCache() }));
  handle('world:build', buildWorld);
  handle('world:area', async ({ x, y, radius }) => call('world.area', { gtaPath: settings.gtaPath || '', cacheFile: worldCache(), propsCache: propsCache(), x, y, radius: radius || 120, max: 1500 }));
  const archGlbFile = async (name) => {
    const out = path.join(app.getPath('userData'), 'gta-objekte-glb', `${String(name).replace(/[^\w.-]/g, '_')}.glb`);
    if (!fs.existsSync(out)) await call('world.archGlb', { gtaPath: settings.gtaPath || '', propsCache: propsCache(), propsDir: propsDir(), name, outFile: out });
    return out;
  };
  handle('world:archGlb', async ({ name }) => ({ glb: fs.readFileSync(await archGlbFile(name)) }));
  /** Umliegende GTA-Gebäude für Blender (nur Referenz): GLB-Datei je Modell und alle Platzierungen. */
  async function surroundingsFile(work, pos, size, place, mloRefs) {
    const file = path.join(work, 'umgebung.json');
    const mlo = mloRefs ? await mloReferenceGlbs(work, mloRefs, place && place.inst) : [];
    if (!pos) {   // Position in der Welt unbekannt → nur das Interior als Referenz
      fs.writeFileSync(file, JSON.stringify({ models: [], place: place || null, mlo }));
      return { file, count: 0, failed: 0, mlo: mlo.length };
    }
    const st = await call('world.status', { cacheFile: worldCache() }).catch(() => null);
    if (!st || !st.built) await buildWorld();
    const radius = Math.max(40, Math.hypot(size[0], size[1]) / 2 + 30);
    const area = await call('world.area', { gtaPath: settings.gtaPath || '', cacheFile: worldCache(), propsCache: propsCache(), x: pos[0], y: pos[1], radius, max: 600 });
    const byName = new Map();
    for (const e of area.entities) { if (!byName.has(e.name)) byName.set(e.name, []); byName.get(e.name).push({ position: e.position, rotation: e.rotation, scale: e.scale }); }
    const models = [];
    let n = 0, failed = 0;
    for (const name of area.archetypes) {
      n++;
      send('progress', { text: `Umliegende Gebäude für Blender: ${n} / ${area.archetypes.length} …`, percent: Math.round((100 * n) / area.archetypes.length) });
      try { models.push({ name, glb: await archGlbFile(name), entities: byName.get(name) }); } catch { failed++; }
    }
    fs.writeFileSync(file, JSON.stringify({ models, place: place || null, mlo }));
    return { file, count: area.entities.length, failed, mlo: mlo.length };
  }
  /** Rest des Interiors als GLB (Koordinaten relativ zum Interior): eigene Modelle, GTA-Objekte, Kollisionen. */
  async function mloReferenceGlbs(work, refs, inst) {
    const dir = path.join(work, 'referenz');
    fs.mkdirSync(dir, { recursive: true });
    const out = [];
    const total = (refs.models || []).length + (refs.gta || []).length + (refs.collisions || []).length;
    let n = 0;
    const step = () => send('progress', { text: `Interior-Teile für Blender: ${++n} / ${total} …`, percent: Math.round((100 * n) / Math.max(1, total)) });
    const safe = (s) => String(s).replace(/[^\w.-]/g, '_');
    for (const m of refs.models || []) {
      step();
      const glb = path.join(dir, `${safe(path.basename(m.file))}.glb`);
      try {
        await call('model.glb', { file: abs(m.file), ytds: (m.ytds || []).map(abs), outFile: glb, attachYft: null, attachBone: null, livery: null, hideBones: [], variantTexture: 'false' });
        out.push({ kind: 'model', name: path.basename(m.file), glb, entities: m.entities });
      } catch (e) { logLine(`Referenz ${m.file}: ${e.message}`); }
    }
    for (const g of refs.gta || []) {
      step();
      try { out.push({ kind: 'model', name: g.name, glb: await archGlbFile(g.name), entities: g.entities }); } catch { /* nicht darstellbar */ }
    }
    for (const c of refs.collisions || []) {
      step();
      const glb = path.join(dir, `${safe(path.basename(c))}.glb`);
      try {
        await call('mlo.collisionGlb', { ybn: abs(c), outFile: glb, mloPos: inst ? inst.pos : null, mloRot: inst ? inst.rot : null, clipMin: null, clipMax: null });
        out.push({ kind: 'collision', name: path.basename(c), glb, entities: [{ position: [0, 0, 0], rotation: [0, 0, 0, 1], scale: [1, 1] }] });
      } catch (e) { logLine(`Referenz ${c}: ${e.message}`); }
    }
    return out;
  }

  // Neues Interior: Karte, Bodenhöhe, Blender
  handle('map:glb', async () => {
    const out = path.join(app.getPath('userData'), 'karte2.glb');
    await call('map.build', { gtaPath: settings.gtaPath || '', outFile: out });
    return { glb: fs.readFileSync(out) };
  });
  handle('map:height', async ({ x, y }) => call('map.height', { gtaPath: settings.gtaPath || '', x, y, flipY: 'false' }));
  const blendSource = (n) => path.join(app.getPath('userData'), 'blender-quellen', `${n}.blend`);
  handle('mlo:blendSource', async ({ name }) => ({ exists: fs.existsSync(blendSource(String(name || '').toLowerCase())) }));
  handle('mlo:newInBlender', async ({ name, pos, heading, size, reopen, surroundings, doubleDoor }) => {
    requireBlender();
    const n = String(name || '').trim().toLowerCase();
    if (!/^[a-z0-9_-]{1,50}$/.test(n)) throw new Error('Bitte einen gültigen Namen eingeben (a–z, 0–9, _ und -).');
    const key = `newmlo:${n}`;
    if (blenderSessions.has(key)) throw new Error('Dieses Interior ist bereits in Blender geöffnet.');
    if (!sessionDir) newSessionDir();
    const sd = sessionDir;
    const work = path.join(sd, 'blender', `neu_mlo_${n}`);
    const exportDir = path.join(work, 'out');
    const statusFile = path.join(work, 'status.json');
    fs.mkdirSync(work, { recursive: true });
    try { fs.rmSync(statusFile, { force: true }); } catch { /* egal */ }
    let doors = [];
    try { doors = await call('mlo.doorList', { propsCache: propsCache() }); } catch { doors = []; }
    const doorsFile = path.join(work, 'tueren.json');
    fs.writeFileSync(doorsFile, JSON.stringify(doors));
    const blend = blendSource(n);
    fs.mkdirSync(path.dirname(blend), { recursive: true });
    const p = (pos || [0, 0, 0]).map(Number);
    const s3 = (size || [10, 8, 3.5]).map(Number);
    const args = [];
    if (reopen && fs.existsSync(blend)) args.push(blend);
    args.push('--python', BRIDGE, '--', '--new-mlo', n, '--pos', p.join(','), '--heading', String(Number(heading) || 0), '--size', s3.join(','), ...(doubleDoor ? ['--double', '1'] : []),
      '--doors', doorsFile, '--blend-save', blend, '--export', exportDir, '--status', statusFile);
    let envInfo = null;
    if (surroundings !== false) {
      try {
        envInfo = await surroundingsFile(work, p, s3);
        args.push('--surroundings', envInfo.file);
      } catch (e) { envInfo = { error: e.message }; logLine(`Umgebung für Blender nicht geladen: ${e.message}`); }
    }
    const proc = spawn(settings.blenderPath, args, { detached: false, stdio: 'ignore' });
    const entry = { proc, lastExport: 0 };
    blenderSessions.set(key, entry);
    let lastErr = null;
    const look = async () => {
      let st;
      try { st = JSON.parse(fs.readFileSync(statusFile, 'utf8')); } catch { return; }
      if (st.event === 'error' && st.error && st.error !== lastErr) { lastErr = st.error; send('blender', { model: key, state: 'error', error: st.error, studio: 'mlo' }); }
      if (st.last && st.last > entry.lastExport) {
        entry.lastExport = st.last;
        try {
          const res = await call('mlo.applyNew', { sessionDir: sd, exportDir, name: n, backupDir: path.join(sd, 'backup') });
          send('blender', { model: key, state: 'applied', name: n, warnings: res.warnings || [], files: [], studio: 'mlo' });
        } catch (e) { send('blender', { model: key, state: 'error', error: e.message, studio: 'mlo' }); }
      }
    };
    let queue = Promise.resolve();   // nacheinander: „geschlossen“ erst melden, wenn das Übernehmen fertig ist
    const check = () => (queue = queue.then(look, look));
    const poll = setInterval(check, 1000);
    proc.on('exit', async () => { clearInterval(poll); await check().catch(() => {}); blenderSessions.delete(key); send('blender', { model: key, state: 'closed', studio: 'mlo' }); });
    proc.on('error', (e) => { clearInterval(poll); blenderSessions.delete(key); send('blender', { model: key, state: 'error', error: e.message, studio: 'mlo' }); });
    return { ok: true, key, reopened: !!(reopen && fs.existsSync(blend)), surroundings: envInfo };
  });
  // Häuser, Wohnwagen, Container, Hütten … aus der GTA-Karte begehbar machen
  const walkArgs = () => ({ gtaPath: settings.gtaPath || '', worldCache: worldCache(), propsCache: propsCache(), propsDir: propsDir() });
  handle('walkin:spots', async () => call('walkin.spots', { worldCache: worldCache() }));
  handle('walkin:doors', async () => call('mlo.doorList', { propsCache: propsCache() }));
  handle('walkin:look', async ({ name, pos, dir, doors }) => call('walkin.look', { ...walkArgs(), name, pos, dir: dir || null, doors: doors || null }));
  handle('walkin:fit', async ({ door, doorType, arch, floors, room, windows, keep }) => call('walkin.fit', { ...walkArgs(), door, doorType: doorType || 'original', arch: arch || null, floors: Number(floors) || 0, room: room || null, windows: windows || null, keep: keep || null }));
  handle('walkin:shape', async ({ plan, mode, auto, add, snap, sides }) => call('walkin.shape', { ...walkArgs(), plan, mode: mode || 'offen', auto: !!auto, add: Number.isInteger(add) ? add : -1, snap: snap || null, sides: sides || null }));
  handle('walkin:list', async () => (sessions.mlo ? call('walkin.list', { sessionDir: sessions.mlo }) : { plans: [] }));
  handle('walkin:build', async ({ plan }) => {
    const n = String((plan && plan.name) || '').trim().toLowerCase();
    if (!/^[a-z0-9_-]{1,40}$/.test(n)) throw new Error('Bitte einen gültigen Namen eingeben (a–z, 0–9, _ und -).');
    if (!sessionDir) newSessionDir();
    return call('walkin.build', { ...walkArgs(), sessionDir, plan: { ...plan, name: n }, backupDir: backupDir() });
  });
  handle('walkin:remove', async ({ name }) => call('walkin.remove', { ...walkArgs(), sessionDir: openSession(), name, backupDir: backupDir() }));
  handle('mlo:export', async ({ outDir, resourceName }) => {
    rememberExportDir(outDir);
    return call('mlo.export', { ...gameArgs(), sessionDir, outDir, resourceName });
  });
  // Frühere Exporte dieses Tools enthielten umgeschriebene Original-Karten: suchen und in eine eigene Karte umwandeln
  handle('mlo:oldMaps', async () => (sessions.mlo ? call('mlo.oldMaps', { ...gameArgs(), sessionDir: sessions.mlo }) : { files: [] }));
  handle('mlo:convertMaps', async () => call('mlo.convertMaps', { ...gameArgs(), sessionDir: sessions.mlo, backupDir: path.join(sessions.mlo, 'backup') }));
  handle('props:status', async () => call('props.status', { cacheFile: propsCache() }));
  handle('props:build', async () => call('props.build', { gtaPath: settings.gtaPath || '', cacheFile: propsCache() }));
  handle('props:search', async ({ term }) => call('props.search', { cacheFile: propsCache(), term, max: 300 }));
  handle('mlo:blender', async ({ file, ytds, studio: st, surroundings }) => {
    const studio = st || 'mlo';
    requireBlender();
    if (blenderSessions.has(file)) throw new Error('Diese Datei ist bereits in Blender geöffnet.');
    const sd = sessionDir;
    const work = path.join(sd, 'blender', path.basename(file).replace(/[^\w.-]/g, '_'));
    const prep = await call('blender.prepareFile', { sessionDir: sd, file, workDir: path.join(work, 'in'), ytds: ytds || [] });
    const exportDir = path.join(work, 'out');
    const statusFile = path.join(work, 'status.json');
    try { fs.rmSync(statusFile, { force: true }); } catch { /* alter Stand einer früheren Blender-Sitzung */ }
    const bargs = ['--python', BRIDGE, '--', '--file', prep.file, '--export', exportDir, '--status', statusFile];
    let envInfo = null;
    // Umliegende GTA-Gebäude zur Orientierung (center = Weltposition, place = wie die Datei in der Welt liegt)
    if (surroundings && surroundings.place) {
      try {
        envInfo = await surroundingsFile(work, surroundings.center || null, surroundings.size || [40, 40], surroundings.place, surroundings.mlo);
        bargs.push('--surroundings', envInfo.file);
      } catch (e) { envInfo = { error: e.message }; logLine(`Umgebung für Blender nicht geladen: ${e.message}`); }
    }
    const proc = spawn(settings.blenderPath, bargs, { detached: false, stdio: 'ignore' });
    const entry = { proc, lastExport: 0 };
    blenderSessions.set(file, entry);
    let lastErr = null;
    const look = async () => {
      let st;
      try { st = JSON.parse(fs.readFileSync(statusFile, 'utf8')); } catch { return; }
      if (st.event === 'error' && st.error && st.error !== lastErr) { lastErr = st.error; send('blender', { model: file, state: 'error', error: st.error, studio }); }
      if (st.last && st.last > entry.lastExport) {
        entry.lastExport = st.last;
        try {
          const res = await call('blender.applyFile', { sessionDir: sd, file, exportDir, ytds: ytds || [], backupDir: path.join(sd, 'backup') });
          send('blender', { model: file, state: 'applied', files: [res.applied], textures: res.textures, changed: res.changed, warnings: res.warnings, studio });
        } catch (e) { send('blender', { model: file, state: 'error', error: e.message, studio }); }
      }
    };
    let queue = Promise.resolve();   // nacheinander: „geschlossen“ erst melden, wenn das Übernehmen fertig ist
    const check = () => (queue = queue.then(look, look));
    const poll = setInterval(check, 1000);
    proc.on('exit', async () => { clearInterval(poll); await check().catch(() => {}); blenderSessions.delete(file); send('blender', { model: file, state: 'closed', studio }); });
    proc.on('error', (e) => { clearInterval(poll); blenderSessions.delete(file); send('blender', { model: file, state: 'error', error: e.message, studio }); });
    return { ok: true, surroundings: envInfo };
  });

  // ------------------------------------------------ Kleidung
  const freemodeDir = () => path.join(app.getPath('userData'), 'freemode');
  const catalogFile = () => path.join(freemodeDir(), 'gta-kleidung.json');
  handle('clothing:open', async ({ paths, add }) => {
    rememberImport(paths);
    await stageOpen(paths);
    const m = await call('clothing.analyze', { sessionDir: stage.dir, cacheFile: catalogFile() });
    if (m.items.length > 1) return { choose: true, dir: stage.dir, items: m.items, loaded: await loadedIds() };
    // Keine Kleidung darin: Offenes nicht wegwerfen. Beim Hinzufügen können es aber einzelne Texturen für ein offenes Teil sein.
    if (!m.items.length && !add && sessionDir) { dropStage(); return { items: [], nothing: true }; }
    return takeClothing(null, add);
  });
  const loadedIds = async () => (sessionDir ? (await call('clothing.analyze', { sessionDir, cacheFile: catalogFile() })).items.map((i) => i.id) : []);
  async function takeClothing(keep, add) {
    const r = await stageTake('pack.keepClothing', keep, add);
    return { ...await call('clothing.analyze', { sessionDir, cacheFile: catalogFile() }), notes: r.notes, taken: keep };
  }
  handle('clothing:take', async ({ keep, add }) => takeClothing(keep, add));
  handle('clothing:new', async () => { if (!sessionDir) newSessionDir(); return call('clothing.analyze', { sessionDir, cacheFile: catalogFile() }); });
  handle('clothing:analyze', async () => call('clothing.analyze', { sessionDir: sessions.clothing, cacheFile: catalogFile() }));
  handle('clothing:base', async () => call('freemode.base', { gtaPath: settings.gtaPath || '', cacheDir: path.join(freemodeDir(), 'koerper') }));
  handle('clothing:toAddon', async ({ ids, collection }) => call('clothing.toAddon', { sessionDir, ids, collection, backupDir: backupDir() }));
  handle('clothing:toReplace', async ({ id, index }) => call('clothing.toReplace', { sessionDir, id, index, backupDir: backupDir() }));
  handle('clothing:setGender', async ({ id, gender }) => call('clothing.setGender', { sessionDir, id, gender, backupDir: backupDir() }));
  handle('clothing:delete', async ({ id }) => call('clothing.delete', { sessionDir, id, backupDir: backupDir() }));
  handle('clothing:addVariant', async ({ id, images }) => call('clothing.addVariant', { sessionDir, id, images, backupDir: backupDir() }));
  handle('clothing:removeVariant', async ({ id, file }) => call('clothing.removeVariant', { sessionDir, id, file, backupDir: backupDir() }));
  handle('clothing:transform', async (a) => call('clothing.transform', { sessionDir, id: a.id, dx: a.dx, dy: a.dy, dz: a.dz, scale: a.scale, backupDir: backupDir() }));
  handle('clothing:uv', async ({ file, ytd, mode, size }) => {
    let outFile;
    const stem = path.basename(file, '.ydd').replace(/^.*\^/, '');
    if (mode === 'save') {
      const r = await dialog.showSaveDialog(win, {
        title: 'UV-Vorlage speichern',
        defaultPath: path.join(settings.lastExportDir || app.getPath('desktop'), `${stem}_uv.png`),
        filters: [{ name: 'PNG', extensions: ['png'] }],
      });
      if (r.canceled) return null;
      outFile = r.filePath;
      settings.lastExportDir = path.dirname(outFile); saveSettings();
    } else {
      outFile = path.join(sessionDir, 'bearbeiten', 'uv', `${stem}_uv.png`);
    }
    const res = await call('clothing.uv', { ydd: abs(file), size: size || 2048, outFile, bgYtd: ytd ? abs(ytd) : null });
    if (mode === 'edit') await openInEditor(outFile);
    return res;
  });
  handle('clothing:catalogStatus', async () => call('freemode.catalogStatus', { cacheFile: catalogFile() }));
  handle('clothing:catalogBuild', async () => call('freemode.catalogBuild', { gtaPath: settings.gtaPath || '', cacheFile: catalogFile() }));
  handle('clothing:browse', async ({ ped, comp, coll }) => call('freemode.browse', { cacheFile: catalogFile(), ped, comp, coll: coll === undefined ? null : coll }));
  handle('clothing:gtaPreview', async ({ id }) => call('freemode.preview', {
    gtaPath: settings.gtaPath || '', cacheFile: catalogFile(), id, outDir: path.join(TEMP_ROOT, 'gta-vorschau', id.replace(/[^\w.-]/g, '_')),
  }));
  handle('clothing:addFromGta', async ({ catalogId, collection, keepTextures, replace }) => {
    if (!sessionDir) newSessionDir();
    return call('clothing.addFromGta', { sessionDir, gtaPath: settings.gtaPath || '', cacheFile: catalogFile(), catalogId, collection: collection || '', keepTextures: keepTextures ? 'true' : 'false', replace: replace ? 'true' : 'false' });
  });
  handle('clothing:export', async ({ outDir, resourceName }) => {
    rememberExportDir(outDir);
    return call('clothing.export', { ...gameArgs(), sessionDir, outDir, resourceName });
  });
  handle('clothing:gender', async ({ id }) => {
    // Läuft komplett im Backend (C#, ohne Blender)
    const base = await call('freemode.base', { gtaPath: settings.gtaPath || '', cacheDir: path.join(freemodeDir(), 'koerper') });
    const work = path.join(sessionDir, 'umwandeln', String(Date.now()));
    const prep = await call('clothing.prepareWork', { sessionDir, id, workDir: path.join(work, 'in') });
    const src = prep.gender === 'f' ? 'mp_f_freemode_01' : 'mp_m_freemode_01';
    const dst = prep.gender === 'f' ? 'mp_m_freemode_01' : 'mp_f_freemode_01';
    send('progress', { text: 'Das Kleidungsstück wird an den anderen Körper angepasst …', percent: 10 });
    const r = await call('clothing.genderConvert', {
      model: prep.file, sourceSkel: base[src].skeleton, targetSkel: base[dst].skeleton,
      sourceBase: base[src].dir, targetBase: base[dst].dir, outFile: path.join(work, 'out', `${prep.stem}.ydd`),
    });
    const applied = await call('clothing.genderApply', { sessionDir, id, file: r.file });
    return { ...applied, report: r };
  });
  handle('clothing:blender', async ({ id, ytd }) => {
    requireBlender();
    if (blenderSessions.has(id)) throw new Error('Dieses Kleidungsstück ist bereits in Blender geöffnet.');
    const sd = sessionDir;
    const base = await call('freemode.base', { gtaPath: settings.gtaPath || '', cacheDir: path.join(freemodeDir(), 'koerper') });
    const work = path.join(sd, 'blender', id.replace(/[^\w.-]/g, '_'));
    const prep = await call('clothing.prepareWork', { sessionDir: sd, id, workDir: path.join(work, 'in'), ytd });
    const ped = prep.gender === 'f' ? 'mp_f_freemode_01' : 'mp_m_freemode_01';
    const body = base[ped].parts.filter((x) => x.comp !== prep.comp).map((x) => x.model).join(';');
    const exportDir = path.join(work, 'out');
    const statusFile = path.join(work, 'status.json');
    try { fs.rmSync(statusFile, { force: true }); } catch { /* alter Stand einer früheren Blender-Sitzung */ }
    const proc = spawn(settings.blenderPath, ['--python', BRIDGE, '--', '--ydd', prep.file, '--skeleton', base[ped].skeleton,
      '--body', body, '--export', exportDir, '--status', statusFile], { detached: false, stdio: 'ignore' });
    const entry = { proc, lastExport: 0 };
    blenderSessions.set(id, entry);
    let lastErr = null;
    const look = async () => {
      let st;
      try { st = JSON.parse(fs.readFileSync(statusFile, 'utf8')); } catch { return; }
      if (st.event === 'error' && st.error && st.error !== lastErr) { lastErr = st.error; send('blender', { model: id, state: 'error', error: st.error }); }
      if (st.last && st.last > entry.lastExport) {
        entry.lastExport = st.last;
        try {
          const res = await call('clothing.applyWork', { sessionDir: sd, id, exportDir, ytd: ytd || '', backupDir: path.join(sd, 'backup') });
          send('blender', { model: id, state: 'applied', files: [res.applied], textures: res.textures, changed: res.changed, warnings: res.warnings, studio: 'clothing' });
        } catch (e) { send('blender', { model: id, state: 'error', error: e.message }); }
      }
    };
    let queue = Promise.resolve();   // nacheinander: „geschlossen“ erst melden, wenn das Übernehmen fertig ist
    const check = () => (queue = queue.then(look, look));
    const poll = setInterval(check, 1000);
    proc.on('exit', async () => { clearInterval(poll); await check().catch(() => {}); blenderSessions.delete(id); send('blender', { model: id, state: 'closed' }); });
    proc.on('error', (e) => { clearInterval(poll); blenderSessions.delete(id); send('blender', { model: id, state: 'error', error: e.message }); });
    return { ok: true };
  });

  // ------------------------------------------------ Props
  handle('prop:open', async ({ paths, add }) => {
    rememberImport(paths);
    if (!add || !sessionDir) newSessionDir();
    const r = await call('session.open', { paths, sessionDir });
    const model = await call('prop.analyze', { sessionDir });
    return { ...model, warnings: [...(r.warnings || []).filter((w) => !/keine verwendbaren/.test(w)), ...model.warnings] };
  });
  handle('prop:new', async () => { if (!sessionDir) newSessionDir(); return call('prop.analyze', { sessionDir }); });
  handle('prop:analyze', async () => call('prop.analyze', { sessionDir: sessions.prop }));
  handle('prop:details', async ({ file }) => call('prop.details', { sessionDir, file }));
  handle('prop:ensureArchetypes', async ({ ytypName }) => call('prop.ensureArchetypes', { sessionDir, ytypName: ytypName || '', backupDir: backupDir() }));
  handle('prop:setLod', async ({ name, lodDist }) => call('prop.setLod', { sessionDir, name, lodDist, backupDir: backupDir() }));
  handle('prop:rename', async ({ name, newName }) => call('prop.rename', { sessionDir, name, newName, backupDir: backupDir() }));
  handle('prop:delete', async ({ name }) => call('prop.delete', { sessionDir, name, backupDir: backupDir() }));
  handle('prop:addFromGta', async ({ gtaName, newName }) => {
    if (!sessionDir) newSessionDir();
    return call('prop.addFromGta', { sessionDir, gtaPath: settings.gtaPath || '', propsCache: propsCache(), propsDir: propsDir(), gtaName, newName, ytypName: '', backupDir: backupDir() });
  });
  handle('prop:gtaPreview', async ({ name }) => {
    const out = path.join(TEMP_ROOT, 'gta-vorschau', 'props', `${String(name).replace(/[^\w.-]/g, '_')}.glb`);
    if (!sessionDir) newSessionDir();
    fs.mkdirSync(path.join(sessionDir, 'stream'), { recursive: true });
    if (!fs.existsSync(out)) await call('mlo.archGlb', { sessionDir, name, gtaPath: settings.gtaPath || '', propsCache: propsCache(), propsDir: propsDir(), outFile: out });
    return { glb: fs.readFileSync(out) };
  });
  handle('prop:newInBlender', async ({ name }) => {
    requireBlender();
    const n = String(name || '').trim().toLowerCase();
    if (!/^[a-z0-9_-]{1,60}$/.test(n)) throw new Error('Bitte einen gültigen Namen eingeben (a–z, 0–9, _ und -).');
    const key = `new:${n}`;
    if (blenderSessions.has(key)) throw new Error('Dieses Prop ist bereits in Blender geöffnet.');
    if (!sessionDir) newSessionDir();
    const sd = sessionDir;
    const work = path.join(sd, 'blender', `neu_${n}`);
    const exportDir = path.join(work, 'out');
    const statusFile = path.join(work, 'status.json');
    fs.mkdirSync(work, { recursive: true });
    try { fs.rmSync(statusFile, { force: true }); } catch { /* egal */ }
    const proc = spawn(settings.blenderPath, ['--python', BRIDGE, '--', '--new-prop', n, '--export', exportDir, '--status', statusFile], { detached: false, stdio: 'ignore' });
    const entry = { proc, lastExport: 0 };
    blenderSessions.set(key, entry);
    let lastErr = null;
    const look = async () => {
      let st;
      try { st = JSON.parse(fs.readFileSync(statusFile, 'utf8')); } catch { return; }
      if (st.event === 'error' && st.error && st.error !== lastErr) { lastErr = st.error; send('blender', { model: key, state: 'error', error: st.error, studio: 'prop' }); }
      if (st.last && st.last > entry.lastExport) {
        entry.lastExport = st.last;
        try {
          const res = await call('prop.applyNew', { sessionDir: sd, exportDir, name: n, backupDir: path.join(sd, 'backup') });
          send('blender', { model: key, state: 'applied', files: [res.file], name: n, studio: 'prop' });
        } catch (e) { send('blender', { model: key, state: 'error', error: e.message, studio: 'prop' }); }
      }
    };
    let queue = Promise.resolve();   // nacheinander: „geschlossen“ erst melden, wenn das Übernehmen fertig ist
    const check = () => (queue = queue.then(look, look));
    const poll = setInterval(check, 1000);
    proc.on('exit', async () => { clearInterval(poll); await check().catch(() => {}); blenderSessions.delete(key); send('blender', { model: key, state: 'closed', studio: 'prop' }); });
    proc.on('error', (e) => { clearInterval(poll); blenderSessions.delete(key); send('blender', { model: key, state: 'error', error: e.message, studio: 'prop' }); });
    return { ok: true, key };
  });
  handle('prop:export', async ({ outDir, resourceName, testCommand }) => {
    rememberExportDir(outDir);
    return call('prop.export', { ...gameArgs(), sessionDir, outDir, resourceName, testCommand: testCommand ? 'true' : 'false', backupDir: backupDir() });
  });

  // ------------------------------------------------ Waffen
  handle('weapon:open', async ({ paths, add }) => {
    rememberImport(paths);
    if (!add || !sessionDir) newSessionDir();
    const r = await call('session.open', { paths, sessionDir });
    // mehrere Skin-Resources zusammen geöffnet → zu einer vereinen (sonst überschreiben sie sich im Spiel)
    const mg = await call('weapon.skinMerge', { sessionDir });
    const model = await call('weapon.analyze', { sessionDir });
    return { ...model, merged: mg.merged, warnings: [...(r.warnings || []).filter((w) => !/keine verwendbaren/.test(w)), ...model.warnings] };
  });
  handle('weapon:analyze', async () => call('weapon.analyze', { sessionDir: sessions.weapon }));
  handle('weapon:setLabel', async ({ weapon, text }) => call('weapon.setLabel', { sessionDir, weapon, text, backupDir: backupDir() }));
  // Normales Modell auch als Hochdetail-Modell (_hi, in der Hand/Ego-Perspektive) übernehmen
  handle('weapon:copyToHi', async ({ file, hi }) => call('file.replace', { file: abs(hi), source: abs(file), backupDir: backupDir() }));
  const weaponCache = () => path.join(app.getPath('userData'), 'gta-waffen.json');
  const weaponDir = () => path.join(app.getPath('userData'), 'gta-waffen');
  handle('weapon:gtaStatus', async () => call('weapon.gtaStatus', { cacheFile: weaponCache(), propsCache: propsCache() }));
  handle('weapon:gtaBuild', async () => call('weapon.gtaBuild', { gtaPath: settings.gtaPath || '', cacheFile: weaponCache(), propsCache: propsCache() }));
  handle('weapon:gtaSearch', async ({ term, parts }) => call('weapon.gtaSearch', { cacheFile: weaponCache(), term: term || '', parts: parts ? 'true' : 'false' }));
  handle('weapon:gtaPreview', async ({ model }) => {
    const x = await call('weapon.gtaExtract', { gtaPath: settings.gtaPath || '', propsCache: propsCache(), cacheFile: weaponCache(), model, cacheDir: weaponDir() });
    const outFile = path.join(TEMP_ROOT, 'gta-vorschau', 'waffen', `${String(model).replace(/[^\w.-]/g, '_')}-${Date.now()}.glb`);
    fs.mkdirSync(path.dirname(outFile), { recursive: true });
    const info = await call('model.glb', { file: x.model, ytds: x.ytds, outFile, attachYft: null, attachBone: null, livery: null, hideBones: [], variantTexture: 'false' });
    const glb = fs.readFileSync(outFile);
    fs.rm(outFile, { force: true }, () => {});
    return { ...info, glb };
  });
  handle('weapon:addFromGta', async ({ model }) => {
    if (!sessionDir) newSessionDir();
    return call('weapon.addFromGta', { sessionDir, gtaPath: settings.gtaPath || '', propsCache: propsCache(), cacheFile: weaponCache(), model, cacheDir: weaponDir() });
  });
  // Unbearbeitete Texturdateien der GTA-Waffe (Details für kachelbare Materialien); leer, wenn es kein GTA-Modell ist
  handle('weapon:originalYtds', async ({ model }) => {
    try { return { ytds: (await call('weapon.gtaExtract', { gtaPath: settings.gtaPath || '', propsCache: propsCache(), cacheFile: weaponCache(), model, cacheDir: weaponDir() })).ytds }; } catch { return { ytds: [] }; }
  });
  // Zusatz-Skins: Original-Waffe bleibt, der Skin kommt als eigene Komponente dazu
  handle('weapon:skinInfo', async ({ model }) => call('weapon.skinInfo', { sessionDir: sessionDir || '', cacheFile: weaponCache(), model }));
  handle('weapon:skinCreate', async ({ model, label, magazines }) => {
    if (!sessionDir) newSessionDir();
    return call('weapon.skinCreate', { sessionDir, gtaPath: settings.gtaPath || '', propsCache: propsCache(), cacheFile: weaponCache(), cacheDir: weaponDir(),
      model, label, magazines: magazines === false ? 'false' : 'true', backupDir: backupDir() });
  });
  handle('weapon:skinLabel', async ({ component, text }) => call('weapon.skinLabel', { sessionDir, component, text }));
  handle('weapon:skinDelete', async ({ component }) => call('weapon.skinDelete', { sessionDir, component, backupDir: backupDir() }));
  handle('weapon:export', async ({ outDir, resourceName, testCommand, skinCommand }) => {
    rememberExportDir(outDir);
    return call('weapon.export', { ...gameArgs(), sessionDir, outDir, resourceName, testCommand: testCommand ? 'true' : 'false', skinCommand: skinCommand === false ? 'false' : 'true' });
  });

  // ------------------------------------------------ Felgen
  const wheelCache = () => path.join(app.getPath('userData'), 'gta-felgen');
  const wheelArgs = () => ({ gtaPath: settings.gtaPath || '', cacheFile: path.join(wheelCache(), 'katalog.json'), cacheDir: wheelCache(), backupDir: sessionDir ? backupDir() : '' });
  const wheelAnalyze = () => call('wheel.analyze', { ...wheelArgs(), sessionDir });
  handle('wheel:open', async ({ paths, add }) => {
    rememberImport(paths);
    if (!add || !sessionDir) newSessionDir();
    const r = await call('session.open', { paths, sessionDir });
    const m = await wheelAnalyze();
    return { ...m, warnings: [...(r.warnings || []).filter((w) => !/keine verwendbaren/.test(w)), ...m.warnings] };
  });
  handle('wheel:analyze', async () => { if (!sessionDir) newSessionDir(); return wheelAnalyze(); });
  handle('wheel:catalog', async ({ build }) => call('wheel.catalog', { ...wheelArgs(), build: build ? 'true' : 'false' }));
  handle('wheel:free', async ({ name }) => { if (!sessionDir) newSessionDir(); return call('wheel.free', { sessionDir, name }); });
  // Felge zerlegen (GTA-Felge oder Datei aus dem Paket); Bilder kommen als PNG-Daten mit
  handle('wheel:read', async ({ gta, file }) => {
    const f = await call('wheel.fetch', { ...wheelArgs(), name: gta || '' });
    const src = gta ? f.file : abs(file);
    const outDir = path.join(TEMP_ROOT, 'gta-vorschau', 'felgen', `${Date.now()}`);
    try {
      const r = await call('wheel.read', { file: src, ytds: f.share ? [f.share] : [], outDir });
      const images = {};
      for (const [n, p] of Object.entries(r.images)) { try { images[n] = fs.readFileSync(p); } catch { /* ohne Vorschau */ } }
      return { ...r, images };
    } finally { fs.rm(outDir, { recursive: true, force: true }, () => {}); }
  });
  // Vorlage, Bild oder 3D-Modell zur Felge legen (gta = Name einer GTA-Felge)
  handle('wheel:keep', async ({ name, gta, file, asName }) => {
    if (!sessionDir) newSessionDir();
    const src = gta ? (await call('wheel.fetch', { ...wheelArgs(), name: gta })).file : abs(file);
    return call('wheel.keep', { sessionDir, name, file: src, asName: asName || '' });
  });
  handle('wheel:bytes', async ({ file }) => fs.readFileSync(abs(file)));
  handle('wheel:build', async ({ name, spec, images, label, cat, radius, replace, recipe }) => {
    // gebaut wird kurz verzögert – inzwischen kann ein anderes Studio offen sein, deshalb fest die Felgen-Sitzung
    const sd = sessions.wheel, backup = path.join(sd || '', 'backup');
    if (!sd) throw new Error('Es ist keine Felge geöffnet.');
    const work = path.join(sd, 'felgen-bau', `${name}-${Date.now()}`);
    fs.mkdirSync(work, { recursive: true });
    try {
      for (const [n, data] of Object.entries(images || {})) fs.writeFileSync(path.join(work, `${n}.png`), Buffer.from(data));
      for (const t of spec.textures) { if (t.from) t.from = path.isAbsolute(t.from) ? t.from : path.join(sd, t.from); else t.png = path.join(work, `${t.name}.png`); }
      const file = path.join(work, 'felge.json');
      fs.writeFileSync(file, JSON.stringify(spec));
      const r = await call('wheel.build', { sessionDir: sd, name, spec: file, backupDir: backup });
      await call('wheel.save', { sessionDir: sd, name, label, cat, radius, replace: replace ? 'true' : 'false', recipe: JSON.stringify(recipe), backupDir: backup });
      return r;
    } finally { fs.rm(work, { recursive: true, force: true }, () => {}); }
  });
  handle('wheel:save', async ({ name, label, cat, radius, replace, recipe }) => call('wheel.save', { sessionDir: openSession(), name, label, cat, radius, replace: replace ? 'true' : 'false', recipe: recipe ? JSON.stringify(recipe) : '', backupDir: backupDir() }));
  handle('wheel:rename', async ({ name, newName }) => call('wheel.rename', { sessionDir: openSession(), name, newName, backupDir: backupDir() }));
  handle('wheel:delete', async ({ name }) => call('wheel.delete', { sessionDir: openSession(), name, backupDir: backupDir() }));
  handle('wheel:export', async ({ outDir, resourceName, testCommand }) => {
    rememberExportDir(outDir);
    return call('wheel.export', { ...gameArgs(), sessionDir: openSession(), outDir, resourceName, testCommand: testCommand ? 'true' : 'false' });
  });

  // ------------------------------------------------ Inseln
  const islandAnalyze = () => call('island.analyze', { sessionDir });
  handle('island:open', async ({ paths }) => {
    rememberImport(paths);
    newSessionDir();
    const r = await call('session.open', { paths, sessionDir });
    const m = await islandAnalyze();
    return { ...m, warnings: [...(r.warnings || []).filter((w) => !/keine verwendbaren/.test(w)), ...m.warnings] };
  });
  handle('island:analyze', async () => { if (!sessionDir) newSessionDir(); return islandAnalyze(); });
  // Bodentextur des Tools (id) oder eigenes Bild aus der Sitzung (file)
  handle('island:texture', async ({ id, file }) => fs.readFileSync(file ? path.join(openSession(), 'insel', path.basename(file)) : path.join(__dirname, 'renderer', 'insel', `${String(id).replace(/[^a-z_]/g, '')}.jpg`)));
  handle('island:readImage', async ({ file }) => fs.readFileSync(file));
  handle('island:keepImage', async ({ data }) => {
    if (!sessionDir) newSessionDir();
    const buf = Buffer.from(data), name = `bild_${require('crypto').createHash('sha1').update(buf).digest('hex').slice(0, 12)}.jpg`;
    fs.mkdirSync(path.join(sessionDir, 'insel'), { recursive: true });
    fs.writeFileSync(path.join(sessionDir, 'insel', name), buf);
    return { file: name };
  });
  handle('island:save', async ({ name, recipe }) => { if (!sessionDir) newSessionDir(); return call('island.save', { sessionDir, name, recipe: JSON.stringify(recipe) }); });
  handle('island:delete', async ({ name }) => call('island.delete', { sessionDir: openSession(), name }));
  handle('island:site', async ({ x, y, radius }) => call('island.site', { gtaPath: settings.gtaPath || '', x, y, radius }));
  handle('island:build', async ({ spec, heights, blend, layers }) => {
    const sd = openSession(), work = path.join(sd, `insel-daten-${Date.now()}`);
    fs.mkdirSync(work, { recursive: true });
    try {
      const put = (n, d) => { const f = path.join(work, n); fs.writeFileSync(f, Buffer.from(d.buffer ? d.buffer.slice(d.byteOffset, d.byteOffset + d.byteLength) : d)); return f; };
      const s = { ...spec, heights: put('h.bin', heights), blend: put('b.bin', blend), layers: layers.map((l, i) => ({ id: l.id, png: put(`b${i}.jpg`, l.image), normal: put(`b${i}_n.png`, l.normal) })) };
      const file = path.join(work, 'insel.json');
      fs.writeFileSync(file, JSON.stringify(s));
      return await call('island.build', { sessionDir: sd, spec: file, propsCache: propsCache() });
    } finally { fs.rm(work, { recursive: true, force: true }, () => {}); }
  });
  handle('island:export', async ({ outDir, resourceName, testCommand }) => {
    rememberExportDir(outDir);
    return call('island.export', { ...gameArgs(), sessionDir: openSession(), outDir, resourceName, testCommand: testCommand ? 'true' : 'false' });
  });

  // ------------------------------------------------ Karten-Editor (draußen)
  handle('map:new', async () => { newSessionDir(); return true; });
  handle('map:open', async ({ paths }) => {
    rememberImport(paths); newSessionDir();
    const r = await call('session.open', { paths, sessionDir }), m = await call('mapedit.import', { ...gameArgs(), sessionDir });
    return { ...m, warnings: [...(r.warnings || []).filter((w) => !/keine verwendbaren/.test(w)), ...m.warnings] };
  });
  handle('map:addProps', async ({ paths, studio }) => {
    if (studio && !sessions.prop) throw new Error('Im Prop Studio ist nichts mehr geöffnet.');
    if (paths) rememberImport(paths);
    return call('mapedit.addProps', { sessionDir: openSession(), paths: studio ? [path.join(sessions.prop, 'stream')] : paths });
  });
  handle('map:ownGlb', async ({ name }) => {
    const outFile = path.join(TEMP_ROOT, 'gta-vorschau', `karte-${Date.now()}-${++previewCounter}.glb`);
    await call('mlo.archGlb', { sessionDir: openSession(), name, gtaPath: settings.gtaPath || '', propsCache: propsCache(), propsDir: propsDir(), outFile });
    return { glb: readAndDrop(outFile) };
  });
  // Bilder der GTA-Objekte für die Auswahlliste
  const pictureFile = (name) => path.join(app.getPath('userData'), 'gta-objekte-bild', `${String(name).replace(/[^\w.-]/g, '_')}.png`);
  handle('map:picture', async ({ name }) => (fs.existsSync(pictureFile(name)) ? fs.readFileSync(pictureFile(name)) : null));
  handle('map:keepPicture', async ({ name, data }) => { fs.mkdirSync(path.dirname(pictureFile(name)), { recursive: true }); fs.writeFileSync(pictureFile(name), Buffer.from(data)); return true; });
  handle('map:export', async ({ outDir, resourceName, state }) => {
    rememberExportDir(outDir);
    return call('mapedit.export', { ...gameArgs(), sessionDir: openSession(), outDir, resourceName, state: JSON.stringify(state) });
  });

  // ------------------------------------------------ Tattoos, Haare und Bärte
  const skinKind = () => (activeStudio === 'hair' ? 'hair' : 'tattoo');
  const skinDir = () => path.join(openSession(), skinKind() === 'hair' ? 'haare' : 'tattoo');
  const skinCache = () => path.join(app.getPath('userData'), 'gta-overlays');
  const overlayFile = () => path.join(skinCache(), 'katalog.json');
  const bytes = (d) => Buffer.from(d.buffer ? d.buffer.slice(d.byteOffset, d.byteOffset + d.byteLength) : d);
  handle('skin:catalog', async () => call('skin.catalog', { gtaPath: settings.gtaPath || '', cacheFile: overlayFile() }));
  handle('skin:images', async ({ names }) => {
    const r = await call('skin.images', { gtaPath: settings.gtaPath || '', cacheFile: overlayFile(), cacheDir: path.join(skinCache(), 'bilder'), names });
    const out = {}; for (const [n, f] of Object.entries(r.files)) out[n] = fs.readFileSync(f); return out;
  });
  handle('skin:body', async ({ ped }) => {
    const r = await call('skin.body', { gtaPath: settings.gtaPath || '', clothesCache: catalogFile(), cacheDir: path.join(freemodeDir(), 'haut'), ped });
    return { bin: fs.readFileSync(r.bin), comps: r.comps.map((c) => ({ ...c, image: c.tex ? fs.readFileSync(path.join(r.dir, c.tex)) : null })) };
  });
  /** Frisur als Rohdaten mit ihrer Textur (Datei aus der Sitzung oder aus dem GTA-Zwischenspeicher) */
  handle('skin:mesh', async ({ file, ytd }) => {
    const dir = path.join(TEMP_ROOT, 'haar-ansicht', `${Date.now()}-${++previewCounter}`); fs.mkdirSync(dir, { recursive: true });
    try {
      const out = path.join(dir, 'm.bin'), r = await call('skin.mesh', { file: abs(file), outFile: out }); let image = null;
      if (ytd) { const e = await call('textures.export', { file: abs(ytd), names: [], outDir: dir, format: 'png' }); if (e.files.length) image = fs.readFileSync(e.files[0]); }
      return { ...r, bin: fs.readFileSync(out), image };
    } finally { fs.rm(dir, { recursive: true, force: true }, () => {}); }
  });
  // Immer von der unveränderten Kopie aus formen: So lassen sich auch abgeschnittene Strähnen zurückholen. fresh = Kopie neu anlegen
  handle('skin:reshape', async ({ file, positions, cut, fresh }) => {
    const dir = path.join(openSession(), `form-${Date.now()}-${++previewCounter}`), keep = path.join(sessionDir, 'form-basis'); fs.mkdirSync(dir, { recursive: true }); fs.mkdirSync(keep, { recursive: true });
    try {
      const f = abs(file), b = path.join(keep, path.basename(f)); if (fresh || !fs.existsSync(b)) fs.copyFileSync(f, b); else fs.copyFileSync(b, f);
      const p = path.join(dir, 'p.bin'), c = path.join(dir, 'c.bin'); fs.writeFileSync(p, bytes(positions)); if (cut) fs.writeFileSync(c, bytes(cut));
      return await call('skin.reshape', { file: f, positions: p, cut: c, backupDir: backupDir() });
    } finally { fs.rm(dir, { recursive: true, force: true }, () => {}); }
  });
  /** Bild als Textur in eine .ytd der Sitzung schreiben (Frisur-Textur) */
  handle('skin:texture', async ({ ytd, data }) => {
    const f = path.join(openSession(), `textur-${Date.now()}.png`); fs.writeFileSync(f, bytes(data));
    try { const l = await call('textures.list', { file: abs(ytd) }); return await call('textures.replace', { file: abs(ytd), name: l.textures[0].name, image: f, backupDir: backupDir() }); } finally { fs.rm(f, { force: true }, () => {}); }
  });
  handle('skin:motif', async ({ id }) => fs.readFileSync(path.join(__dirname, 'renderer', 'tattoo', `${String(id).replace(/[^a-z_]/g, '')}.webp`)));
  handle('skin:new', async () => { if (!sessionDir) newSessionDir(); return true; });
  handle('skin:open', async ({ paths, add }) => {
    rememberImport(paths); if (!add || !sessionDir) newSessionDir();
    const r = await call('session.open', { paths, sessionDir }), m = add ? { notes: null, warnings: [] } : await call('skin.import', { sessionDir, kind: skinKind(), paths, cacheFile: overlayFile() });
    return { ...m, warnings: [...(r.warnings || []).filter((w) => !/keine verwendbaren/.test(w)), ...m.warnings] };
  });
  handle('skin:keep', async ({ data, ext }) => {
    if (!sessionDir) newSessionDir();
    const b = bytes(data), name = `bild_${require('crypto').createHash('sha1').update(b).digest('hex').slice(0, 14)}.${ext === 'webp' ? 'webp' : 'png'}`;
    fs.mkdirSync(skinDir(), { recursive: true }); fs.writeFileSync(path.join(skinDir(), name), b); return { file: name };
  });
  handle('skin:image', async ({ file }) => fs.readFileSync(path.join(skinDir(), path.basename(file))));
  handle('skin:bake', async ({ id, data }) => {
    const d = path.join(skinDir(), 'fertig'); fs.mkdirSync(d, { recursive: true }); fs.writeFileSync(path.join(d, `${String(id).replace(/[^a-z0-9_]/g, '')}.png`), bytes(data)); return true;
  });
  handle('skin:save', async ({ notes }) => { if (!sessionDir) newSessionDir(); return call('skin.save', { sessionDir, kind: skinKind(), notes: JSON.stringify(notes) }); });
  handle('skin:export', async ({ outDir, resourceName, testCommand }) => {
    rememberExportDir(outDir);
    return call('skin.export', { ...gameArgs(), sessionDir: openSession(), outDir, resourceName, kind: skinKind(), testCommand: testCommand ? 'true' : 'false', cacheFile: overlayFile() });
  });
  handle('hair:analyze', async () => { if (!sessionDir) newSessionDir(); return call('clothing.analyze', { sessionDir, cacheFile: catalogFile() }); });

  // ------------------------------------------------ Tiere
  const animalDir = () => path.join(app.getPath('userData'), 'gta-tiere');
  const animalArgs = () => ({ sessionDir, gtaPath: settings.gtaPath || '', cacheDir: animalDir(), backupDir: backupDir() });
  handle('animal:templates', async () => call('animal.templates'));
  handle('animal:open', async ({ paths, add }) => {
    rememberImport(paths);
    if (!add || !sessionDir) newSessionDir();
    const r = await call('session.open', { paths, sessionDir });
    const model = await call('animal.analyze', animalArgs());
    return { ...model, warnings: [...(r.warnings || []).filter((w) => !/keine verwendbaren/.test(w)), ...model.warnings] };
  });
  handle('animal:analyze', async () => call('animal.analyze', { ...animalArgs(), sessionDir: sessions.animal }));
  const animalOp = (name) => async (a) => { if (!sessionDir) newSessionDir(); return call(`animal.${name}`, { ...a, ...animalArgs() }); };
  for (const op of ['new', 'original', 'complete', 'ownAnims', 'fillAnims', 'sameCoat', 'scale', 'rename', 'delete', 'behaviour']) handle(`animal:${op}`, animalOp(op));
  handle('animal:rig', async ({ name }) => {
    const outFile = path.join(sessionDir, 'vorschau', `${String(name).replace(/[^\w-]/g, '_')}-${Date.now()}.glb`);
    const info = await call('animal.rig', { sessionDir, name, outFile });
    const glb = fs.readFileSync(outFile);
    fs.rm(outFile, { force: true }, () => {});
    return { ...info, glb };
  });
  // ------------------------------------------------ Figuren (NPCs und Spieler-Modelle)
  const pedDir = () => path.join(app.getPath('userData'), 'gta-figuren');
  const pedArgs = () => ({ ...gameArgs(), pedCache: path.join(app.getPath('userData'), 'gta-figuren.json'), pedDir: pedDir(), animDir: animalDir(), sessionDir, backupDir: sessionDir ? backupDir() : '' });
  const pedPicture = (name) => path.join(app.getPath('userData'), 'gta-figuren-bild', `${String(name).replace(/[^\w.-]/g, '_')}.png`);
  handle('ped:list', async ({ build }) => call('ped.list', { ...pedArgs(), build: build ? 'true' : 'false' }));
  handle('ped:picture', async ({ name }) => {
    if (fs.existsSync(pedPicture(name))) return { png: fs.readFileSync(pedPicture(name)) };
    const outFile = path.join(TEMP_ROOT, 'gta-vorschau', 'figuren', `${String(name).replace(/[^\w.-]/g, '_')}.glb`);
    await call('ped.preview', { ...pedArgs(), name, outFile });
    const glb = fs.readFileSync(outFile);
    fs.rm(outFile, { force: true }, () => {});
    return { glb };
  });
  handle('ped:keepPicture', async ({ name, data }) => { fs.mkdirSync(path.dirname(pedPicture(name)), { recursive: true }); fs.writeFileSync(pedPicture(name), Buffer.from(data)); return true; });
  handle('ped:open', async ({ paths, add }) => {
    rememberImport(paths);
    if (!add || !sessionDir) newSessionDir();
    const r = await call('session.open', { paths, sessionDir });
    const model = await call('ped.analyze', pedArgs());
    return { ...model, warnings: [...(r.warnings || []).filter((w) => !/keine verwendbaren/.test(w)), ...model.warnings] };
  });
  handle('ped:analyze', async () => call('ped.analyze', { ...pedArgs(), sessionDir: sessions.ped }));
  for (const op of ['new', 'complete', 'rename', 'delete', 'behaviour', 'piece']) handle(`ped:${op}`, async (a) => { if (!sessionDir) newSessionDir(); return call(`ped.${op}`, { ...a, ...pedArgs() }); });
  handle('ped:save', async ({ name, label, look, clearLook, npcs }) => call('ped.save', { sessionDir: openSession(), name: name || '', label: label || '', look: clearLook ? 'null' : look ? JSON.stringify(look) : '', npcs: npcs ? JSON.stringify(npcs) : '' }));
  handle('ped:rig', async ({ name, look }) => {
    const outFile = path.join(openSession(), 'vorschau', `figur-${++previewCounter}.glb`);
    await call('ped.rig', { sessionDir, name, look: look ? JSON.stringify(look) : '', outFile });
    return { glb: readAndDrop(outFile) };
  });
  handle('ped:export', async ({ outDir, resourceName, testCommand }) => {
    rememberExportDir(outDir);
    return call('ped.export', { ...pedArgs(), sessionDir: openSession(), outDir, resourceName, testCommand: testCommand ? 'true' : 'false' });
  });
  // Vorschau eines GTA-Tieres beim Auswählen der Vorlage
  handle('animal:preview', async ({ id }) => {
    const t = await call('animal.fetch', { gtaPath: settings.gtaPath || '', cacheDir: animalDir(), id });
    const out = path.join(TEMP_ROOT, 'gta-vorschau', 'tiere', `${t.id}.glb`);
    if (!fs.existsSync(out)) await call('anim.rig', { skeleton: t.yft, models: [t.ydd], ytds: [t.ytd], outFile: out });
    return { ...t, glb: fs.readFileSync(out) };
  });
  handle('animal:export', async ({ outDir, resourceName, testCommand }) => {
    rememberExportDir(outDir);
    return call('animal.export', { ...gameArgs(), ...animalArgs(), outDir, resourceName, testCommand: testCommand ? 'true' : 'false' });
  });
  /** Blender starten und jedes „Speichern & zurück“ übernehmen. Nacheinander, damit „geschlossen“ erst nach dem letzten Übernehmen kommt. */
  function runAnimalBlender(key, work, args, apply) {
    const exportDir = path.join(work, 'out');
    const statusFile = path.join(work, 'status.json');
    try { fs.rmSync(statusFile, { force: true }); } catch { /* egal */ }
    const proc = spawn(settings.blenderPath, ['--python', BRIDGE, '--', '--animal', '1', ...args, '--export', exportDir, '--status', statusFile], { detached: false, stdio: 'ignore' });
    const entry = { proc, lastExport: 0 };
    blenderSessions.set(key, entry);
    const tell = (o) => send('blender', { model: key, studio: 'animal', ...o });
    let lastErr = null;
    const look = async () => {
      let st;
      try { st = JSON.parse(fs.readFileSync(statusFile, 'utf8')); } catch { return; }
      if (st.event === 'error' && st.error && st.error !== lastErr) { lastErr = st.error; tell({ state: 'error', error: st.error }); }
      if (st.last && st.last > entry.lastExport) {
        entry.lastExport = st.last;
        lastErr = null;
        try { tell({ state: 'applied', ...(await apply(exportDir, st)) }); } catch (e) { tell({ state: 'error', error: e.message }); }
      }
    };
    let queue = Promise.resolve();
    const check = () => (queue = queue.then(look, look));
    const poll = setInterval(check, 1000);
    proc.on('exit', async () => { clearInterval(poll); await check().catch(() => {}); blenderSessions.delete(key); tell({ state: 'closed' }); });
    proc.on('error', (e) => { clearInterval(poll); blenderSessions.delete(key); tell({ state: 'error', error: e.message }); });
    return { ok: true, key };
  }
  handle('animal:blender', async ({ name, ownModel }) => {
    requireBlender();
    const key = `tier:${name}`;
    if (blenderSessions.has(key)) throw new Error('Dieses Tier ist bereits in Blender geöffnet.');
    const sd = sessionDir;
    const work = path.join(sd, 'blender', `tier_${name}`);
    const prep = await call('animal.prepareBlender', { sessionDir: sd, name, workDir: path.join(work, 'in') });
    return runAnimalBlender(key, work, ['--ydd', prep.ydd, '--skeleton', prep.yft, ...(ownModel ? ['--own-model', ownModel] : [])], async (exportDir, st) => {
      const res = await call('animal.applyBlender', { sessionDir: sd, name, exportDir, own: st.own ? 'true' : 'false', backupDir: path.join(sd, 'backup') });
      return { files: res.applied, textures: res.textures, changed: res.changed, warnings: res.warnings, name };
    });
  });
  handle('animal:animBlender', async ({ name, clip, clipName }) => {
    requireBlender();
    const key = `tieranim:${name}|${clip}`;
    if (blenderSessions.has(key)) throw new Error('Diese Animation ist bereits in Blender geöffnet.');
    const sd = sessionDir;
    const { file } = await call('animal.ownAnims', { ...animalArgs(), name });
    const work = path.join(sd, 'blender', `tieranim_${name}_${clip}`);
    const prep = await call('anim.prepareBlender', { sessionDir: sd, file, workDir: path.join(work, 'in') });
    const body = await call('animal.prepareBlender', { sessionDir: sd, name, workDir: path.join(work, 'tier') });
    return runAnimalBlender(key, work, ['--ycd', prep.xml, '--clip', clipName || '', '--skeleton', body.yft, '--body', body.ydd], async (exportDir) => {
      const res = await call('anim.applyBlender', { sessionDir: sd, file, exportDir, clip, backupDir: path.join(sd, 'backup') });
      return { files: res.applied, name, clip: clipName };
    });
  });

  // ------------------------------------------------ Animationen
  handle('anim:open', async ({ paths, add }) => {
    rememberImport(paths);
    if (!add || !sessionDir) newSessionDir();
    const r = await call('session.open', { paths, sessionDir });
    const model = await call('anim.analyze', { sessionDir });
    return { ...model, warnings: [...(r.warnings || []).filter((w) => !/keine verwendbaren/.test(w)), ...model.warnings] };
  });
  handle('anim:analyze', async () => call('anim.analyze', { sessionDir: sessions.anim }));
  handle('anim:sample', async ({ file, clip }) => call('anim.sample', { file: abs(file), clip, fps: 30 }));
  handle('anim:clipByName', async ({ file, names }) => call('anim.sampleByName', { file: abs(file), names, fps: 30 }));
  handle('anim:rig', async ({ ped }) => {
    const p = ped === 'f' ? 'mp_f_freemode_01' : 'mp_m_freemode_01';
    const out = path.join(freemodeDir(), `rig2-${p}.glb`);
    if (!fs.existsSync(out)) {
      const base = await call('freemode.base', { gtaPath: settings.gtaPath || '', cacheDir: path.join(freemodeDir(), 'koerper') });
      const b = base[p];
      const parts = b.parts.filter((x) => x.comp !== 'hair' && x.comp !== 'hand');
      await call('anim.rig', { skeleton: b.skeleton, models: parts.map((x) => x.model), ytds: parts.map((x) => x.ytd || ''), outFile: out });
    }
    return { glb: fs.readFileSync(out) };
  });
  const animOp = (name) => async (a) => call(`anim.${name}`, { sessionDir, file: a.file, clip: a.clip || '', name: a.name || '', target: a.target || '', rate: a.rate, start: a.start, end: a.end, backupDir: backupDir() });
  for (const op of ['renameClip', 'duplicateClip', 'deleteClip', 'setTiming', 'copyClip', 'newDictFromClip', 'renameDict', 'deleteDict']) handle(`anim:${op}`, animOp(op));
  handle('anim:exportFile', async ({ file, format }) => {
    const name = path.basename(file, '.ycd') + (format === 'xml' ? '.ycd.xml' : '.ycd');
    const r = await dialog.showSaveDialog(win, {
      title: format === 'xml' ? 'Als XML speichern (CodeWalker / Sollumz)' : 'Animations-Datei speichern',
      defaultPath: path.join(settings.lastExportDir || app.getPath('desktop'), name),
      filters: [format === 'xml' ? { name: 'CodeWalker-XML', extensions: ['xml'] } : { name: 'GTA-Animation', extensions: ['ycd'] }],
    });
    if (r.canceled) return null;
    settings.lastExportDir = path.dirname(r.filePath); saveSettings();
    return call('anim.exportFile', { sessionDir, file, outFile: r.filePath, format: format || 'ycd' });
  });
  /** Eigenes Objekt aus dem Prop Studio, um es der Figur in die Hand zu geben */
  handle('anim:propGlb', async ({ file, ytds }) => {
    if (!sessions.prop) throw new Error('Im Prop Studio ist nichts mehr geöffnet.');
    const at = (f) => { const p = path.resolve(sessions.prop, f); if (path.relative(sessions.prop, p).startsWith('..')) throw new Error('Ungültiger Dateipfad.'); return p; };
    const outFile = path.join(TEMP_ROOT, 'gta-vorschau', `hand-${Date.now()}-${++previewCounter}.glb`);
    await call('model.glb', { file: at(file), ytds: (ytds || []).map(at), outFile, hideBones: [], variantTexture: 'false', areas: 'false' });
    return { glb: readAndDrop(outFile) };
  });
  handle('anim:export', async ({ outDir, resourceName, testCommand, holds }) => {
    rememberExportDir(outDir);
    return call('anim.export', { ...gameArgs(), sessionDir, outDir, resourceName, testCommand: testCommand ? 'true' : 'false', holds: JSON.stringify(holds || []) });
  });
  handle('anim:blender', async ({ file, clip, clipName, ped }) => {
    requireBlender();
    const key = `${file}|${clip}`;
    if (blenderSessions.has(key)) throw new Error('Dieser Clip ist bereits in Blender geöffnet.');
    const sd = sessionDir;
    const base = await call('freemode.base', { gtaPath: settings.gtaPath || '', cacheDir: path.join(freemodeDir(), 'koerper') });
    const p = ped === 'f' ? 'mp_f_freemode_01' : 'mp_m_freemode_01';
    const body = base[p].parts.filter((x) => x.comp !== 'hair' && x.comp !== 'hand').map((x) => x.model).join(';');
    const work = path.join(sd, 'blender', `anim_${path.basename(file, '.ycd').replace(/[^\w.-]/g, '_')}_${clip}`);
    const prep = await call('anim.prepareBlender', { sessionDir: sd, file, workDir: path.join(work, 'in') });
    const exportDir = path.join(work, 'out');
    const statusFile = path.join(work, 'status.json');
    try { fs.rmSync(statusFile, { force: true }); } catch { /* egal */ }
    const proc = spawn(settings.blenderPath, ['--python', BRIDGE, '--', '--ycd', prep.xml, '--clip', clipName || '', '--skeleton', base[p].skeleton,
      '--body', body, '--export', exportDir, '--status', statusFile], { detached: false, stdio: 'ignore' });
    const entry = { proc, lastExport: 0 };
    blenderSessions.set(key, entry);
    let lastErr = null;
    const look = async () => {
      let st;
      try { st = JSON.parse(fs.readFileSync(statusFile, 'utf8')); } catch { return; }
      if (st.event === 'error' && st.error && st.error !== lastErr) { lastErr = st.error; send('blender', { model: key, state: 'error', error: st.error, studio: 'anim' }); }
      if (st.last && st.last > entry.lastExport) {
        entry.lastExport = st.last;
        try {
          const res = await call('anim.applyBlender', { sessionDir: sd, file, exportDir, clip, backupDir: path.join(sd, 'backup') });
          send('blender', { model: key, state: 'applied', files: res.applied, studio: 'anim' });
        } catch (e) { send('blender', { model: key, state: 'error', error: e.message, studio: 'anim' }); }
      }
    };
    let queue = Promise.resolve();   // nacheinander: „geschlossen“ erst melden, wenn das Übernehmen fertig ist
    const check = () => (queue = queue.then(look, look));
    const poll = setInterval(check, 1000);
    proc.on('exit', async () => { clearInterval(poll); await check().catch(() => {}); blenderSessions.delete(key); send('blender', { model: key, state: 'closed', studio: 'anim' }); });
    proc.on('error', (e) => { clearInterval(poll); blenderSessions.delete(key); send('blender', { model: key, state: 'error', error: e.message, studio: 'anim' }); });
    return { ok: true };
  });

  // Sitzung
  handle('session:open', async ({ paths, add, all }) => {
    rememberImport(paths);
    const r = await stageOpen(paths);
    const found = r.model.vehicles, loaded = sessionDir ? (await call('session.analyze', { sessionDir })).vehicles.map((v) => v.model) : [];
    // Lose Tuningteile für ein offenes Auto (auto_spoiler.yft) sind kein Fahrzeug-Pack
    const partsOnly = add && found.every((v) => !v.hasMeta && loaded.some((m) => v.model.startsWith(`${m}_`)));
    if (found.length > 1 && !partsOnly && !all) return { choose: true, dir: stage.dir, vehicles: found, loaded };
    return takeVehicles(null, add);
  });
  async function takeVehicles(keep, add) {
    const r = await stageTake('pack.keepVehicles', keep, add);
    const model = await call('session.analyze', { sessionDir }), rest = model.otherFiles.length + model.unassignedModels.length;
    if (keep && rest) r.notes.push(`${rest} ${rest === 1 ? 'Datei ließ' : 'Dateien ließen'} sich keinem Fahrzeug zuordnen und ${rest === 1 ? 'ist' : 'sind'} zur Sicherheit mit dabei.`);
    return { model, warnings: r.warnings, notes: r.notes };
  }
  handle('session:take', async ({ keep, add }) => takeVehicles(keep, add));
  handle('pack:cancel', async () => { dropStage(); serverPack.close(); return true; });
  // Autopack auf dem Server: Autos auflisten, nur das gewählte laden, Änderungen zurück an ihren Platz im Pack
  const serverPack = serverpack({ call, sftp, tempRoot: TEMP_ROOT, vanillaCache: () => vanillaCache() });
  let packReady = null;   // zusammengestellte Änderungen, die gleich hochgeladen werden
  handle('pack:scan', async ({ id, paths }) => {
    const r = await serverPack.scan(id, paths);
    if (!r) return { plain: true };
    settings.sftpLast = { ...(settings.sftpLast || {}), id, importDir: path.posix.dirname(String(paths[0]).split('\\').join('/')) }; saveSettings();
    return { ...r, loaded: sessions.vehicles ? (await call('session.analyze', { sessionDir: sessions.vehicles })).vehicles.map((v) => v.model) : [] };
  });
  handle('pack:peek', async ({ model }) => serverPack.peek(model));
  handle('pack:take', async ({ keep, add }) => {
    dropStage();
    const dir = path.join(TEMP_ROOT, `sitzung-${new Date().toISOString().replace(/[:.]/g, '-')}-pack`);
    fs.mkdirSync(dir, { recursive: true });
    stage = { dir, warnings: [] };
    try { stage.warnings = (await serverPack.take(keep, dir)).warnings; } catch (e) { dropStage(); throw e; }
    return takeVehicles(null, add);
  });
  handle('pack:info', async ({ include }) => (sessions.vehicles ? call('spack.info', { sessionDir: sessions.vehicles, include: include || [] }) : { packs: [] }));
  handle('pack:back', async ({ key, include }) => {
    const target = (await call('spack.info', { sessionDir: sessions.vehicles, include: include || [] })).packs.find((p) => p.key === key);
    if (!target) throw new Error('Dieses Pack gehört nicht zur offenen Auswahl.');
    const out = path.join(TEMP_ROOT, `sftp-export-${Date.now()}`);
    fs.mkdirSync(out, { recursive: true });
    packReady = { out, r: await serverPack.prepare(sessions.vehicles, target, include || [], out) };
    return packReady.r;
  });
  handle('pack:upload', async () => {
    if (!packReady || !packReady.r.folder) throw new Error('Es ist nichts zum Hochladen vorbereitet.');
    const { out, r } = packReady;
    const up = await serverPack.upload(sessions.vehicles, r);
    packReady = null;
    try { fs.rmSync(out, { recursive: true, force: true }); } catch { /* egal */ }
    return up;
  });
  // Original-Fahrzeuge direkt aus GTA
  const gtaVehicleArgs = () => ({ gtaPath: settings.gtaPath || '', cacheFile: path.join(app.getPath('userData'), 'gta-fahrzeuge.json.gz'), vanillaCache: vanillaCache() });
  handle('gtaVehicles:list', async ({ build }) => call('gtaVehicles.list', { ...gtaVehicleArgs(), build: !!build }));
  handle('gtaVehicles:load', async ({ model, newModel, displayName, parts, add }) => {
    if (!add || !sessionDir) newSessionDir();
    const r = await call('gtaVehicles.load', { ...gtaVehicleArgs(), sessionDir, model, newModel: newModel || '', displayName: displayName || '', parts: !!parts, backupDir: backupDir() });
    return { ...r, model: r.model2, name: r.model, model2: undefined };
  });
  handle('session:analyze', async () => call('session.analyze', { sessionDir: sessions.vehicles }));
  /** Fahrzeug ohne Räder zum Anprobieren von Felgen: aus GTA (gta) oder aus dem Vehicle Studio (file, ytds). */
  handle('wheel:car', async ({ gta, file, ytds }) => {
    let src;
    if (gta) src = await call('gtaVehicles.fetch', { ...gtaVehicleArgs(), dir: path.join(TEMP_ROOT, 'gta-vorschau', `auto_${gta.replace(/[^\w-]/g, '_')}`), model: gta });
    else {
      if (!sessions.vehicles) throw new Error('Im Vehicle Studio ist kein Fahrzeug mehr geöffnet.');
      const at = (f) => { const p = path.resolve(sessions.vehicles, f); if (path.relative(sessions.vehicles, p).startsWith('..')) throw new Error('Ungültiger Dateipfad.'); return p; };
      src = { file: at(file), ytds: (ytds || []).map(at) };
    }
    const outFile = path.join(TEMP_ROOT, 'gta-vorschau', `auto-${Date.now()}-${++previewCounter}.glb`);
    const r = await call('model.car', { ...src, outFile });
    return { wheels: r.wheels, glb: readAndDrop(outFile) };
  });
  handle('session:close', async () => { cleanupSession(); return true; });

  // Texturen
  handle('tex:list', async ({ file }) => call('textures.list', { file: abs(file) }));
  handle('tex:preview', async ({ file, name }) => call('textures.preview', { file: abs(file), name, maxSize: 1024 }));
  handle('tex:export', async ({ file, names, format }) => {
    const dirs = await dialog.showOpenDialog(win, { title: 'Exportieren nach …', properties: ['openDirectory', 'createDirectory'], defaultPath: settings.lastExportDir });
    if (dirs.canceled) return null;
    settings.lastExportDir = dirs.filePaths[0]; saveSettings();
    const res = await call('textures.export', { file: abs(file), names, outDir: dirs.filePaths[0], format: format || 'png' });
    return { ...res, outDir: dirs.filePaths[0] };
  });
  handle('tex:replace', async ({ file, name, image }) => call('textures.replace', { file: abs(file), name, image, backupDir: backupDir() }));
  handle('tex:add', async ({ file, images }) => call('textures.add', { file: abs(file), images, backupDir: backupDir() }));
  handle('tex:remove', async ({ file, names }) => call('textures.remove', { file: abs(file), names, backupDir: backupDir() }));
  // Material-Maps (Normal, Glanz, Roughness, Metallic, Höhe, Deckkraft) zu einer Farbtextur hinzufügen
  handle('tex:addMaps', async ({ file, name, maps, flipGreen, aoStrength, maxSize, tile, keepDetail, detailFile, models, mapsInModel, scope }) => {
    send('progress', { text: 'Maps werden eingebaut …' });
    const m = maps || {};
    const pick = {};
    for (const k of ['color', 'normal', 'occlusion', 'specular', 'roughness', 'metallic', 'height', 'opacity']) pick[k] = m[k] || '';
    const r = await call('textures.addMaps', { file: abs(file), name, ...pick, flipGreen: flipGreen ? 'true' : 'false',
      aoStrength: aoStrength === undefined ? 1 : Number(aoStrength), maxSize: Math.round(Number(maxSize) || 0),
      tile: Math.round(Number(tile) || 0), keepDetail: keepDetail === false ? 'false' : 'true', detailFile: detailFile ? abs(detailFile) : '',
      models: (models || []).map(abs), scope: (scope || []).map(abs), mapsInModel: mapsInModel ? 'true' : 'false', backupDir: backupDir() });
    // Pfade wie überall in der Oberfläche: relativ zur Sitzung
    return { ...r, files: (r.files || []).map((f) => path.relative(sessionDir, f).split(path.sep).join('/')) };
  });
  handle('tex:transform', async ({ file, names, ox, oy, rep }) => call('textures.transform', { file: abs(file), names: names || [], ox, oy, rep, backupDir: backupDir() }));
  // Textur aus einer Datei in eine andere übernehmen (Waffen: normale ⇄ +hi-Texturdatei gleich halten)
  handle('tex:copyTo', async ({ file, name, target }) => {
    const dir = path.join(sessionDir, 'abgleich', String(Date.now()));
    const r = await call('textures.export', { file: abs(file), names: [name], outDir: dir, format: 'png' });
    const png = (r.files || [])[0];
    if (!png) throw new Error(`Textur „${name}“ konnte nicht übernommen werden.`);
    const res = await call('textures.replace', { file: abs(target), name, image: png, backupDir: backupDir() });
    fs.rm(dir, { recursive: true, force: true }, () => {});
    return res;
  });
  handle('tex:edit', async ({ file, name }) => {
    const editDir = path.join(sessionDir, 'bearbeiten', path.basename(file, path.extname(file)));
    const res = await call('textures.export', { file: abs(file), names: [name], outDir: editDir, format: 'png' });
    const png = res.files[0];
    if (!png) throw new Error('Die Textur konnte nicht zum Bearbeiten vorbereitet werden.');
    const err = await openInEditor(png);
    if (err) throw new Error(`Kein Bildprogramm für PNG gefunden (${err}). Bitte in den Einstellungen Paint.NET auswählen.`);
    const absFile = abs(file), bdir = backupDir();
    watchFile(`${absFile}|${name}`, png, async () => {
      try {
        await call('textures.replace', { file: absFile, name, image: png, backupDir: bdir });
        send('tex:updated', { file, name });
      } catch (e) {
        send('toast', { type: 'error', text: `${name}: ${e.message}` });
      }
    });
    return { png };
  });

  // 3D-Vorschau: YFT → GLB (im Backend), Inhalt geht als Bytes an die Oberfläche
  let previewCounter = 0;
  handle('model:preview', async ({ file, ytds, attach, bone, livery, hide, variant, areas }) => {
    const outFile = path.join(sessionDir || TEMP_ROOT, 'vorschau', `${path.basename(file).replace(/[^\w.-]/g, '_')}-${++previewCounter}.glb`);
    const info = await call('model.glb', { file: abs(file), ytds: (ytds || []).map(abs), outFile, attachYft: attach ? abs(attach) : null, attachBone: bone || null, livery: livery || null, hideBones: hide || [], variantTexture: variant ? 'true' : 'false', areas: areas ? 'true' : 'false' });
    const glb = fs.readFileSync(outFile);
    fs.rm(outFile, { force: true }, () => {});
    // Quelldateien der Texturen relativ zur Sitzung (null = liegt nicht in der Sitzung, z. B. Original-GTA-Körper)
    return { ...info, glb, sources: (info.sources || []).map(inSession) };
  });

  // ------------------------------------------------ Detailstufen
  handle('lod:info', ({ files, kind }) => call('lod.info', { sessionDir: openSession(), files, kind }));
  handle('lod:make', ({ files, kind, strength, lighten }) => call('lod.make', { sessionDir: openSession(), files, kind, strength, lighten: lighten ? 'true' : 'false', backupDir: backupDir() }));
  handle('lod:clear', ({ file, kind }) => call('lod.clear', { sessionDir: openSession(), file, kind, backupDir: backupDir() }));
  handle('lod:view', async ({ file, ytds, level }) => {
    const outFile = path.join(openSession(), 'vorschau', `stufe-${++previewCounter}.glb`);
    const info = await call('lod.view', { file: abs(file), ytds: (ytds || []).map(abs), outFile, level });
    return { triangles: info.triangles, glb: readAndDrop(outFile) };
  });

  // ------------------------------------------------ Live-Editor (Bilder direkt auf dem 3D-Modell platzieren)
  const inSession = (p) => {
    if (!sessionDir || !p) return null;
    const r = path.relative(sessionDir, p);
    return !r || r.startsWith('..') || path.isAbsolute(r) ? null : r.split(path.sep).join('/');
  };
  const liveDir = (kind) => path.join(openSession(), kind, `${Date.now()}-${++previewCounter}`);
  const readAndDrop = (file) => { try { return fs.readFileSync(file); } finally { fs.rm(file, { force: true }, () => {}); } };
  handle('live:pixels', async ({ file, name, palFile, palName }) => {
    const dir = liveDir('live-tmp');
    const outFile = path.join(dir, 'pixel.raw'), tintFile = path.join(dir, 'toenung.raw');
    try {
      const r = await call('live.pixels', { file: abs(file), name: name || '', outFile, palFile: palFile ? abs(palFile) : '', palName: palName || '', tintFile });
      if (!r.found) return { found: false };
      return { ...r, pixels: readAndDrop(outFile), tint: r.tinted ? readAndDrop(tintFile) : null };
    } finally { fs.rm(dir, { recursive: true, force: true }, () => {}); }
  });
  /** Bild von der Festplatte (auch TGA, DDS, TIF) als Bytes, die der Browser anzeigen kann. */
  handle('live:image', async ({ path: file, data, name }) => {
    const known = { png: 'image/png', jpg: 'image/jpeg', jpeg: 'image/jpeg', webp: 'image/webp', gif: 'image/gif', bmp: 'image/bmp', svg: 'image/svg+xml' };
    const ext = path.extname(name || file || '').slice(1).toLowerCase();
    if (known[ext]) return { data: data || fs.readFileSync(file), type: known[ext] };
    if (!['tga', 'dds', 'tif', 'tiff'].includes(ext)) throw new Error(`${path.basename(name || file || 'Datei')} ist kein Bild. Unterstützt werden PNG, JPG, WebP, GIF, SVG, BMP, TGA, DDS und TIF.`);
    const dir = path.join(TEMP_ROOT, 'live-bild', `${Date.now()}-${++previewCounter}`);
    try {
      let src = file;
      if (data) { fs.mkdirSync(dir, { recursive: true }); src = path.join(dir, `quelle.${ext}`); fs.writeFileSync(src, Buffer.from(data)); }
      const r = await call('live.png', { image: src, outDir: dir });
      return { data: fs.readFileSync(r.file), type: 'image/png' };
    } finally { fs.rm(dir, { recursive: true, force: true }, () => {}); }
  });
  const undoRoot = () => path.join(openSession(), 'live-undo');
  const undoList = () => { try { return fs.readdirSync(undoRoot()).filter((d) => fs.existsSync(path.join(undoRoot(), d, 'stand.json'))).sort(); } catch { return []; } };
  const stamp = (f) => { try { const s = fs.statSync(f); return `${s.size}|${s.mtimeMs}`; } catch { return 'fehlt'; } };
  /** Dateien sichern, Aktion ausführen, bei Fehler alles zurückspielen. So lässt sich „Übernehmen“ zurücknehmen. */
  const filesBelow = (dir) => { try { return fs.readdirSync(dir, { recursive: true, withFileTypes: true }).filter((e) => e.isFile()).map((e) => path.join(e.parentPath, e.name)); } catch { return []; } };
  /** Alles, was eine Folien-Aktion außer Modell und Texturen noch anfasst: Fahrzeugdaten, Namen, Dateiliste. */
  const sessionMeta = () => [...filesBelow(path.join(sessionDir, 'data')), path.join(sessionDir, 'labels.json'), path.join(sessionDir, 'index.json')];
  async function withUndo(files, label, fn, watch = []) {
    const known = new Set(watch.flatMap(filesBelow));
    const all = [...new Set(files)], list = all.filter((f) => fs.existsSync(f)), missing = all.filter((f) => !list.includes(f));
    const dir = path.join(undoRoot(), `${Date.now()}`);
    fs.mkdirSync(dir, { recursive: true });
    const copies = list.map((file, i) => { const copy = path.join(dir, `${i}${path.extname(file)}`); fs.copyFileSync(file, copy); return { file, copy }; });
    let r;
    const fresh = () => watch.flatMap(filesBelow).filter((f) => !known.has(f) && !missing.includes(f) && !list.includes(f));   // dabei neu entstandene Dateien
    try { r = await fn(); missing.push(...fresh()); } catch (e) {
      missing.push(...fresh());
      for (const c of copies) { try { fs.copyFileSync(c.copy, c.file); } catch (x) { logLine(`[live] Zurückspielen: ${x.message}`); } }
      for (const f of missing) fs.rmSync(f, { force: true });
      fs.rm(dir, { recursive: true, force: true }, () => {});
      throw e;
    }
    fs.writeFileSync(path.join(dir, 'stand.json'), JSON.stringify({ label, files: [...copies, ...missing.filter((f) => fs.existsSync(f)).map((file) => ({ file, copy: null }))].map((c) => ({ ...c, after: stamp(c.file) })) }));
    for (const d of undoList().slice(0, -5)) fs.rmSync(path.join(undoRoot(), d), { recursive: true, force: true });
    return { ...r, files: (r.files || []).map(inSession), undo: undoList().length };
  }
  const notBlocked = (keys) => { for (const k of keys || []) if (blenderSessions.has(k)) throw new Error('Das Modell ist gerade in Blender geöffnet – bitte dort zuerst „Speichern & zurück“ und Blender schließen.'); };
  /** Kollision lesen: eingebettet im Modell (.ydr) oder Zusatz-Datei eines Interiors (.ybn, im Raum des Interiors). */
  handle('live:collision', async ({ file, interior }) => {
    const f = abs(file);
    if (!fs.existsSync(f)) return { parts: [], mesh: null };
    const dir = liveDir('live-tmp'), outFile = path.join(dir, 'netze.raw');
    fs.mkdirSync(dir, { recursive: true });
    try {
      const r = await call('collision.read', { file: f, outFile, interior: interior ? 'true' : 'false' });
      return { parts: r.parts, mesh: fs.existsSync(outFile) ? readAndDrop(outFile) : null };
    } finally { fs.rm(dir, { recursive: true, force: true }, () => {}); }
  });
  /** collision: { file, parts, interior: { rooms } | null } – Netze als pos (Float32Array) und idx (Uint32Array). */
  handle('live:apply', async ({ textures, stickers, models, ytd, vehicle, keys, label, collision }) => {
    notBlocked(keys);
    const dir = liveDir('live-tmp');
    fs.mkdirSync(dir, { recursive: true });
    let n = 0;
    const raw = (px) => { const f = path.join(dir, `${n++}.raw`); fs.writeFileSync(f, Buffer.from(px.buffer, px.byteOffset, px.byteLength)); return f; };
    try {
      const tex = (textures || []).map(({ pixels, ...t }) => ({ ...t, file: abs(t.file), raw: raw(pixels) }));
      const st = (stickers || []).map(({ pixels, ...t }) => ({ ...t, raw: raw(pixels) }));
      const mdl = st.length ? (models || []).map(abs) : [];
      const y = st.length && ytd ? abs(ytd) : '';
      const c = collision ? { file: abs(collision.file), interior: collision.interior, parts: collision.parts.map(({ pos, idx, ...p }) => {
        if (!pos) return p;
        const f = path.join(dir, `${n++}.raw`);
        fs.writeFileSync(f, Buffer.concat([pos, idx].map((a) => Buffer.from(a.buffer, a.byteOffset, a.byteLength))));
        return { ...p, raw: f };
      }) } : null;
      const more = c ? [c.file, ...(c.interior ? [] : (await call('collision.related', { sessionDir })).files)] : [];
      return await withUndo([...tex.map((t) => t.file), ...mdl, ...(y ? [y] : []), ...more], label || '', async () => {
        const r = tex.length || st.length ? await call('live.apply', { textures: tex, stickers: st, models: mdl, ytd: y, vehicle: vehicle ? 'true' : 'false', backupDir: backupDir() }) : { files: [] };
        if (!c) return r;
        const k = c.interior ? await call('collision.applyInterior', { file: c.file, parts: c.parts, ...c.interior, backupDir: backupDir() })
          : await call('collision.applyModel', { file: c.file, parts: c.parts, sessionDir, backupDir: backupDir() });
        return { ...r, files: [...new Set([...(r.files || []), ...k.files])], collision: { parts: k.parts, linked: k.linked } };
      });
    } finally { fs.rm(dir, { recursive: true, force: true }, () => {}); }
  });
  // ------------------------------------------------ Tuning-Menü
  const tuningStep = (label, model, method, args) => { notBlocked([model]); return withUndo(sessionMeta(), label, () => call(method, { sessionDir, model, backupDir: backupDir(), ...args }), ['stream', 'data'].map((d) => path.join(sessionDir, d))); };
  handle('tuning:list', ({ model }) => call('tuning.list', { sessionDir: openSession(), model }));
  handle('tuning:set', ({ model, index, name, label, type, off }) => tuningStep('Tuningteil geändert', model, 'tuning.set', { index, name, label: label || null, type: type || null, ...(off ? { off } : {}) }));
  handle('tuning:move', ({ model, index, name, dir }) => tuningStep('Tuningteil verschoben', model, 'tuning.move', { index, name, dir }));
  handle('tuning:remove', ({ model, index, name, linked }) => {
    notBlocked([model, name]);
    const files = [name, ...(linked || [])].flatMap((n) => ['.yft', '_hi.yft', '.ytd'].map((x) => path.join(sessionDir, 'stream', path.basename(n).toLowerCase() + x)));
    return withUndo([...sessionMeta(), ...files],
      'Tuningteil entfernt', () => call('tuning.remove', { sessionDir, model, index, name, backupDir: backupDir() }));
  });
  handle('tuning:add', ({ model, parts }) => tuningStep('Tuningteil eingebaut', model, 'tuning.add', { ...gtaVehicleArgs(), parts: parts.map((p) => ({ ...p, file: abs(p.file), ytds: (p.ytds || []).map(abs) })) }));

  handle('live:undoInfo', async () => ({ count: undoList().length }));
  handle('live:undo', async ({ keys }) => {
    notBlocked(keys);
    const last = undoList().pop();
    if (!last) throw new Error('Es gibt nichts zum Zurücknehmen.');
    const dir = path.join(undoRoot(), last);
    const st = JSON.parse(fs.readFileSync(path.join(dir, 'stand.json'), 'utf8'));
    if (st.files.some((f) => stamp(f.file) !== f.after)) throw new Error('Die Dateien wurden danach noch geändert – automatisches Zurücknehmen würde diese Änderungen löschen.');
    for (const f of st.files) { if (f.copy) fs.copyFileSync(f.copy, f.file); else fs.rmSync(f.file, { force: true }); }   // ohne Sicherung = damals neu angelegt
    fs.rmSync(dir, { recursive: true, force: true });
    return { files: st.files.map((f) => inSession(f.file)), label: st.label, count: undoList().length };
  });
  handle('live:newLivery', async ({ ytd, base, size, copyYtd, copyName, keys }) => {
    notBlocked(keys);
    const y = abs(ytd);
    return withUndo([y], 'Neue Folie', () => call('livery.create', { ytd: y, base, size: size || 2048, copyYtd: copyName ? abs(copyYtd) : '', copyName: copyName || '', backupDir: backupDir() }));
  });
  handle('live:stickers', async ({ file, ytds }) => call('live.stickers', { file: abs(file), ytds: (ytds || []).map(abs) }));
  handle('live:removeStickers', async ({ models, names, ytds, keys }) => {
    notBlocked(keys);
    const mdl = (models || []).map(abs), y = (ytds || []).map(abs);
    return withUndo([...mdl, ...y], 'Aufkleber entfernt', () => call('live.removeStickers', { models: mdl, names, ytds: y, backupDir: backupDir() }));
  });

  // Replace → Addon / Umbenennen
  const vanillaCache = () => path.join(app.getPath('userData'), 'gta-fahrzeugdaten.json');
  handle('vanilla:status', async () => call('vanilla.status', { cacheFile: vanillaCache(), gtaPath: settings.gtaPath || '' }));
  handle('vanilla:build', async () => call('vanilla.build', { cacheFile: vanillaCache(), gtaPath: settings.gtaPath || '' }));
  handle('vanilla:lookup', async ({ models }) => call('vanilla.lookup', { cacheFile: vanillaCache(), models }));
  handle('vehicle:replaceToAddon', async (a) => call('vehicle.replaceToAddon', {
    sessionDir, cacheFile: vanillaCache(), oldModel: a.oldModel, newModel: a.newModel,
    displayName: a.displayName || '', makeName: a.makeName || '', ownHandling: a.ownHandling ? 'true' : 'false', backupDir: backupDir(),
  }));
  handle('vehicle:rename', async (a) => call('vehicle.rename', {
    sessionDir, oldModel: a.oldModel, newModel: a.newModel, displayName: a.displayName || '', makeName: a.makeName || '', backupDir: backupDir(),
  }));

  // Einsatzfahrzeuge: Blaulicht & Extras
  handle('vehicle:equipInfo', async ({ model }) => call('vehicle.equipInfo', { ...gtaVehicleArgs(), sessionDir, model }));
  handle('vehicle:sirenLibrary', async () => call('vehicle.sirenLibrary', gtaVehicleArgs()));
  handle('vehicle:equipApply', async ({ model, settings: s }) => call('vehicle.equipApply', { ...gtaVehicleArgs(), sessionDir, model, settings: s, backupDir: backupDir() }));
  handle('vehicle:gtaProp', async ({ name }) => call('props.extract', { gtaPath: settings.gtaPath || '', cacheFile: propsCache(), name, cacheDir: propsDir() }));
  // Teile fest einbauen: Blender im Hintergrund (ohne Fenster) importiert die Teile an der gewählten Stelle als Extras
  // Modell-Änderungen laufen im Backend (C#/CodeWalker) – ohne Blender
  const notInBlender = (model) => {
    if (blenderSessions.has(model)) throw new Error(`${model} ist gerade in Blender geöffnet – bitte dort zuerst „Speichern & zurück“ und Blender schließen.`);
  };
  handle('vehicle:bakeParts', async ({ model, parts }) => {
    notInBlender(model);
    send('progress', { text: 'Teile werden eingebaut …' });
    return call('vehicle.bakeParts', { sessionDir, model, backupDir: backupDir(),
      parts: parts.map((x) => ({ file: abs(x.file), pos: x.pos, rot: x.rot, extra: null })) });
  });
  handle('vehicle:addSirens', async ({ model, points, mirror }) => {
    notInBlender(model);
    return call('vehicle.addSirens', { sessionDir, model, points, mirror: !!mirror, backupDir: backupDir() });
  });
  handle('vehicle:removeSirens', async ({ model }) => {
    notInBlender(model);
    return call('vehicle.removeSirens', { sessionDir, model, backupDir: backupDir() });
  });
  // Licht-, Auspuff-, Neon- und Sitzpunkte
  handle('vehicle:points', async ({ model }) => ({
    ...(await call('vehicle.points', { sessionDir, model })), lamp: await call('vehicle.lampInfo', { sessionDir, model }),
  }));
  handle('vehicle:setPoints', async ({ model, points }) => {
    notInBlender(model);
    return call('vehicle.setPoints', { sessionDir, model, points, backupDir: backupDir() });
  });
  handle('vehicle:lampApply', async ({ model, settings: s }) => call('vehicle.lampApply', { sessionDir, model, settings: s, backupDir: backupDir() }));
  handle('vehicle:removeExtra', async ({ model, number }) => {
    notInBlender(model);
    return call('vehicle.removeExtra', { sessionDir, model, number, backupDir: backupDir() });
  });
  // Motorsounds
  handle('audio:info', async () => call('audio.info', { sessionDir }));
  handle('audio:setName', async ({ model, name }) => call('audio.setName', { sessionDir, model, audioName: name, backupDir: backupDir() }));
  handle('audio:wav', async ({ awc, index }) => {
    const r = await call('audio.wav', { awc: abs(awc), index });
    return { name: r.name, wav: Buffer.from(r.wav, 'base64') };
  });
  handle('audio:exportWav', async ({ awc, index, name }) => {
    const r = await dialog.showSaveDialog(win, {
      title: 'Sound als WAV speichern',
      defaultPath: path.join(settings.lastExportDir || app.getPath('desktop'), `${(name || 'sound').replace(/[^\w.-]/g, '_')}.wav`),
      filters: [{ name: 'WAV', extensions: ['wav'] }],
    });
    if (r.canceled) return null;
    settings.lastExportDir = path.dirname(r.filePath); saveSettings();
    return call('audio.wav', { awc: abs(awc), index, outFile: r.filePath });
  });
  handle('audio:exportAll', async ({ awc }) => {
    const d = await dialog.showOpenDialog(win, { title: 'Alle Sounds exportieren nach …', properties: ['openDirectory', 'createDirectory'], defaultPath: settings.lastExportDir });
    if (d.canceled) return null;
    settings.lastExportDir = d.filePaths[0]; saveSettings();
    const out = path.join(d.filePaths[0], path.basename(awc, '.awc'));
    const r = await call('audio.exportAll', { awc: abs(awc), outDir: out });
    shell.openPath(out);
    return r;
  });
  handle('audio:replace', async ({ awc, index, wav }) => call('audio.replace', { awc: abs(awc), index, wav, backupDir: backupDir() }));
  handle('audio:edit', async ({ awc, index, name }) => {
    const dir = path.join(sessionDir, 'bearbeiten', 'audio', path.basename(awc, '.awc'));
    const file = path.join(dir, `${String(name || index).replace(/[^\w.-]/g, '_')}.wav`);
    await call('audio.wav', { awc: abs(awc), index, outFile: file });
    const err = await openInAudioEditor(file);
    if (err) throw new Error(`Kein Programm für WAV gefunden (${err}). Bitte Audacity installieren oder in den Einstellungen wählen.`);
    watchFile(`${awc}|${index}`, file, async () => {
      try {
        const r = await call('audio.replace', { awc: abs(awc), index, wav: file, backupDir: backupDir() });
        send('audio:updated', { awc, index, name, note: r.note });
      } catch (e) {
        send('toast', { type: 'error', text: `${name}: ${e.message}` });
      }
    });
    return { file, editor: settings.audioEditor || '' };
  });
  handle('audio:exportPack', async ({ source }) => {
    const d = await dialog.showOpenDialog(win, { title: 'Sound-Pack exportieren nach …', properties: ['openDirectory', 'createDirectory'], defaultPath: settings.lastExportDir });
    if (d.canceled) return null;
    settings.lastExportDir = d.filePaths[0]; saveSettings();
    const src = path.join(sessionDir, 'audio', source);
    const out = path.join(d.filePaths[0], `${source}_sounds`);
    fs.rmSync(out, { recursive: true, force: true });
    fs.cpSync(src, out, { recursive: true });
    shell.openPath(out);
    return { folder: out };
  });
  handle('audio:relGet', async ({ file }) => call('audio.relGet', { file: abs(file) }));
  handle('audio:relSet', async ({ file, xml }) => call('audio.relSet', { file: abs(file), xml, backupDir: backupDir() }));

  // Folierungen (Liveries)
  const rel = (p) => path.relative(sessionDir, p).split(path.sep).join('/');
  handle('livery:info', async ({ yft, ytds, model }) => {
    const r = await call('livery.info', { yft: abs(yft), ytds: (ytds || []).map(abs), ...(model ? { sessionDir, model } : {}) });
    return { ...r, targetYtd: r.targetYtd ? rel(r.targetYtd) : null, liveries: r.liveries.map((l) => ({ ...l, ytd: rel(l.ytd) })) };
  });
  handle('livery:template', async ({ yft, size, bgYtd, bgName, mode }) => {
    let outFile;
    if (mode === 'save') {
      const r = await dialog.showSaveDialog(win, {
        title: 'UV-Vorlage speichern',
        defaultPath: path.join(settings.lastExportDir || app.getPath('desktop'), `${path.basename(yft, '.yft').replace(/_hi$/, '')}_folien_vorlage${bgName ? '_' + bgName : ''}.png`),
        filters: [{ name: 'PNG', extensions: ['png'] }],
      });
      if (r.canceled) return null;
      outFile = r.filePath;
      settings.lastExportDir = path.dirname(outFile); saveSettings();
    } else {
      outFile = path.join(sessionDir, 'bearbeiten', 'vorlagen', `${path.basename(yft, '.yft')}_vorlage.png`);
    }
    const res = await call('livery.template', { yft: abs(yft), size: size || 2048, outFile, bgYtd: bgYtd ? abs(bgYtd) : null, bgName: bgName || null });
    if (mode === 'edit') await openInEditor(outFile);
    return res;
  });
  handle('livery:add', async ({ ytd, base, images }) => call('livery.add', { ytd: abs(ytd), base, images, backupDir: backupDir() }));
  handle('livery:create', async ({ ytd, base, size }) => call('livery.create', { ytd: abs(ytd), base, size: size || 2048, backupDir: backupDir() }));
  // Folien-Platz, Tuning-Folien und Kennzeichen – alles zurücknehmbar (Live-Editor: „Letzten Schritt zurücknehmen“)
  const streamOf = (model) => ['.yft', '_hi.yft'].map((x) => path.join(sessionDir, 'stream', model + x));
  const watched = () => ['stream', 'data'].map((d) => path.join(sessionDir, d));
  handle('livery:makeSlot', async ({ model, ytds, mode, size }) => {
    notBlocked([model]);
    const y = (ytds || []).map(abs);
    return withUndo([...streamOf(model), ...y, ...sessionMeta()], 'Folien-Platz', () => call('livery.makeSlot', {
      sessionDir, vanillaCache: vanillaCache(), model, ytds: y, mode: mode || 'auto', size: size || 2048, backupDir: backupDir() }), watched());
  });
  handle('livery:enableFlag', async ({ model }) => withUndo(sessionMeta(), 'Folien-Kennzeichen', () => call('livery.enableFlag', { sessionDir, vanillaCache: vanillaCache(), model, backupDir: backupDir() }), watched()));
  handle('livery:addTuning', async ({ model, image, copy, label, size }) => {
    notBlocked([model]);
    const r = await withUndo(sessionMeta(), 'Neue Tuning-Folie', () => call('livery.addTuning', { sessionDir, model, image: image || '', copy: copy || '', label: label || '', size: size || 2048, backupDir: backupDir() }), watched());
    return { ...r, file: rel(r.file) };
  });
  handle('livery:removeTuning', async ({ model, name }) => {
    notBlocked([model, name]);
    return withUndo([...streamOf(name), path.join(sessionDir, 'stream', name + '.ytd'), ...sessionMeta()], 'Tuning-Folie gelöscht', () => call('livery.removeTuning', { sessionDir, model, name, backupDir: backupDir() }), watched());
  });
  // Ohne Folie fahren: durchsichtige Folie anlegen · Folie, mit der das Auto erscheint
  handle('livery:blank', async ({ model, yft, ytds }) => {
    notBlocked([model]);
    const y = (ytds || []).map(abs);
    return withUndo(y, 'Ohne Folie', () => call('livery.blank', { sessionDir, yft: abs(yft), ytds: y, backupDir: backupDir() }));
  });
  handle('livery:spawn', async ({ model, number }) => withUndo(sessionMeta(), 'Folie beim Erscheinen', () => call('livery.spawn', { sessionDir, vanillaCache: vanillaCache(), model, number, backupDir: backupDir() }), watched()));
  // Lackierbar machen
  handle('paintwork:info', async ({ model, ytds }) => call('paintwork.info', { sessionDir, model, ytds: (ytds || []).map(abs) }));
  handle('paintwork:apply', async ({ model, ytds, areas, detail, keep, parts }) => {
    notBlocked([model]);
    const y = (ytds || []).map(abs), p = (parts || []).map(abs);
    return withUndo([...streamOf(model), ...p.flatMap((f) => [f, f.replace(/\.yft$/i, '_hi.yft')]), ...y, ...sessionMeta()], 'Lackierbar gemacht', () => call('paintwork.apply', {
      sessionDir, vanillaCache: vanillaCache(), model, ytds: y, areas, detail: detail ? 'true' : 'false', keep: keep ? 'true' : 'false', parts: p, size: 2048, backupDir: backupDir() }), watched());
  });
  // Logos entfernen
  handle('logos:find', async ({ model }) => call('logos.find', { sessionDir, model }));
  handle('logos:parts', async ({ files }) => ({ files: (await call('logos.parts', { sessionDir, files: files.map(abs) })).files.map(rel) }));
  handle('logos:pick', async ({ model, point }) => call('logos.pick', { sessionDir, model, point }));
  handle('logos:remove', async ({ model, items, parts }) => {
    notBlocked([model]);
    const p = (parts || []).map(abs);
    return withUndo([...streamOf(model), ...p.flatMap((f) => [f, f.replace(/\.yft$/i, '_hi.yft')])], 'Logos entfernt', () => call('logos.remove', { sessionDir, model, items, parts: p, backupDir: backupDir() }));
  });
  handle('logos:clearPrint', async ({ model, name, ytds }) => {
    notBlocked([model]);
    const y = (ytds || []).map(abs);
    return withUndo([...streamOf(model), ...y], 'Aufdruck entfernt', () => call('logos.clearPrint', { sessionDir, model, name, ytds: y, backupDir: backupDir() }));
  });
  handle('logos:smooth', async ({ model, point, radius, ytds }) => {
    notBlocked([model]);
    const y = (ytds || []).map(abs);
    return withUndo([...streamOf(model), ...y], 'Logo geglättet', () => call('logos.smooth', { sessionDir, model, point, radius: radius + 1e-9, ytds: y, backupDir: backupDir() }));
  });
  handle('livery:remove', async ({ ytd, base, name }) => call('livery.remove', { ytd: abs(ytd), base, name, backupDir: backupDir() }));

  // Modelle
  handle('model:blender', async ({ model, ytds }) => openInBlender({ model, ytds }));
  handle('file:export', async ({ file }) => {
    const r = await dialog.showSaveDialog(win, { title: 'Datei speichern', defaultPath: path.join(settings.lastExportDir || app.getPath('desktop'), path.basename(file)) });
    if (r.canceled) return null;
    settings.lastExportDir = path.dirname(r.filePath); saveSettings();
    fs.copyFileSync(abs(file), r.filePath);
    return { file: r.filePath };
  });
  handle('file:replace', async ({ file, source }) => call('file.replace', { file: abs(file), source, backupDir: backupDir() }));

  // FiveM-Export
  handle('fivem:export', async ({ outDir, resourceName }) => {
    rememberExportDir(outDir);
    return call('fivem.export', { ...gameArgs(), sessionDir, outDir, resourceName });
  });
  /** Zu große Texturen im fertigen Export (nicht in den geöffneten Dateien) finden und verkleinern. */
  handle('export:big', async ({ folder }) => call('export.big', { folder }));
  handle('export:shrink', async ({ folder, files }) => call('export.shrink', { folder, files }));
  handle('fivem:exists', async ({ outDir, resourceName }) => fs.existsSync(path.join(outDir, safeResourceName(resourceName))));

  handle('shell:open', async ({ target }) => { await shell.openPath(target); return true; });
  handle('shell:show', async ({ target }) => { shell.showItemInFolder(target); return true; });

  // ------------------------------------------------ Fehler melden (nichts wird von selbst verschickt)
  handle('report:build', async ({ view }) => {
    const keys = await call('keys.status').catch(() => null);
    return report.build({ version: app.getVersion(), packed: isPacked, settings, setup: setupStatus, keys: !!(keys && keys.loaded), view, logFiles: [`${logFile()}.alt`, logFile()] });
  });
  handle('report:client', async ({ text }) => { logLine(`[oberfläche] ${String(text).slice(0, 3000)}`); return true; });
  handle('report:copy', async ({ text }) => { clipboard.writeText(String(text)); return true; });
  handle('report:save', async ({ text }) => {
    const r = await dialog.showSaveDialog(win, { title: 'Bericht speichern', defaultPath: path.join(app.getPath('documents'), 'gta-tool-fehlerbericht.txt'), filters: [{ name: 'Textdatei', extensions: ['txt'] }] });
    if (r.canceled || !r.filePath) return null;
    fs.writeFileSync(r.filePath, `\uFEFF${text}`);
    return r.filePath;
  });
  handle('report:github', async ({ title, text }) => {
    const { url, cut } = report.issueUrl(title, text);
    if (cut) clipboard.writeText(String(text));
    if (!process.env.GTA_TOOL_HIDDEN) await shell.openExternal(url);   // unsichtbare Tests öffnen keinen Browser
    return { cut, length: url.length };
  });

  // ------------------------------------------------ Bilder aus der 3D-Ansicht
  handle('icon:folder', async () => {
    const start = settings.lastIconDir && fs.existsSync(settings.lastIconDir) ? settings.lastIconDir : app.getPath('pictures');
    const r = await dialog.showOpenDialog(win, { title: 'Ordner für die Bilder wählen', properties: ['openDirectory', 'createDirectory'], defaultPath: start });
    if (r.canceled || !r.filePaths.length) return null;
    settings.lastIconDir = r.filePaths[0]; saveSettings();
    return r.filePaths[0];
  });
  handle('icon:save', async ({ folder, name, data }) => {
    const file = String(name).replace(/[<>:"/\\|?*\x00-\x1f]/g, '_');
    let to = folder ? path.join(folder, file) : null;
    if (!to) {
      const start = settings.lastIconDir && fs.existsSync(settings.lastIconDir) ? settings.lastIconDir : app.getPath('pictures');
      const r = await dialog.showSaveDialog(win, { title: 'Bild speichern', defaultPath: path.join(start, file), filters: [{ name: 'PNG-Bild', extensions: ['png'] }] });
      if (r.canceled || !r.filePath) return null;
      to = r.filePath; settings.lastIconDir = path.dirname(to); saveSettings();
    }
    fs.writeFileSync(to, Buffer.from(data));
    return to;
  });

  // Externe Links (nur bekannte Seiten)
  handle('shell:external', async ({ url }) => {
    const host = (() => { try { const u = new URL(String(url)); return u.protocol === 'https:' ? u.hostname : ''; } catch { return ''; } })();
    if (!['www.blender.org', 'github.com', 'www.rockstargames.com', 'store.steampowered.com', 'store.epicgames.com'].includes(host)) throw new Error('Link nicht erlaubt.');
    await shell.openExternal(url);
    return true;
  });

  // SFTP (Server)
  handle('sftp:servers', async () => sftp.list());
  handle('sftp:save', async ({ server, secret }) => ({ id: sftp.save(server, secret), servers: sftp.list() }));
  handle('sftp:delete', async ({ id }) => { sftp.remove(id); return sftp.list(); });
  handle('sftp:test', async ({ server, secret, useSaved }) => {
    let sec = secret;
    if (useSaved && server.id && (secret === undefined || secret === null)) sec = sftp.savedSecret(server.id);
    return sftp.test(server, sec);
  });
  handle('sftp:list', async ({ id, path: p }) => sftp.listDir(id, p));
  handle('sftp:download', async ({ id, paths }) => {
    const r = await sftp.download(id, paths);
    settings.sftpLast = { ...(settings.sftpLast || {}), id, importDir: path.posix.dirname(String(paths[0]).split('\\').join('/')) }; saveSettings();
    return r;
  });
  handle('sftp:last', async () => settings.sftpLast || {});
  handle('session:original', async () => (sessionDir ? call('session.original', { sessionDir }) : { name: null }));
  handle('sftp:exists', async ({ id, remoteDir, resourceName }) => sftp.exists(id, remoteDir, safeResourceName(resourceName)));
  handle('sftp:stage', async () => { const d = path.join(TEMP_ROOT, `sftp-export-${Date.now()}`); fs.mkdirSync(d, { recursive: true }); return d; });
  handle('sftp:upload', async ({ id, local, remoteDir }) => {
    const r = await sftp.upload(id, local, remoteDir);
    try { fs.rmSync(path.dirname(local), { recursive: true, force: true }); } catch { /* egal */ }
    settings.sftpLast = { ...(settings.sftpLast || {}), id, exportDir: remoteDir }; saveSettings();
    return r;
  });
  handle('sftp:pickKey', async () => {
    const r = await dialog.showOpenDialog(win, { title: 'Privaten Schlüssel wählen (z. B. id_ed25519 oder .ppk → vorher in OpenSSH umwandeln)', properties: ['openFile', 'showHiddenFiles'], defaultPath: path.join(os.homedir(), '.ssh') });
    return r.canceled ? null : r.filePaths[0];
  });

  // Einrichtung: GTA, Blender, Sollumz automatisch suchen
  handle('setup:check', async () => runSetupCheck({ force: true }));
  handle('setup:status', async () => setupStatus);

  // Updates
  handle('update:check', async () => checkForUpdates(true));
  handle('update:install', async () => { if (updateState.downloaded) { forceQuit = true; app.isQuitting = true; autoUpdater.quitAndInstall(false, true); } return true; });
  handle('update:state', async () => ({ ...updateState, version: app.getVersion() }));
}

// ------------------------------------------------------------------ Fenster

function createWindow() {
  win = new BrowserWindow({
    width: 1360,
    height: 860,
    minWidth: 1024,
    minHeight: 640,
    backgroundColor: '#0f121b',
    title: 'GTA Tool',
    // Nur für automatische Tests: Fenster außerhalb des Bildschirms, ohne Fokus (stört kein laufendes Spiel)
    show: !process.env.GTA_TOOL_HIDDEN,
    skipTaskbar: !!process.env.GTA_TOOL_HIDDEN,
    focusable: !process.env.GTA_TOOL_HIDDEN,
    ...(process.env.GTA_TOOL_HIDDEN ? { x: -5000, y: 0 } : {}),
    icon: path.join(__dirname, 'renderer', 'icon.png'),
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: true,
    },
  });
  Menu.setApplicationMenu(null);
  if (process.env.GTA_TOOL_HIDDEN) {
    win.webContents.setBackgroundThrottling(false);
    win.showInactive();
  }
  win.loadFile(path.join(__dirname, 'renderer', 'index.html'));
  win.webContents.on('will-navigate', (e) => e.preventDefault());
  win.webContents.setWindowOpenHandler(() => ({ action: 'deny' }));
  win.webContents.on('before-input-event', (_e, input) => {
    if (input.type === 'keyDown' && input.key === 'F12' && !isPacked) win.webContents.toggleDevTools();
  });

  let confirmed = false;
  win.on('close', (e) => {
    if (confirmed || forceQuit) return;
    e.preventDefault();
    win.webContents.send('app:closing');
  });
  ipcMain.removeHandler('app:close-confirmed');
  ipcMain.handle('app:close-confirmed', () => { confirmed = true; win.close(); });
}

// Fehler aus Netzwerk-Bibliotheken (z. B. SFTP-Zeitüberschreitung) dürfen das Tool nicht abstürzen lassen
process.on('uncaughtException', (err) => {
  try { logLine(`[uncaught] ${(err && err.stack) || err}`); } catch { /* egal */ }
  const m = String((err && err.message) || err || '');
  // SFTP-Bibliothek: dieselbe Zeitüberschreitung wird zusätzlich sauber über die Verbindung gemeldet → nur protokollieren
  if (/ssh2/.test(String(err && err.stack))) return;
  const text = /handshake|Timed out|ETIMEDOUT|ECONNRESET|connect:/i.test(m)
    ? 'Der Server hat nicht rechtzeitig geantwortet. Bitte später noch einmal versuchen (Server erreichbar? Internet?).'
    : `Unerwarteter Fehler: ${m}`;
  try { send('toast', { text, type: 'error' }); } catch { /* Fenster evtl. noch nicht da */ }
});

app.whenReady().then(() => {
  loadSettings();
  sftp.init({ getSettings: () => settings, saveSettings, safeStorage, send: (c, d) => send(c, d), tempRoot: TEMP_ROOT, backupRoot: path.join(app.getPath('userData'), 'server-sicherungen'), stateFile: path.join(app.getPath('userData'), 'sftp-stand.json'), log: logLine });
  cleanupOldSessions();
  startBackend();
  registerIpc();
  createWindow();
  win.webContents.once('did-finish-load', async () => {
    // GTA-Ordner schon bekannt: Schlüssel sofort laden, nicht erst nach der Programmsuche
    const known = settings.gtaPath && fs.existsSync(path.join(settings.gtaPath, 'GTA5.exe'));
    const keys = known ? loadKeys() : null, before = settings.gtaPath;
    await runSetupCheck({ force: false });
    if (!keys && settings.gtaPath === before) loadKeys();   // hat die Suche GTA gefunden, sind sie schon geladen
    setTimeout(() => checkForUpdates(false), 4000);
  });
});

app.on('before-quit', () => { app.isQuitting = true; });
app.on('window-all-closed', () => {
  app.isQuitting = true;
  cleanupAllSessions();
  sftp.closeAll();
  for (const s of blenderSessions.values()) { /* Blender bleibt offen – Nutzer entscheidet */ void s; }
  try { backend && backend.stdin.end(); } catch { /* egal */ }
  app.quit();
});
