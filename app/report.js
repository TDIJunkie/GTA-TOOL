'use strict';
// „Fehler melden“: stellt Versionen und die letzten Fehler aus dem Protokoll zusammen – ohne Namen, Adressen und Zugangsdaten.
// Es wird nichts von selbst verschickt. Der Nutzer sieht den Text vorher und entscheidet, was damit passiert.

const fs = require('fs');
const os = require('os');

const ISSUES = 'https://github.com/TDIJunkie/GTA-TOOL/issues/new';
const esc = (s) => String(s).replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

/** Entfernt alles Persönliche: Windows-Name, Rechnername, Server, Benutzer, Adressen, Schlüssel. */
function clean(text, servers = []) {
  let t = String(text || '');
  const swap = (word, to) => {
    if (!word || String(word).length < 3) return;
    t = t.replace(new RegExp(`(^|[^\\p{L}\\p{N}])${esc(word)}(?=$|[^\\p{L}\\p{N}])`, 'giu'), (_m, a) => a + to);
  };
  for (const s of servers) {
    // Ordner auf dem Server zuerst: darin können Benutzername und Servername stecken
    if (s.remoteDir && s.remoteDir.length > 3) t = t.split(s.remoteDir).join('<Serverordner>');
    swap(s.host, '<Server>'); swap(s.username, '<Benutzer>'); swap(s.name, '<Server>');
    if (s.keyPath) t = t.split(s.keyPath).join('<Schlüsseldatei>');
  }
  t = t.replace(/([a-z]:[\\/]+(?:users|benutzer)[\\/]+)[^\\/\r\n"'<>|:*?]+/gi, '$1<Name>');
  let user = '';
  try { user = os.userInfo().username; } catch { /* egal */ }
  swap(user, '<Name>'); swap(os.hostname(), '<PC>');
  return t
    .replace(/[\p{L}\p{N}._%+-]+@[\p{L}\p{N}.-]+\.\p{L}{2,}/gu, '<E-Mail>')
    .replace(/\b(?:\d{1,3}\.){3}\d{1,3}\b/g, '<IP>')
    .replace(/\b((?:s?ftps?|https?):\/\/)(?!github\.com|www\.blender\.org)[^\s"'<>]+/gi, '$1<Adresse>')
    .replace(/\b(pass(?:wor[dt])?|kennwort|token|secret|api[_-]?key|license[_-]?key|aeskey)("?\s*[:=]\s*"?)[^\s",;]+/gi, '$1$2***')
    .replace(/\b[0-9a-f]{32,}\b/gi, '***')
    .replace(/\bcfxk_\w+/gi, '***')
    .replace(/[A-Za-z0-9+/]{40,}={0,2}/g, (m) => (/[\\/].*[\\/]/.test(m) && !/\d/.test(m) ? m : '***'));
}

/** Einträge des Protokolls (jeder beginnt mit einem Zeitstempel), neueste zuletzt. */
function entries(files) {
  let text = '';
  for (const f of files) {
    try {
      const size = fs.statSync(f).size, len = Math.min(size, 400 * 1024), b = Buffer.alloc(len), fd = fs.openSync(f, 'r');
      try { fs.readSync(fd, b, 0, len, size - len); } finally { fs.closeSync(fd); }
      text += `${b.toString('utf8')}\n`;
    } catch { /* gibt es noch nicht */ }
  }
  const out = [];
  for (const line of text.split(/\r?\n/)) {
    const m = line.match(/^(\d{4}-\d\d-\d\dT[\d:.]+Z) (.*)$/);
    if (m) out.push({ time: m[1], lines: [m[2]] });
    else if (out.length && line.trim() && !/^\s+at (?:node:|Socket\.|addChunk|Readable\.|Pipe\.|process\.)|\(node:/.test(line)) out[out.length - 1].lines.push(line);
  }
  return out;
}

/** Die letzten Fehler, ohne die üblichen Statusmeldungen und ohne Doppeltes (Backend und Oberfläche melden dasselbe). */
function lastErrors(files, max = 25) {
  const list = entries(files).filter((e) => !/^\[update\] (?!.*(fehler|error))/i.test(e.lines[0]) && !/^\[backend\] beendet \(0\)/.test(e.lines[0]));
  const msg = (e) => e.lines[0].replace(/^\[[^\]]+\]\s*/, '').replace(/^(FEHLER: )?(?:[\w.]*(?:Error|Exception): )?/, '').replace(/[„“"]/g, '"').slice(0, 80);
  const out = [];
  for (const e of list) {
    const same = out.slice(-3).find((o) => msg(o) === msg(e) && Math.abs(Date.parse(o.time) - Date.parse(e.time)) < 1500);
    if (same) { if (/^\[backend\]/.test(e.lines[0])) same.lines.push(...e.lines.slice(1)); else same.lines[0] = `${e.lines[0].match(/^\[[^\]]+\]/)?.[0] || ''} ${same.lines[0]}`; continue; }
    const again = out.at(-1);
    if (again && msg(again) === msg(e)) { again.count = (again.count || 1) + 1; again.time = e.time; continue; }
    out.push({ ...e, lines: [...e.lines] });
  }
  return out.slice(-max).map((e) => `${e.time.slice(0, 19).replace('T', ' ')}${e.count ? ` (${e.count}×)` : ''}  ${e.lines.slice(0, /UserError/.test(e.lines.join(' ')) ? 1 : 9).join('\n').slice(0, 1400)}`);
}

function build({ version, packed, settings, setup, keys, view, logFiles }) {
  const servers = settings.sftpServers || [];
  const yes = (o, text) => (o && o.ok ? text || 'gefunden' : 'nicht gefunden');
  const st = setup || {};
  const info = [
    `GTA Tool ${version}${packed ? '' : ' (Entwicklung)'}`,
    `Windows ${os.release()} · ${Math.round(os.totalmem() / 2 ** 30)} GB RAM · ${(os.cpus()[0] || {}).model || '?'}`,
    `GTA V: ${yes(st.gta)} · Schlüssel: ${keys ? 'geladen' : 'nicht geladen'}`,
    `Blender: ${yes(st.blender, st.blender && (st.blender.version || 'gefunden'))} · Sollumz: ${yes(st.sollumz, st.sollumz && (st.sollumz.version || 'gefunden'))}`,
    view ? `Bereich: ${view}` : null,
  ].filter(Boolean).join('\n');
  const errors = lastErrors(logFiles);
  return { info: clean(info, servers), errors: errors.map((e) => clean(e, servers)) };
}

/** Vorausgefüllte Meldung bei GitHub. Die Adresse darf nicht zu lang werden, deshalb nur so viele Fehler wie passen. */
function issueUrl(title, text) {
  let body = String(text || '');
  const url = () => `${ISSUES}?title=${encodeURIComponent(String(title || 'Fehler').slice(0, 120))}&body=${encodeURIComponent(body)}`;
  while (url().length > 7000 && body.length > 200) body = `${body.slice(0, Math.floor(body.length * 0.9)).trimEnd()}`;
  return { url: url(), cut: body.length < String(text || '').length };
}

module.exports = { build, clean, issueUrl };
