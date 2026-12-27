(function () {
  'use strict';

  const { ICONS, coverPlaceholderSvg } = window.WSIcons;
  const rpc = window.WSRpc;
  const views = window.WSViews;

  const state = {
    initLoading: true,
    scanning: false,
    executing: false,
    scanGeneration: 0,
    hasInitializedTab: false,
    gameDir: '',
    validGameDir: false,
    gameRunning: false,
    baseState: 'NotInstalled',
    baseVersion: '',
    baseMissingParts: [],
    bundledBaseVersion: '',
    baseChecked: true,
    workshopAppDirs: [],
    items: [],
    warnings: [],
    isDevMode: false,
    offline: false,
    offlineError: '',
    tab: 'actionable',
    search: '',
    selectedIds: new Set()
  };

  let toastTimer = null;
  let isComposing = false;

  const topEnvEl = document.getElementById('topEnv');
  const dirStripEl = document.getElementById('dirStrip');
  const bannersSlot = document.getElementById('bannersSlot');
  const offlineBannerSlot = document.getElementById('offlineBannerSlot');
  const toolbarSlot = document.getElementById('toolbarSlot');
  const cardsSlot = document.getElementById('cardsSlot');
  const actionBarEl = document.getElementById('actionBar');
  const devModeChip = document.getElementById('devModeChip');

  function showToast(msg) {
    const el = document.getElementById('toast');
    el.textContent = msg;
    el.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.remove('show'), 2800);
  }

  const modals = window.WSModals.createModalController({
    rpc,
    onShowToast: showToast,
    onBusyChange: (busy) => {
      state.executing = busy;
      topEnvEl.innerHTML = views.renderTopEnv(state);
      dirStripEl.innerHTML = views.renderDirStrip(state);
      actionBarEl.innerHTML = views.renderActionBar(state);
      bindStaticButtons();
    },
    onAfterMutation: (toastMsg) => {
      if (toastMsg) showToast(toastMsg);
      runScan({ gameDir: state.gameDir, refreshMeta: false });
    }
  });

  function syncSelectionWithItems() {
    const validIds = new Set(state.items.filter(views.canSelectForSync).map((i) => i.workshopId));
    for (const id of [...state.selectedIds]) {
      if (!validIds.has(id)) state.selectedIds.delete(id);
    }
  }

  function applyScanResult(res) {
    if (!res) return false;
    const nextGen = Number(res.generation) || 0;
    if (nextGen > 0 && nextGen < state.scanGeneration) return false;
    const prevBaseState = state.baseState;
    state.scanGeneration = nextGen || state.scanGeneration;
    state.gameDir = res.gameDir || '';
    state.validGameDir = Boolean(res.validGameDir);
    state.gameRunning = Boolean(res.gameRunning);
    state.baseState = res.baseState || 'NotInstalled';
    state.baseVersion = res.baseVersion || '';
    state.baseMissingParts = Array.isArray(res.baseMissingParts) ? res.baseMissingParts : [];
    state.bundledBaseVersion = res.bundledBaseVersion || '';
    state.workshopAppDirs = Array.isArray(res.workshopAppDirs) ? res.workshopAppDirs : [];
    state.items = Array.isArray(res.items) ? res.items : [];
    state.warnings = Array.isArray(res.warnings) ? res.warnings : [];
    state.isDevMode = Boolean(res.isDevMode);
    state.offline = false;
    state.offlineError = '';

    if (state.baseState !== 'Installed' && prevBaseState === 'Installed') {
      state.baseChecked = true;
    } else if (state.baseState !== 'Installed' && !state.hasInitializedTab) {
      state.baseChecked = true;
    }
    if (!state.bundledBaseVersion) {
      state.baseChecked = false;
    }

    devModeChip.hidden = !state.isDevMode;
    syncSelectionWithItems();

    if (!state.hasInitializedTab && state.items.length > 0) {
      const actionable = state.items.filter(views.canSelectForSync).length;
      state.tab = actionable > 0 ? 'actionable' : 'all';
      state.hasInitializedTab = true;
    }
    return true;
  }

  async function runScan({ gameDir, refreshMeta } = {}) {
    if (state.executing) return;
    state.scanning = true;
    topEnvEl.innerHTML = views.renderTopEnv(state);
    bindRescanBtn();
    try {
      const res = await rpc.scan({ gameDir: gameDir || '', refreshMeta: Boolean(refreshMeta) });
      const applied = applyScanResult(res);
      state.initLoading = false;
      state.scanning = false;
      if (applied) {
        renderAll();
        if (refreshMeta) showToast('已重新扫描 Steam 创意工坊');
      } else {
        topEnvEl.innerHTML = views.renderTopEnv(state);
        bindRescanBtn();
      }
    } catch (err) {
      state.initLoading = false;
      state.scanning = false;
      showToast('扫描失败：' + (err.message || '未知错误'));
      renderAll();
    }
  }

  async function boot() {
    document.getElementById('douyinIcon').innerHTML = ICONS.ext;
    state.initLoading = true;
    renderAll();
    try {
      const res = await rpc.scan({ gameDir: '', refreshMeta: false });
      applyScanResult(res);
    } catch (err) {
      state.warnings = ['初始化扫描失败：' + (err.message || '未知错误')];
    }
    state.initLoading = false;
    renderAll();
    setTimeout(() => {
      rpc.uiReady().catch(() => {});
    }, 0);
  }

  async function browseGameDir() {
    if (state.executing) return;
    try {
      const res = await rpc.browseGameDir(state.gameDir);
      if (res && !res.cancelled && res.selectedDir) {
        await runScan({ gameDir: res.selectedDir, refreshMeta: false });
      }
    } catch (err) {
      showToast('切换游戏目录失败：' + (err.message || '未知错误'));
    }
  }

  function bindRescanBtn() {
    const btn = document.getElementById('btnRescan');
    if (btn) btn.onclick = () => runScan({ gameDir: state.gameDir, refreshMeta: true });
  }

  function bindStaticButtons() {
    bindRescanBtn();
    const changeDir = document.getElementById('btnChangeDir');
    if (changeDir) changeDir.onclick = browseGameDir;
    const openPlugins = document.getElementById('btnOpenPlugins');
    if (openPlugins) {
      openPlugins.onclick = () => {
        if (state.executing) return;
        rpc.openPath('plugins').catch((err) => showToast(err.message));
      };
    }

    const selectAll = document.getElementById('btnSelectAll');
    if (selectAll) {
      selectAll.onclick = () => {
        if (state.executing) return;
        const selectable = state.items.filter(views.canSelectForSync);
        const allSelected = selectable.length > 0 && selectable.every((i) => state.selectedIds.has(i.workshopId));
        selectable.forEach((i) => {
          if (allSelected) state.selectedIds.delete(i.workshopId);
          else state.selectedIds.add(i.workshopId);
        });
        updateSelectionVisuals();
      };
    }

    const batchRun = document.getElementById('btnBatchRun');
    if (batchRun) {
      batchRun.onclick = () => {
        if (state.executing) return;
        const workshopIds = state.items.filter((i) => views.canSelectForSync(i) && state.selectedIds.has(i.workshopId)).map((i) => i.workshopId);
        const includeBase = state.validGameDir && state.baseState !== 'Installed' && Boolean(state.bundledBaseVersion) && state.baseChecked;
        if (!includeBase && workshopIds.length === 0) return;
        modals.openSync({ includeBase, workshopIds, baseVersion: state.bundledBaseVersion || state.baseVersion });
      };
    }
  }

  function bindBannerButtons() {
    const bannerBrowse = document.getElementById('btnBannerBrowse');
    if (bannerBrowse) bannerBrowse.onclick = browseGameDir;
    const redetect = document.getElementById('btnRedetect');
    if (redetect) redetect.onclick = () => runScan({ gameDir: state.gameDir, refreshMeta: false });
    const toggleBase = document.getElementById('btnToggleBase');
    if (toggleBase) {
      toggleBase.onclick = () => {
        if (state.executing) return;
        state.baseChecked = !state.baseChecked;
        bannersSlot.innerHTML = views.renderBanners(state);
        bindBannerButtons();
        actionBarEl.innerHTML = views.renderActionBar(state);
        bindStaticButtons();
      };
    }
    const inspectBase = document.getElementById('btnInspectBase');
    if (inspectBase) {
      inspectBase.onclick = () => {
        if (state.executing) return;
        modals.openInspectBase(state.baseState, state.bundledBaseVersion, state.baseMissingParts);
      };
    }
    const installBaseOnly = document.getElementById('btnInstallBaseOnly');
    if (installBaseOnly) {
      installBaseOnly.onclick = () => {
        if (state.executing) return;
        modals.openSync({ includeBase: true, workshopIds: [], baseVersion: state.bundledBaseVersion });
      };
    }
    const jumpIssues = document.getElementById('btnJumpIssues');
    if (jumpIssues) {
      jumpIssues.onclick = () => {
        if (state.executing) return;
        switchTab('issues');
      };
    }
  }

  function bindToolbar() {
    toolbarSlot.querySelectorAll('[data-tab]').forEach((btn) => {
      btn.onclick = () => switchTab(btn.dataset.tab);
    });
    const searchEl = document.getElementById('searchInput');
    if (!searchEl) return;
    searchEl.addEventListener('compositionstart', () => { isComposing = true; });
    searchEl.addEventListener('compositionend', (e) => {
      isComposing = false;
      state.search = e.target.value;
      updateCardsOnly();
    });
    searchEl.addEventListener('input', (e) => {
      if (e.isComposing || isComposing) return;
      state.search = e.target.value;
      updateCardsOnly();
    });
  }

  function bindEmptyButtons() {
    const emptyBrowse = document.getElementById('btnEmptyBrowse');
    if (emptyBrowse) emptyBrowse.onclick = browseGameDir;
    const openWs = document.getElementById('btnOpenWorkshopPage');
    if (openWs) {
      openWs.onclick = () => {
        if (state.executing) return;
        rpc.openPath('workshopPage').catch((err) => showToast(err.message));
      };
    }
    const emptyRescan = document.getElementById('btnEmptyRescan');
    if (emptyRescan) emptyRescan.onclick = () => runScan({ gameDir: state.gameDir, refreshMeta: true });
  }

  function switchTab(nextTab) {
    if (state.executing) return;
    state.tab = nextTab;
    toolbarSlot.querySelectorAll('[data-tab]').forEach((btn) => {
      const active = btn.dataset.tab === nextTab;
      btn.classList.toggle('active', active);
      btn.setAttribute('aria-selected', String(active));
    });
    bannersSlot.innerHTML = views.renderBanners(state);
    bindBannerButtons();
    updateCardsOnly();
  }

  function updateCardsOnly() {
    cardsSlot.innerHTML = views.renderCardsSlot(state);
    bindEmptyButtons();
  }

  function updateSelectionVisuals() {
    cardsSlot.querySelectorAll('.ws-card').forEach((card) => {
      const id = card.dataset.cardId;
      const sel = state.selectedIds.has(id);
      card.classList.toggle('selected', sel);
      const checkBtn = card.querySelector('.cover-check');
      if (checkBtn) {
        const item = state.items.find((i) => i.workshopId === id);
        const title = item ? views.getDisplayTitle(item) : id;
        checkBtn.setAttribute('aria-pressed', String(sel));
        checkBtn.setAttribute('aria-label', `${sel ? '取消勾选' : '勾选'} ${title}`);
        checkBtn.innerHTML = sel ? ICONS.check : '';
      }
    });
    actionBarEl.innerHTML = views.renderActionBar(state);
    bindStaticButtons();
  }

  function renderAll() {
    topEnvEl.innerHTML = views.renderTopEnv(state);
    dirStripEl.innerHTML = views.renderDirStrip(state);
    bannersSlot.innerHTML = views.renderBanners(state);
    offlineBannerSlot.innerHTML = views.renderOfflineBanner(state);
    toolbarSlot.innerHTML = views.renderToolbar(state);
    cardsSlot.innerHTML = views.renderCardsSlot(state);
    actionBarEl.innerHTML = views.renderActionBar(state);

    bindStaticButtons();
    bindBannerButtons();
    bindToolbar();
    bindEmptyButtons();
  }

  function handleCardAction(act, id) {
    if (state.executing) return;
    const item = state.items.find((i) => i.workshopId === id);
    if (!item) return;
    if (act === 'toggle') {
      if (state.selectedIds.has(id)) state.selectedIds.delete(id);
      else state.selectedIds.add(id);
      updateSelectionVisuals();
    } else if (act === 'previewCover') {
      modals.openCoverPreview(item);
    } else if (act === 'inspect') {
      modals.openInspect(item);
    } else if (act === 'install') {
      const includeBase = state.validGameDir && state.baseState !== 'Installed' && Boolean(state.bundledBaseVersion) && state.baseChecked;
      modals.openSync({ includeBase, workshopIds: [id], baseVersion: state.bundledBaseVersion });
    } else if (act === 'uninstall') {
      modals.openUninstall([id]);
    } else if (act === 'openDir') {
      rpc.openPath('workshopItem', id).catch((err) => showToast(err.message));
    } else if (act === 'openSteam') {
      rpc.openPath('workshopItemPage', id).catch((err) => showToast(err.message));
    }
  }

  function handleMetaUpdated(evt) {
    if (!evt || Number(evt.generation) !== state.scanGeneration) return;
    const prevOffline = state.offline;
    state.offline = Boolean(evt.offline);
    state.offlineError = evt.errorMessage || '';
    offlineBannerSlot.innerHTML = views.renderOfflineBanner(state);
    topEnvEl.innerHTML = views.renderTopEnv(state);
    bindRescanBtn();

    const entries = evt.entries && typeof evt.entries === 'object' ? evt.entries : {};
    const touched = new Map();
    state.items.forEach((item) => {
      const meta = entries[item.workshopId];
      if (!meta) {
        if (prevOffline !== state.offline && !item.hasCover) touched.set(item.workshopId, true);
        return;
      }
      const prevHasCover = Boolean(item.hasCover);
      const prevToken = item.coverVersionToken || null;
      const trimmedTitle = typeof meta.title === 'string' ? meta.title.trim() : '';
      if (trimmedTitle) item.title = trimmedTitle;
      if (typeof meta.hasCover === 'boolean') item.hasCover = meta.hasCover;
      if (Object.prototype.hasOwnProperty.call(meta, 'coverVersionToken')) item.coverVersionToken = meta.coverVersionToken || null;
      if (Array.isArray(meta.tags)) item.tags = meta.tags;
      const coverChanged = prevHasCover !== Boolean(item.hasCover)
        || prevToken !== (item.coverVersionToken || null)
        || prevOffline !== state.offline;
      touched.set(item.workshopId, coverChanged);
    });

    touched.forEach((coverChanged, id) => {
      const cardEl = cardsSlot.querySelector(`[data-card-id="${CSS.escape(id)}"]`);
      const item = state.items.find((i) => i.workshopId === id);
      if (cardEl && item) views.patchCardMeta(cardEl, item, state.offline, coverChanged);
    });
  }

  cardsSlot.addEventListener('click', (e) => {
    const btn = e.target.closest('[data-act]');
    if (!btn) return;
    handleCardAction(btn.dataset.act, btn.dataset.id);
  });

  cardsSlot.addEventListener('error', (e) => {
    const img = e.target;
    if (!img || img.tagName !== 'IMG' || !img.classList.contains('cover-img')) return;
    const mediaSlot = img.closest('.card-cover-media');
    if (!mediaSlot) return;
    const offline = img.dataset.offline === '1';
    mediaSlot.innerHTML = coverPlaceholderSvg(img.dataset.wid, img.dataset.title, offline)
      + (offline ? '<span class="cover-offline-tag">离线 · 仅本地信息</span>' : '');
  }, true);

  document.getElementById('douyinBtn').addEventListener('click', () => {
    if (state.executing) return;
    rpc.openPath('douyin').catch((err) => showToast(err.message));
  });

  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && modals.isOpen() && !modals.isLocked()) {
      modals.close();
    }
  });

  rpc.onProgress(modals.handleProgress);
  rpc.onMetaUpdated(handleMetaUpdated);

  boot();
})();
