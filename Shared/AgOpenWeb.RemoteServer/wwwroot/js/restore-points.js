// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// Restore Settings (File / Application Menu › Restore Settings; fork only). A restore point is a copy of the settings,
// every vehicle and tool profile with its AutoSteer settings, and the NTRIP profiles (RestorePointService). The app
// keeps one before the Steer Wizard opens, before a reset, before putting another back and once a day; the operator
// makes one by hand; the installer keeps one setup of their own, saved or deleted only with the installer lock open,
// put back by anyone. The points come in the RestorePoints frame (onRestorePoints); putting one back or deleting it is
// the installer lock's Resets part (refused by the host while locked, hidden here).

// The words for each kind of point (RestorePointKind's keys).
const RP_KINDS = {
  installer: tr("Installer's setup"),
  byHand: tr('Made by hand'),
  beforeSteerWizard: tr('Before the Steer Wizard'),
  beforeReset: tr('Before a reset'),
  beforeRestore: tr('Before settings were put back'),
  daily: tr('Daily'),
};

// The Steer Wizard on a steering that is already set up says what it may change and that a restore point is kept
// (openSteerWizard in js/wizards.js). Set up: the WAS zero or the counts per degree are not the defaults. Only with a
// host that keeps restore points (it sends the defaults).
function restoreSteerSetUp() {
  const d = RestorePointsPage.steerDefaults();
  const a = typeof config !== 'undefined' && config ? config.autosteer : null;
  if (!d || !a) return false;
  return a.wasOffset !== d.wasOffset || Math.abs(a.countsPerDegree - d.countsPerDegree) > 1e-6;
}

const RestorePointsPage = (() => {
  const panel = document.getElementById('restore');
  const list = document.getElementById('rsp-list');
  const card = document.getElementById('rsp-installer');
  const diffBox = document.getElementById('rsp-diff');
  let state = null;          // the host's last RestorePoints frame
  let diffWanted = null;     // the point whose differences this page asked for
  let lockKey = '';          // the lock's state last drawn with (drawn again only when it changes)

  const isOpen = () => panel.classList.contains('open');
  const lockNow = () => (typeof statusBar !== 'undefined' && statusBar && statusBar.installerLock) || null;
  // The installer's setup is saved or deleted only with a PIN set and the lock open (the host checks it too).
  const installerOpen = () => { const il = lockNow(); return !!(il && il.pinSet && !il.locked); };
  // Putting a point back or deleting it is the lock's Resets part: hidden while it is locked (not the installer's setup).
  const resetsLocked = () => typeof installerLocked === 'function' && installerLocked('resets');
  const when = ms => {
    const d = new Date(ms);
    return isNaN(d) ? '' : d.toLocaleString(undefined, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
  };

  function send(cmd) {
    if (connState !== 'connected') return false;
    transport.send(cmd);
    return true;
  }

  function button(text, onPress, cls) {
    const b = document.createElement('button');
    b.className = 'rc-tgl rsp-btn' + (cls ? ' ' + cls : '');
    b.textContent = text;
    b.addEventListener('pointerdown', e => { e.stopPropagation(); if (!b.disabled) onPress(); });
    return b;
  }

  function askPutBack(p) {
    const what = p.kind === 'installer' ? tr("the installer's setup") : tr('the settings of {when}', { when: when(p.when) });
    showConfirm(tr('Put Back'),
      tr('Put back {what}? The settings in use are kept first as a restore point, so this can be undone.', { what }),
      // The differences shown were against the settings before: the box is closed (the host drops them too).
      () => { if (send('restore.apply|' + p.id)) { diffWanted = null; render(); } });
  }

  function askDelete(p) {
    const what = p.kind === 'installer' ? tr("the installer's setup") : tr('the restore point of {when}', { when: when(p.when) });
    showConfirm(tr('Delete'), tr('Delete {what}? It cannot be put back after that.', { what }), () => send('restore.delete|' + p.id));
  }

  function showDiff(p) {
    diffWanted = p.id;
    send('restore.diff|' + p.id);
    renderDiff();
  }

  // One point's line: what it is, when, the profiles in use then, and its buttons.
  function row(p) {
    const r = document.createElement('div'); r.className = 'rsp-row';
    const text = document.createElement('div'); text.className = 'rsp-text';
    const head = document.createElement('div'); head.className = 'rsp-head';
    head.textContent = (RP_KINDS[p.kind] || p.kind) + ' · ' + when(p.when);
    const sub = document.createElement('div'); sub.className = 'rsp-sub';
    sub.textContent = tr('{vehicle} / {tool} · {n} files', { vehicle: p.vehicle || '-', tool: p.tool || '-', n: p.files });
    text.append(head, sub);
    if (p.damaged) {
      const bad = document.createElement('div'); bad.className = 'rsp-bad';
      bad.textContent = tr('Changed outside the app: it is not put back.');
      text.appendChild(bad);
    }
    const btns = document.createElement('div'); btns.className = 'rsp-btns';
    btns.appendChild(button(tr('Differences'), () => showDiff(p), diffWanted === p.id ? 'on' : ''));
    const locked = p.kind !== 'installer' && resetsLocked();
    if (!locked) {
      const put = button(tr('Put Back'), () => askPutBack(p));
      put.disabled = !!p.damaged;
      btns.appendChild(put);
    }
    if (p.kind === 'installer' ? installerOpen() : !locked) btns.appendChild(button(tr('Delete'), () => askDelete(p)));
    r.append(text, btns);
    return r;
  }

  function renderDiff() {
    const d = state && state.diff;
    const p = state && diffWanted ? [state.installer, ...(state.points || [])].find(x => x && x.id === diffWanted) : null;
    if (!p) { diffBox.hidden = true; diffWanted = null; return; }
    diffBox.hidden = false;
    document.getElementById('rsp-diff-title').textContent =
      tr('What putting back {what} changes', { what: (RP_KINDS[p.kind] || p.kind) + ' · ' + when(p.when) });
    const body = document.getElementById('rsp-diff-rows');
    body.innerHTML = '';
    const note = document.getElementById('rsp-diff-more');
    if (!d || d.id !== p.id) { note.textContent = tr('Looking…'); return; }
    if (!d.rows.length) note.textContent = tr('Nothing: the settings in use are the same as this copy.');
    else note.textContent = d.more > 0 ? tr('{n} more not shown.', { n: d.more }) : '';
    for (const x of d.rows) {
      const line = document.createElement('tr');
      for (const v of [x.what, x.key || tr('(the whole file)'), x.now, x.then]) {
        const td = document.createElement('td'); td.textContent = v; line.appendChild(td);
      }
      body.appendChild(line);
    }
    const put = document.getElementById('rsp-diff-apply');
    put.hidden = p.kind !== 'installer' && resetsLocked();
    put.disabled = !!p.damaged;
    put.onpointerdown = e => { e.stopPropagation(); if (!put.disabled) askPutBack(p); };
  }

  function render() {
    const s = state;
    const inst = s && s.installer;
    card.innerHTML = '';
    if (inst) card.appendChild(row(inst));
    else {
      const none = document.createElement('div'); none.className = 'sa-hint';
      none.textContent = tr("Not saved yet. With the installer lock open (its PIN given), the installer saves the whole setup here; anyone can put it back.");
      card.appendChild(none);
    }
    const save = document.getElementById('rsp-saveinstaller');
    save.disabled = !installerOpen();
    save.textContent = inst ? tr("Replace the Installer's Setup") : tr("Save the Installer's Setup");
    document.getElementById('rsp-saveinstaller-hint').hidden = installerOpen();
    list.innerHTML = '';
    const points = (s && s.points) || [];
    if (!points.length) {
      const none = document.createElement('div'); none.className = 'sa-hint';
      none.textContent = tr('None yet.');
      list.appendChild(none);
    }
    for (const p of points) list.appendChild(row(p));
    document.getElementById('rsp-kept').textContent = s && s.kept
      ? tr('The newest {a} kept by the app and {b} made by hand are kept.', { a: s.kept.automatic, b: s.kept.byHand }) : '';
    renderDiff();
  }

  LN_NAV_PANELS.push('restore');
  panel.addEventListener('pointerdown', e => e.stopPropagation());
  document.getElementById('fm-restore').addEventListener('pointerdown', e => {
    e.stopPropagation();
    lnOpen('restore', 'ln-filemenu', () => { diffWanted = null; render(); });
  });
  document.getElementById('rsp-make').addEventListener('pointerdown', e => { e.stopPropagation(); send('restore.make'); });
  document.getElementById('rsp-saveinstaller').addEventListener('pointerdown', e => {
    e.stopPropagation();
    if (!installerOpen()) return;
    const replace = !!(state && state.installer);
    showConfirm(tr("Installer's Setup"),
      replace ? tr("Replace the installer's setup with the settings in use now?")
              : tr("Save the settings in use now as the installer's setup?"),
      () => send('restore.saveInstaller'));
  });
  document.getElementById('rsp-diff-close').addEventListener('pointerdown', e => {
    e.stopPropagation(); diffWanted = null; renderDiff(); render();
  });

  return {
    set(s) { state = s; if (isOpen()) render(); },
    onStatus() {
      const il = lockNow();
      const key = il ? [il.pinSet, il.locked, il.items].join('|') : '';
      if (key === lockKey) return;
      lockKey = key;
      if (isOpen()) render();
    },
    steerDefaults() { return state && state.steerDefaults ? state.steerDefaults : null; },
    render,
  };
})();
