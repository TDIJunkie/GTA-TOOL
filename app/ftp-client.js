'use strict';
// FTP/FTPS mit derselben Schnittstelle wie ssh2-sftp-client (nur die Teile, die sftp.js benutzt).
// Wichtig: Ordner werden per CWD betreten statt „LIST <pfad>“ – viele FTP-Server werten [ ] im Pfad sonst
// als Suchmuster, und FiveM-Ordner heißen oft „[mlo]“, „[assets]“ …

const { EventEmitter } = require('events');
const path = require('path');
const ftp = require('basic-ftp');

const posix = path.posix;

class FtpAdapter extends EventEmitter {
  constructor() {
    super();
    this.client = null; // kein SSH → kein exec (md5sum auf dem Server entfällt)
    this.ftp = new ftp.Client(30000);
    this.home = '/';
    this.queue = Promise.resolve();
  }

  /** basic-ftp erlaubt nur einen Auftrag gleichzeitig → alles nacheinander. */
  run(fn) {
    const p = this.queue.then(fn, fn);
    this.queue = p.catch(() => {});
    return p;
  }

  async connect({ host, port, username, password, secure }) {
    await this.ftp.access({
      host, port, user: username, password: password || '',
      secure: secure ? true : false,
      // Spiele-Hoster nutzen oft selbst ausgestellte Zertifikate
      secureOptions: secure ? { rejectUnauthorized: false } : undefined,
    });
    this.ftp.ftp.socket.on('close', () => this.emit('end'));
    try { this.home = String((await this.ftp.pwd()) || '/').replace(/\\/g, '/') || '/'; } catch { this.home = '/'; }
    return true;
  }

  abs(p) {
    const s = String(p || '.').replace(/\\/g, '/');
    return posix.normalize(s.startsWith('/') ? s : posix.join(this.home, s));
  }

  async realPath(p) { return this.abs(p); }

  async rawList(dir) {
    await this.ftp.cd(dir);
    return this.ftp.list();
  }

  static map(e) {
    return {
      name: e.name,
      type: e.isDirectory ? 'd' : e.isSymbolicLink ? 'l' : '-',
      size: e.size || 0,
      // Zeitstempel nur zum Wiedererkennen unveränderter Dateien – notfalls der Rohtext aus der Liste
      modifyTime: e.modifiedAt ? e.modifiedAt.getTime() : (e.rawModifiedAt || 0),
    };
  }

  list(dir) {
    return this.run(async () => (await this.rawList(this.abs(dir))).map(FtpAdapter.map));
  }

  async entry(p) {
    const a = this.abs(p);
    if (a === '/') return { name: '/', type: 'd', size: 0, modifyTime: 0 };
    let items;
    try { items = await this.rawList(posix.dirname(a)); } catch { return null; }
    const e = items.find((x) => x.name === posix.basename(a));
    return e ? FtpAdapter.map(e) : null;
  }

  exists(p) {
    return this.run(async () => {
      try { await this.ftp.cd(this.abs(p)); return 'd'; } catch { /* keine Ordner */ }
      const e = await this.entry(p);
      return e ? e.type : false;
    });
  }

  stat(p) {
    return this.run(async () => {
      const e = await this.entry(p);
      if (!e) throw new Error(`No such file: ${p}`);
      return { size: e.size, modifyTime: e.modifyTime, isDirectory: e.type === 'd' };
    });
  }

  get(remote, local) { return this.run(() => this.ftp.downloadTo(local, this.abs(remote))); }
  fastGet(remote, local) { return this.get(remote, local); }
  put(local, remote) { return this.run(() => this.ftp.uploadFrom(local, this.abs(remote))); }
  fastPut(local, remote) { return this.put(local, remote); }

  mkdir(p) {
    return this.run(async () => {
      await this.ftp.ensureDir(this.abs(p));
      await this.ftp.cd(this.home).catch(() => {});
    });
  }

  delete(p) { return this.run(() => this.ftp.remove(this.abs(p))); }
  rmdir(p) { return this.run(() => this.ftp.removeEmptyDir(this.abs(p))); }

  async end() { try { this.ftp.close(); } catch { /* egal */ } this.emit('end'); return true; }
}

module.exports = { FtpAdapter };
