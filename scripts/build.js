// npm run build            → dist/win-unpacked (immer!)
// npm run build:installer  → zusätzlich Installer-EXE (nur nach Freigabe durch den Nutzer)
// node scripts/build.js --links → nur die Studio-Verknüpfungen neu anlegen (ohne Bauen)
// Veröffentlichen: Versions-Tag pushen → GitHub Actions (.github/workflows/release.yml)
const { execSync } = require('child_process');
const fs = require('fs');
const path = require('path');

const root = path.join(__dirname, '..');
const installer = process.argv.includes('--installer');
const run = (cmd) => execSync(cmd, { stdio: 'inherit', cwd: root });

if (!process.argv.includes('--links')) {
  run('node scripts/build-backend.js');
  console.log(`> Electron-Paket wird gebaut (${installer ? 'win-unpacked + Installer' : 'win-unpacked'}) …`);
  run(`npx electron-builder --win ${installer ? '' : '--dir'} --x64 --publish never`);
}

// Verknüpfungen: jedes Studio direkt starten (neue Studios auch in scripts/installer.nsh eintragen)
const STUDIOS = { Vehicle: 'vehicle', Clothing: 'clothing', MLO: 'mlo', Animation: 'anim', Prop: 'prop', Weapon: 'weapon', Animal: 'animal', Wheel: 'wheel', Island: 'island', Tattoo: 'tattoo', Hair: 'hair', Map: 'map', Ped: 'ped', Check: 'check' };
const label = (n) => (n === 'Check' ? 'Server-Check' : `${n} Studio`);
const unpacked = path.join(root, 'dist', 'win-unpacked');
const exe = path.join(unpacked, 'GTA Tool.exe');
if (fs.existsSync(exe)) {
  const q = (s) => `'${s.replace(/'/g, "''")}'`;
  const ps = '$w=New-Object -ComObject WScript.Shell;' + Object.entries(STUDIOS).map(([name, arg]) =>
    `$s=$w.CreateShortcut(${q(path.join(unpacked, `${label(name)}.lnk`))});$s.TargetPath=${q(exe)};$s.Arguments='--${arg}-studio';` +
    `$s.WorkingDirectory=${q(unpacked)};$s.IconLocation=${q(exe + ',0')};$s.Description='GTA Tool – ${label(name)}';$s.Save();`).join('');
  execSync(`powershell -NoProfile -Command "${ps}"`, { stdio: 'inherit' });
  console.log('> Fertig:', exe);
  console.log('> Direktstart:', Object.keys(STUDIOS).map(label).join(', '));
}
