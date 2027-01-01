// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// TEMPORARY (Docs/USB_IMPLEMENT_GPS.md): pick the USB port(s) of plain u-blox receivers to use as the implement's GPS.
// The host does the work (desktop app only); this page lists ports, sends Connect / Disconnect and shows the status.
// Delete this file with the rest.
(function () {
  const $ = id => document.getElementById(id);
  const panel = $('usb-panel');
  let timer = null, st = null, built = '', sentOn = false;

  const press = (id, fn) => $(id).addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); fn(); });
  panel.addEventListener('pointerdown', e => e.stopPropagation()); // keep the map from panning
  panel.addEventListener('keydown', e => e.stopPropagation());

  press('usb-open', () => { panel.hidden = false; built = ''; refresh(); timer = setInterval(refresh, 1000); });
  press('usb-close', () => { panel.hidden = true; clearInterval(timer); });
  press('usb-refresh', () => { built = ''; refresh(); });
  for (const id of ['usb-one', 'usb-two']) $(id).addEventListener('change', () => { layout(); });
  press('usb-go', () => {
    if (!iHoldControl) { say(tr('Take control first.')); return; }
    if (st && st.connected) { send('disconnect', ''); return; }
    const two = $('usb-two').checked;
    const a = $('usb-a').value, b = two ? $('usb-b').value : '';
    // the implement's listener only runs with Implement GPS on
    if (!$('nio-impl-on').checked) { cfgSend('conn.implementGpsEnabled', '1'); }
    send('connect', a + '|' + b);
  });

  function send(cmd, arg) {
    fetch('/usbgps/do?client=' + encodeURIComponent(myClientId || '') + '&cmd=' + cmd, { method: 'POST', body: arg })
      .then(r => r.json()).then(j => { say(j.message ? tr(j.message) : ''); setTimeout(refresh, 300); })
      .catch(() => say(tr('Could not reach the app.')));
  }
  function say(t) { const m = $('usb-msg'); m.textContent = t; m.hidden = !t; }
  function layout() {
    const two = $('usb-two').checked;
    $('usb-brow').hidden = !two; $('usb-twohint').hidden = !two;
    $('usb-alabel').textContent = two ? tr('First receiver (right of the implement)') : tr('Receiver');
  }
  function fill(sel, ports, keep) {
    const prev = keep || sel.value;
    sel.replaceChildren();
    for (const p of ports) { const o = document.createElement('option'); o.value = o.textContent = p; sel.appendChild(o); }
    if (ports.includes(prev)) sel.value = prev;
  }
  function refresh() {
    fetch('/usbgps/status', { cache: 'no-store' }).then(r => r.json()).then(render).catch(() => {});
  }
  const ageText = ms => ms < 0 ? tr('nothing yet') : ms < 2000 ? tr('now') : tr('{s} s ago', { s: Math.round(ms / 1000) });
  const fixName = q => ({ 0: "no fix", 1: "GPS", 2: "DGPS", 4: "RTK fixed", 5: "RTK float" })[q] || "no fix";
  function rxLines(r, name) {
    if (!r) return [];
    const l = [name + ' ' + r.port + ' (' + r.baud + ' baud): ' + tr(fixName(r.quality)) + ', ' + r.sats + ' ' + tr('satellites') + ', ' + tr('heard') + ' ' + ageText(r.ageMs)];
    if (r.heading !== null && r.heading !== undefined) {
      l.push('  ' + tr('Heading') + ' ' + r.heading.toFixed(1) + '°, ' + tr('roll') + ' ' + r.roll.toFixed(2) + '°, ' + tr('distance apart') + ' ' +
        (r.baselineCm / 100).toFixed(2) + ' m, ' + (r.relValid ? tr('fixed') : tr('not fixed yet')) + (r.refMissing ? ', ' + tr('corrections from the first receiver are not arriving') : ''));
    }
    return l;
  }
  function render(s) {
    st = s;
    if (!s.available) { $('usb-status').textContent = tr('This app has no USB receiver support (desktop app only).'); $('usb-go').disabled = true; return; }
    $('usb-go').disabled = false;
    const key = s.ports.join(',');
    if (key !== built) {
      built = key;
      fill($('usb-a'), s.ports, s.savedA); fill($('usb-b'), s.ports, s.savedB);
      if (s.savedB && !s.connected) $('usb-two').checked = true;
      layout();
    }
    $('usb-go').textContent = s.connected ? tr('Disconnect') : tr('Connect');
    if (s.message) say(tr(s.message)); else if ($('usb-msg').textContent && s.connected) say('');
    const lines = [];
    if (!s.ports.length) lines.push(tr('No USB serial ports found. Plug the receiver in and press Refresh.'));
    if (s.connected) {
      lines.push(tr('Connected. Sent {n} positions to the implement GPS.', { n: s.sent }) +
        (s.b ? ' ' + tr('{n} with heading and roll.', { n: s.sentWithHeading }) : ''));
      lines.push(...rxLines(s.a, s.b ? tr('First') : tr('Receiver')), ...rxLines(s.b, tr('Second')));
      lines.push(tr('Corrections from the app: {k} kB', { k: (s.corrBytes / 1024).toFixed(1) }));
    }
    $('usb-status').textContent = lines.join('\n');
  }
})();
