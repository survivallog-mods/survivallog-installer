(function () {
  'use strict';

  function esc(value) {
    return String(value == null ? '' : value)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  function svg(inner, size, sw) {
    const s = size || 14;
    const w = sw || 2;
    return `<svg width="${s}" height="${s}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="${w}" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${inner}</svg>`;
  }

  const ICONS = {
    refresh: svg('<polyline points="23 4 23 10 17 10"/><polyline points="1 20 1 14 7 14"/><path d="M3.51 9a9 9 0 0 1 14.85-3.36L23 10M1 14l4.64 4.36A9 9 0 0 0 20.49 15"/>'),
    folder: svg('<path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"/>'),
    search: svg('<circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/>'),
    check: svg('<polyline points="20 6 9 17 4 12"/>', 14, 2.6),
    download: svg('<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" y1="15" x2="12" y2="3"/>'),
    trash: svg('<polyline points="3 6 5 6 21 6"/><path d="M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6"/><path d="M10 11v6"/><path d="M14 11v6"/>'),
    eye: svg('<path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z"/><circle cx="12" cy="12" r="3"/>'),
    alert: svg('<path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3Z"/><line x1="12" y1="9" x2="12" y2="13"/><line x1="12" y1="17" x2="12.01" y2="17"/>', 17),
    alertSm: svg('<path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3Z"/><line x1="12" y1="9" x2="12" y2="13"/><line x1="12" y1="17" x2="12.01" y2="17"/>', 12, 2.2),
    shield: svg('<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/>'),
    shieldSm: svg('<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/>', 12, 2.2),
    ext: svg('<path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"/><polyline points="15 3 21 3 21 9"/><line x1="10" y1="14" x2="21" y2="3"/>', 13),
    wifiOff: svg('<line x1="1" y1="1" x2="23" y2="23"/><path d="M16.72 11.06A10.94 10.94 0 0 1 19 12.55"/><path d="M5 12.55a10.94 10.94 0 0 1 5.17-2.39"/><line x1="12" y1="20" x2="12.01" y2="20"/>'),
    close: svg('<line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/>', 16),
    zoomIn: svg('<circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/><line x1="11" y1="8" x2="11" y2="14"/><line x1="8" y1="11" x2="14" y2="11"/>', 14),
    zoomOut: svg('<circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/><line x1="8" y1="11" x2="14" y2="11"/>', 14),
    layers: svg('<polygon points="12 2 2 7 12 12 22 7 12 2"/><polyline points="2 17 12 22 22 17"/><polyline points="2 12 12 17 22 12"/>', 12, 2.2),
    plug: svg('<path d="M12 22v-5"/><path d="M9 8V2"/><path d="M15 8V2"/><path d="M18 8v5a4 4 0 0 1-4 4h-4a4 4 0 0 1-4-4V8Z"/>', 12, 2.2),
    box: svg('<path d="M21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16z"/><polyline points="3.27 6.96 12 12.01 20.73 6.96"/><line x1="12" y1="22.08" x2="12" y2="12"/>', 44, 1.5)
  };

  const PALETTES = [
    ['#5c1e2a', '#1b1d33'],
    ['#1b443e', '#141e2e'],
    ['#4a3519', '#1b1d2b'],
    ['#253b63', '#161b2c'],
    ['#4d275c', '#1a1c2e'],
    ['#1f3e52', '#151c29']
  ];

  function hashId(str) {
    let h = 0;
    const s = String(str || '');
    for (let i = 0; i < s.length; i++) {
      h = ((h << 5) - h + s.charCodeAt(i)) | 0;
    }
    return Math.abs(h);
  }

  function coverPlaceholderSvg(workshopId, titleText, offline) {
    const cleanId = String(workshopId || '').replace(/[^a-zA-Z0-9_-]/g, '');
    const idLabel = esc('ID ' + (workshopId || 'unknown'));
    const rawTitle = String(titleText || workshopId || '工坊条目');
    const shortTitle = esc(rawTitle.length > 14 ? rawTitle.slice(0, 14) + '…' : rawTitle);
    const gid = 'slg_' + (cleanId || hashId(rawTitle));

    if (offline) {
      return `<svg class="cover-art-svg" viewBox="0 0 360 202" xmlns="http://www.w3.org/2000/svg" aria-hidden="true">
        <defs><linearGradient id="${gid}" x1="0" y1="0" x2="1" y2="1"><stop offset="0%" stop-color="#1e2436"/><stop offset="100%" stop-color="#121622"/></linearGradient></defs>
        <rect width="360" height="202" fill="url(#${gid})"/>
        <g opacity="0.16" stroke="#939db4" stroke-width="1"><line x1="0" y1="50" x2="360" y2="50"/><line x1="0" y1="101" x2="360" y2="101"/><line x1="0" y1="152" x2="360" y2="152"/><line x1="90" y1="0" x2="90" y2="202"/><line x1="180" y1="0" x2="180" y2="202"/><line x1="270" y1="0" x2="270" y2="202"/></g>
        <text x="180" y="96" text-anchor="middle" fill="#b4bcd0" font-size="16" font-family="Segoe UI, Microsoft YaHei UI, sans-serif" font-weight="600">${shortTitle}</text>
        <text x="180" y="122" text-anchor="middle" fill="#939db4" font-size="12" font-family="Consolas, monospace">离线无封面 · ${idLabel}</text>
      </svg>`;
    }

    const pair = PALETTES[hashId(workshopId || rawTitle) % PALETTES.length];
    return `<svg class="cover-art-svg" viewBox="0 0 360 202" xmlns="http://www.w3.org/2000/svg" aria-hidden="true">
      <defs><linearGradient id="${gid}" x1="0" y1="0" x2="1" y2="1"><stop offset="0%" stop-color="${pair[0]}"/><stop offset="100%" stop-color="${pair[1]}"/></linearGradient></defs>
      <rect width="360" height="202" fill="url(#${gid})"/>
      <circle cx="305" cy="36" r="96" fill="rgba(255,255,255,0.06)"/>
      <circle cx="48" cy="182" r="82" fill="rgba(0,0,0,0.22)"/>
      <rect x="22" y="132" width="144" height="24" rx="5" fill="rgba(10,12,18,0.52)"/>
      <text x="32" y="148" fill="#eceae4" font-size="11.5" font-family="Consolas, monospace">${idLabel}</text>
      <text x="22" y="114" fill="#ffffff" font-size="22" font-weight="700" font-family="Segoe UI, Microsoft YaHei UI, sans-serif">${shortTitle}</text>
    </svg>`;
  }

  window.WSIcons = { esc, ICONS, coverPlaceholderSvg };
})();
