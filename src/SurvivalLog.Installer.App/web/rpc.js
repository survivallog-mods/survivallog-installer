(function () {
  let nextId = 1;
  const pending = new Map();
  const progressListeners = new Set();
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
      const evtData = msg.data || {};
      progressListeners.forEach((fn) => fn(evtData));
      return;
    }
    const entry = pending.get(msg.id);
    if (!entry) {
      return;
    }
    pending.delete(msg.id);
    if (msg.ok) {
      entry.resolve(msg.data);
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
    if (typeof listener === 'function') {
      progressListeners.add(listener);
    }
    return () => progressListeners.delete(listener);
  }

  window.SLRpc = {
    onProgress,
    init: () => call('init', {}),
    scanDir: (gameDir) => call('scanDir', { gameDir: gameDir || '' }),
    browseDir: (initialDir) => call('browseDir', { initialDir: initialDir || '' }),
    buildPlan: (payload) => call('buildPlan', payload),
    runInstall: (payload) => call('runInstall', payload),
    previewUninstall: (itemIds, purgeAll) => call('previewUninstall', {
      itemIds: itemIds || [],
      purgeAll: Boolean(purgeAll)
    }),
    runUninstall: (itemIds, purgeAll) => call('runUninstall', {
      itemIds: itemIds || [],
      purgeAll: Boolean(purgeAll)
    }),
    openUrl: (url) => call('openUrl', { url: url || '' }),
    uiReady: () => call('uiReady', {})
  };
})();
