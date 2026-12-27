(function () {
  'use strict';

  let nextId = 1;
  const pending = new Map();
  const progressListeners = new Set();
  const metaListeners = new Set();
  let bridgeAttached = false;

  function ensureBridge() {
    if (!window.chrome || !window.chrome.webview) {
      return null;
    }
    if (!bridgeAttached) {
      bridgeAttached = true;
      window.chrome.webview.addEventListener('message', handleMessage);
    }
    return window.chrome.webview;
  }

  function handleMessage(event) {
    let msg;
    try {
      msg = typeof event.data === 'string' ? JSON.parse(event.data) : event.data;
    } catch (_) {
      return;
    }
    if (!msg || typeof msg !== 'object') {
      return;
    }
    if (msg.event === 'progress') {
      const payload = msg.payload || {};
      progressListeners.forEach((fn) => fn(payload));
      return;
    }
    if (msg.event === 'metaUpdated') {
      const payload = msg.payload || {};
      metaListeners.forEach((fn) => fn(payload));
      return;
    }
    const entry = pending.get(msg.id);
    if (!entry) {
      return;
    }
    pending.delete(msg.id);
    if (msg.ok) {
      entry.resolve(msg.result);
    } else {
      entry.reject(new Error(msg.error || '操作失败，请稍后重试。'));
    }
  }

  function call(method, params) {
    const webview = ensureBridge();
    if (!webview) {
      return Promise.reject(new Error('未检测到 WebView2 通信桥接对象。'));
    }
    const id = nextId++;
    return new Promise((resolve, reject) => {
      pending.set(id, { resolve, reject });
      try {
        webview.postMessage(JSON.stringify({ id, method, params: params || {} }));
      } catch (err) {
        pending.delete(id);
        reject(err);
      }
    });
  }

  function onProgress(listener) {
    if (typeof listener === 'function') progressListeners.add(listener);
    return () => progressListeners.delete(listener);
  }

  function onMetaUpdated(listener) {
    if (typeof listener === 'function') metaListeners.add(listener);
    return () => metaListeners.delete(listener);
  }

  window.WSRpc = {
    onProgress,
    onMetaUpdated,
    uiReady: () => call('uiReady', {}),
    scan: (opts) => call('scan', {
      gameDir: (opts && opts.gameDir) || '',
      refreshMeta: Boolean(opts && opts.refreshMeta),
      offline: Boolean(opts && opts.offline)
    }),
    browseGameDir: (initialDir) => call('browseGameDir', { initialDir: initialDir || '' }),
    previewSync: (includeBase, workshopIds) => call('previewSync', {
      includeBase: Boolean(includeBase),
      workshopIds: Array.isArray(workshopIds) ? workshopIds : []
    }),
    executeSync: (includeBase, workshopIds, itemDecisions) => call('executeSync', {
      includeBase: Boolean(includeBase),
      workshopIds: Array.isArray(workshopIds) ? workshopIds : [],
      itemDecisions: itemDecisions || {}
    }),
    previewUninstall: (workshopIds) => call('previewUninstall', {
      workshopIds: Array.isArray(workshopIds) ? workshopIds : []
    }),
    executeUninstall: (workshopIds, modifiedDecisions) => call('executeUninstall', {
      workshopIds: Array.isArray(workshopIds) ? workshopIds : [],
      modifiedDecisions: modifiedDecisions || {}
    }),
    openPath: (kind, workshopId) => call('openPath', workshopId ? { kind, workshopId } : { kind })
  };
})();
