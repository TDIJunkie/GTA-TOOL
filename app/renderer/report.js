'use strict';
// Dialog „Fehler melden“. Verschickt nichts von selbst: Der Text ist sichtbar und änderbar, erst ein Klick kopiert, speichert oder öffnet GitHub.

const Report = (() => {
  const { h, call, toast, modal } = UI;

  async function open(preset = '') {
    const r = await call('report:build', { view: App.view });
    if (!r) return;
    const what = h('textarea', { rows: 4, placeholder: 'z. B. „Ich wollte mein Auto exportieren, dann kam die Meldung …“' });
    what.value = preset;
    const box = h('textarea.mono', { rows: 12, spellcheck: 'false', style: { fontSize: '11.5px', whiteSpace: 'pre', overflow: 'auto' } });
    box.value = `${r.info}\n\n${r.errors.length ? `Letzte Meldungen (neueste oben):\n\n${[...r.errors].reverse().join('\n\n')}` : 'Im Protokoll stehen keine Fehler.'}`;
    const text = () => `Was ist passiert?\n${what.value.trim() || '(keine Angabe)'}\n\n${box.value.trim()}\n`;
    const markdown = () => `**Was ist passiert?**\n${what.value.trim() || '(keine Angabe)'}\n\n\`\`\`\n${box.value.trim().replace(/```/g, "'''")}\n\`\`\`\n`;
    modal({
      title: '🐞 Fehler melden', wide: true,
      body: h('div',
        h('div.field', h('label', 'Was hast du gemacht und was ist passiert?'), what),
        h('div.field', h('label', 'Dieser Bericht hilft beim Suchen'), box,
          h('div.hint', 'Dein Windows-Name, Server-Adressen, Benutzernamen und Schlüssel sind entfernt. Namen von Dateien und Ordnern können vorkommen. Du kannst im Feld alles ändern oder löschen.')),
        h('div.notice.info', 'Es wird nichts von selbst verschickt. „Bei GitHub melden“ öffnet die Seite des GTA Tools im Browser, der Text ist schon eingetragen. Dort ist er öffentlich, und du brauchst ein kostenloses GitHub-Konto.')),
      buttons: [
        { label: '📋 Kopieren', onClick: async () => { if (await call('report:copy', { text: text() })) toast('Kopiert. Du kannst den Bericht jetzt überall einfügen (Strg+V).'); return true; } },
        { label: '💾 Als Datei speichern', onClick: async () => { const f = await call('report:save', { text: text() }); if (f) toast(`Gespeichert: ${f}`); return true; } },
        { label: '🌐 Bei GitHub melden', primary: true, onClick: async () => {
          if (!what.value.trim()) { toast('Bitte schreib kurz dazu, was passiert ist.', 'warn'); what.focus(); return true; }
          const g = await call('report:github', { title: what.value.trim().split('\n')[0], text: markdown() });
          if (!g) return true;
          toast(g.cut ? 'GitHub öffnet sich im Browser. Der Bericht war zu lang und ist dort gekürzt. Der ganze Text liegt in der Zwischenablage (Strg+V).' : 'GitHub öffnet sich im Browser. Bitte dort noch absenden.', 'info', 10000);
          return false;
        } },
      ],
    });
    what.focus();
  }

  // Fehler der Oberfläche landen sonst nirgends – ins Protokoll schreiben, damit sie im Bericht stehen
  let left = 40;
  const log = (text) => { if (left-- > 0 && !/ResizeObserver/.test(text)) window.api.invoke('report:client', { text: String(text).slice(0, 3000) }); };
  window.addEventListener('error', (e) => log(`${e.message}\n${(e.error && e.error.stack) || `${e.filename}:${e.lineno}`}`));
  window.addEventListener('unhandledrejection', (e) => log((e.reason && (e.reason.stack || e.reason.message)) || e.reason));

  return { open };
})();
