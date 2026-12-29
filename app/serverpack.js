'use strict';
// Autopacks auf dem Server: Autos auflisten, nur das gewählte laden und beim Export wieder in dasselbe Pack schreiben.
// Welche Dateien gebraucht werden, sagt das Backend (ServerPack.cs). Hier werden sie geholt – in einen Spiegel-Ordner, der
// 24 Stunden bleibt: beim nächsten Auto aus demselben Pack muss nur noch geladen werden, was neu ist.

const path = require('path');
const fs = require('fs');
const crypto = require('crypto');

const KEEP = 262144;   // größere Dateien (Modelle, Texturen) liegen danach in der Sitzung und nicht noch einmal im Spiegel

module.exports = ({ call, sftp, tempRoot, vanillaCache }) => {
  const root = path.join(tempRoot, 'server-pack');
  const own = new Set();   // vor einem Abbruch schon selbst hochgeladen: kein „jemand hat das geändert“ beim nächsten Versuch
  let pack = null;   // das zuletzt aufgelistete Pack: { id, name, mirror, work }

  /** Spiegel-Ordner für die gewählten Server-Ordner öffnen und mit dem aktuellen Stand des Servers abgleichen. */
  async function openMirror(id, paths) {
    const { files, onlyDirs } = await sftp.tree(id, paths);
    if (!onlyDirs) return null;
    const base = path.join(root, crypto.createHash('md5').update(`${id}|${[...paths].sort().join('|')}`).digest('hex').slice(0, 16));
    const m = { id, dir: `${base}-dateien`, listFile: `${base}-liste.json`, standFile: `${base}-stand.json`, files, byRel: new Map(files.map((f) => [f.rel, f])) };
    fs.mkdirSync(m.dir, { recursive: true });
    try { m.stand = JSON.parse(fs.readFileSync(m.standFile, 'utf8')) || {}; } catch { m.stand = {}; }
    // Was sich auf dem Server geändert hat oder gelöscht wurde, gilt nicht mehr
    for (const rel of Object.keys(m.stand)) { const f = m.byRel.get(rel); if (!f || m.stand[rel] !== `${f.size}|${f.time}`) drop(m, rel); }
    fs.writeFileSync(m.listFile, JSON.stringify(files));
    save(m);
    return m;
  }
  const at = (m, rel) => path.join(m.dir, ...rel.split('/'));
  const save = (m) => fs.writeFileSync(m.standFile, JSON.stringify(m.stand));
  function drop(m, rel) { delete m.stand[rel]; try { fs.rmSync(at(m, rel), { force: true }); } catch { /* gesperrt */ } }

  async function load(m, rels, verb) {
    const files = rels.map((r) => m.byRel.get(r)).filter(Boolean);
    if (!files.length) return;
    for (const f of files) drop(m, f.rel);   // halb geladene Reste
    await sftp.fetch(m.id, files, m.dir, verb);
    for (const f of files) m.stand[f.rel] = `${f.size}|${f.time}`;
    save(m);
  }

  /** Fragt das Backend so lange, bis es keine weiteren Dateien mehr braucht. */
  async function until(m, ask, verb) {
    for (let i = 0; i < 12; i++) {
      const r = await ask();
      if (!r.need || !r.need.length) return r;
      await load(m, r.need, verb);
    }
    throw new Error('Das Pack ließ sich nicht vollständig lesen. Bitte noch einmal versuchen.');
  }

  /** Autos in den gewählten Ordnern auflisten. null = kein Autopack, dann ganz normal laden. */
  async function scan(id, paths) {
    pack = null;
    const m = await openMirror(id, paths);
    if (!m || !m.files.some((f) => /(^|\/)(fxmanifest|__resource)\.lua$/i.test(f.rel))) return null;
    const work = `${m.dir.replace(/-dateien$/, '')}-namen`;
    const r = await until(m, () => call('spack.scan', { dir: m.dir, listFile: m.listFile, work }), 'Autos werden gesucht');
    if (r.vehicles.length < 2) return null;
    pack = { id, m, work };
    return r;
  }
  const open = () => { if (!pack) throw new Error('Das Pack ist nicht mehr geöffnet. Bitte noch einmal vom Server öffnen.'); return pack; };

  /** Modell und Texturen eines Autos für die Vorschau holen. */
  async function peek(model) {
    const { m, work } = open();
    const r = await until(m, () => call('spack.peek', { dir: m.dir, listFile: m.listFile, work, model }), 'Vorschau wird geladen');
    return { file: at(m, r.file), ytds: r.ytds.map((y) => at(m, y)) };
  }

  /** Gewählte Autos laden und als Sitzung aufbauen. */
  async function take(keep, sessionDir) {
    const { id, m } = open(), args = { dir: m.dir, listFile: m.listFile, keep, vanillaCache: vanillaCache() };
    await until(m, () => call('spack.plan', args), 'Auto wird geladen');
    const server = sftp.list().find((s) => s.id === id);
    const r = await call('spack.build', { ...args, sessionDir, server: id, serverName: server ? server.name : '' });
    for (const rel of Object.keys(m.stand)) if (m.byRel.get(rel).size > KEEP) drop(m, rel);
    save(m);
    return r;
  }

  /** Geänderte Dateien des Packs zusammenstellen. Ergebnis: Ordner, puts und dels – oder { nothing: true }. */
  async function prepare(sessionDir, target, include, outDir) {
    const m = await openMirror(target.server, [target.remote]);
    if (!m) throw new Error(`Der Ordner ${target.remote} wurde auf dem Server nicht gefunden.`);
    const args = { sessionDir, res: target.key, include, listFile: m.listFile };
    // Was gleich ergänzt wird, immer frisch holen: auf manchen Servern ist die Uhrzeit der Dateien zu ungenau zum Vergleichen
    const { need } = await call('spack.touch', args);
    await load(m, need, 'Aktueller Stand wird geladen');
    return until(m, () => call('spack.back', { ...args, dir: m.dir, outDir, own: [...own] }), 'Aktueller Stand wird geladen');
  }

  async function upload(sessionDir, r) {
    const puts = r.puts.map((p) => ({ local: path.join(r.folder, ...p.rel.split('/')), rp: p.rp, rel: p.rel }));
    let up;
    try { up = await sftp.overlay(r.server, r.name, puts, r.dels); } catch (e) { for (const s of e.stamps || []) own.add(`${s.rp}|${s.size}|${s.time}`); throw e; }
    await call('spack.done', { sessionDir, stamps: up.stamps });
    return up;
  }

  return { scan, peek, take, prepare, upload, close: () => { pack = null; } };
};
