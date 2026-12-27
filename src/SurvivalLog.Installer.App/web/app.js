(function () {
  const { esc } = window.SLUI;
  const rpc = window.SLRpc;
  const { renderHome, renderMode, renderCustom } = window.SLViewsSetup;
  const { renderStepper, renderConfirm, renderProgress, renderDone, renderUninstall, renderActionBar } = window.SLViewsReview;

  const state = {
    initLoading: true,
    initError: '',
    catalog: null,
    scan: null,
    devMode: false,
    gameDirInput: '',
    screen: 'home',
    mode: 'recommended',
    lastSelectionMode: null,
    catIndex: 0,
    searchQuery: '',
    selected: new Set(),
    qaSubs: {},
    qaSubModified: false,
    qaExpanded: true,
    conflictDecisions: {},
    unselectedDecisions: {},
    plan: null,
    planLoading: false,
    planError: '',
    planRequestSeq: 0,
    uninstSelected: new Set(),
    busy: false,
    progressMode: 'install',
    progressStage: '',
    progressPct: 0,
    progressError: '',
    progressLogs: [],
    lastResult: null,
    modalAction: null
  };

  let toastTimer = null;

  function showToast(msg) {
    const el = document.getElementById('toast');
    el.textContent = msg;
    el.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.remove('show'), 2800);
  }

  function syncQaSubsFromScan() {
    state.qaSubModified = false;
    state.qaSubs = {};
    if (!state.catalog || !state.scan) return;
    const qaItem = state.catalog.items.find((m) => m.id === 'QuickAction');
    const subs = (qaItem && qaItem.subOptions) || [];
    const scanned = state.scan.quickActionSubStates || {};
    for (const sub of subs) {
      const hasScanned = state.scan.hasQuickActionCfg && Object.prototype.hasOwnProperty.call(scanned, sub.id);
      state.qaSubs[sub.id] = hasScanned ? Boolean(scanned[sub.id]) : Boolean(sub.defaultEnabled);
    }
  }

  function applyScan(scan) {
    state.scan = scan;
    state.gameDirInput = scan.gameDir || '';
    state.conflictDecisions = {};
    state.unselectedDecisions = {};
    state.plan = null;
    state.planLoading = false;
    state.planError = '';
    state.planRequestSeq++;
    state.uninstSelected.clear();
    syncQaSubsFromScan();
  }

  function applyPresetSelection(mode) {
    state.selected = new Set();
    for (const item of state.catalog.items) {
      if (mode === 'custom') {
        if (item.defaultChecked) state.selected.add(item.id);
      } else if ((item.presets || []).includes(mode)) {
        state.selected.add(item.id);
      }
    }
    state.conflictDecisions = {};
    state.unselectedDecisions = {};
    state.lastSelectionMode = mode;
    syncQaSubsFromScan();
  }

  function buildPlanPayload() {
    return {
      selectedIds: [...state.selected],
      conflictDecisions: { ...state.conflictDecisions },
      unselectedDecisions: { ...state.unselectedDecisions }
    };
  }

  async function refreshPlan() {
    const seq = ++state.planRequestSeq;
    state.planLoading = true;
    state.planError = '';
    if (state.screen === 'confirm') render();
    try {
      const res = await rpc.buildPlan(buildPlanPayload());
      if (seq !== state.planRequestSeq) return;
      state.plan = res.plan;
      state.planLoading = false;
      if (state.screen === 'confirm') render();
    } catch (err) {
      if (seq !== state.planRequestSeq) return;
      state.plan = null;
      state.planLoading = false;
      state.planError = err.message || '计算安装计划失败。';
      if (state.screen === 'confirm') render();
    }
  }

  async function boot() {
    state.initLoading = true;
    state.initError = '';
    render();
    try {
      const res = await rpc.init();
      state.catalog = res.catalog;
      state.devMode = Boolean(res.devMode);
      applyScan(res.scan);
      applyPresetSelection('recommended');
      document.getElementById('suiteVerChip').textContent = 'v' + state.catalog.suiteVersion;
      document.getElementById('devModeChip').hidden = !state.devMode;
      state.initLoading = false;
    } catch (err) {
      state.initLoading = false;
      state.initError = err.message || '初始化失败。';
    }
    render();
    setTimeout(() => {
      rpc.uiReady().catch(() => {});
    }, 0);
  }

  async function rescanDirectory(rawDir) {
    if (state.busy) return false;
    const target = typeof rawDir === 'string' ? rawDir.trim() : state.gameDirInput.trim();
    let ok = false;
    try {
      const res = await rpc.scanDir(target);
      applyScan(res.scan);
      showToast(res.scan.validGameDir ? (res.scan.gameRunning ? '检测到游戏仍在运行' : '目录检测完成') : '未在该目录找到 SurvivalLog.exe');
      ok = true;
    } catch (err) {
      showToast('扫描失败：' + err.message);
    }
    render();
    return ok;
  }

  async function browseDirectory() {
    if (state.busy) return;
    try {
      const res = await rpc.browseDir(state.gameDirInput.trim());
      if (!res.cancelled && res.scan) {
        applyScan(res.scan);
        showToast('已更新目标目录');
        render();
      }
    } catch (err) {
      showToast('打开目录选择框失败：' + err.message);
    }
  }

  function appendProgressLog(level, message, persist) {
    if (persist) {
      state.progressLogs.push({ level, message });
    }
    const box = document.getElementById('progLog');
    if (!box) return;
    const clsMap = { ok: 'log-ok', warn: 'log-warn', error: 'log-error', info: 'log-info' };
    const div = document.createElement('div');
    div.className = clsMap[level] || 'log-info';
    div.textContent = message;
    box.appendChild(div);
    box.scrollTop = box.scrollHeight;
  }

  function hydrateProgressLogs() {
    const box = document.getElementById('progLog');
    if (!box) return;
    box.textContent = '';
    for (const entry of state.progressLogs) {
      appendProgressLog(entry.level, entry.message, false);
    }
  }

  function handleProgressEvent(evt) {
    if (state.screen !== 'progress') return;
    const pct = Math.max(0, Math.min(100, Math.round(Number(evt.percent) || 0)));
    state.progressPct = pct;
    state.progressStage = evt.stage || state.progressStage;
    const fill = document.getElementById('progFill');
    const pctEl = document.getElementById('progPct');
    const stageEl = document.getElementById('progStage');
    if (fill) fill.style.width = pct + '%';
    if (pctEl) pctEl.textContent = pct + '%';
    if (stageEl) stageEl.textContent = state.progressStage;
    if (evt.message) {
      appendProgressLog(evt.logLevel, `[${evt.stage || '进度'}] ${evt.message}`, true);
    }
  }

  function openRiskModal(title, risks, confirmText, onConfirm) {
    document.getElementById('modalTitle').textContent = title;
    document.getElementById('modalConfirm').textContent = confirmText || '我已了解风险，继续执行';
    document.getElementById('modalBody').innerHTML = risks.map((r) => `
      <div class="modal-risk-item ${r.level === 'warn' ? 'warn-lvl' : ''}">
        <strong>${esc(r.title)}</strong>
        <p>${esc(r.body)}</p>
      </div>`).join('');
    state.modalAction = onConfirm;
    document.getElementById('riskModal').classList.add('open');
    document.getElementById('modalConfirm').focus();
  }

  function closeRiskModal() {
    document.getElementById('riskModal').classList.remove('open');
    state.modalAction = null;
  }

  async function executeInstall() {
    if (state.busy) return;
    state.busy = true;
    state.progressMode = 'install';
    state.progressStage = '正在校验环境与准备写入…';
    state.progressPct = 0;
    state.progressError = '';
    state.progressLogs = [];
    state.screen = 'progress';
    render();
    try {
      const payload = {
        ...buildPlanPayload(),
        qaSubs: { ...state.qaSubs },
        qaSubModified: Boolean(state.qaSubModified)
      };
      const res = await rpc.runInstall(payload);
      state.busy = false;
      if (res.summary && res.summary.success) {
        if (res.scan) applyScan(res.scan);
        state.lastResult = res.summary;
        state.screen = 'done';
      } else {
        if (res.scan) {
          state.scan = res.scan;
          state.plan = null;
        }
        state.progressError = (res.summary && res.summary.errorMessage) || '安装失败，请查看日志。';
      }
    } catch (err) {
      state.busy = false;
      state.progressError = err.message || '安装过程中发生异常。';
    }
    render();
  }

  async function requestUninstall(itemIds, purgeAll) {
    if (state.busy) return;
    try {
      const res = await rpc.previewUninstall(itemIds, purgeAll);
      const risks = Array.isArray(res.risks) && res.risks.length > 0
        ? res.risks
        : [{
            level: 'warn',
            title: purgeAll ? '确认一键恢复纯净游戏' : '确认卸载所选项目',
            body: '将移除所选本套件文件；你的游戏存档、个人配置（cfg）与第三方插件会原样保留。'
          }];
      openRiskModal(
        purgeAll ? '确认一键恢复纯净游戏？' : '请确认卸载操作与风险',
        risks,
        '确认卸载',
        () => executeUninstall(itemIds, purgeAll)
      );
    } catch (err) {
      showToast('预览卸载风险失败：' + err.message);
    }
  }

  async function executeUninstall(itemIds, purgeAll) {
    if (state.busy) return;
    state.busy = true;
    state.progressMode = 'uninstall';
    state.progressStage = '正在校验环境与准备卸载…';
    state.progressPct = 0;
    state.progressError = '';
    state.progressLogs = [];
    state.screen = 'progress';
    render();
    try {
      const res = await rpc.runUninstall(itemIds, purgeAll);
      state.busy = false;
      if (res.summary && res.summary.success) {
        if (res.scan) applyScan(res.scan);
        state.screen = 'uninstall';
        showToast(`已完成卸载（共移除 ${res.summary.uninstalled} 项），存档与配置已保留`);
      } else {
        if (res.scan) {
          state.scan = res.scan;
          state.plan = null;
        }
        state.progressError = (res.summary && res.summary.errorMessage) || '卸载失败，请查看日志。';
      }
    } catch (err) {
      state.busy = false;
      state.progressError = err.message || '卸载过程中发生异常。';
    }
    render();
  }

  async function openExternalUrl(url) {
    if (!url) return;
    try {
      await rpc.openUrl(url);
    } catch (err) {
      showToast('打开链接失败：' + err.message);
    }
  }

  const { bindScreenEvents } = window.SLEvents;
  const ctx = {
    state,
    render,
    boot,
    rescanDirectory,
    browseDirectory,
    applyPresetSelection,
    refreshPlan,
    openRiskModal,
    executeInstall,
    requestUninstall,
    openExternalUrl
  };

  function render() {
    document.getElementById('stepper').innerHTML = renderStepper(state);
    const root = document.getElementById('screenRoot');
    if (state.screen === 'home') root.innerHTML = renderHome(state);
    else if (state.screen === 'mode') root.innerHTML = renderMode(state);
    else if (state.screen === 'custom') root.innerHTML = renderCustom(state);
    else if (state.screen === 'confirm') root.innerHTML = renderConfirm(state);
    else if (state.screen === 'progress') {
      root.innerHTML = renderProgress(state);
      hydrateProgressLogs();
    }
    else if (state.screen === 'done') root.innerHTML = renderDone(state);
    else if (state.screen === 'uninstall') root.innerHTML = renderUninstall(state);
    document.getElementById('actionBar').innerHTML = renderActionBar(state);
    bindScreenEvents(ctx);
  }

  rpc.onProgress(handleProgressEvent);

  document.getElementById('douyinLink').addEventListener('click', (e) => {
    e.preventDefault();
    openExternalUrl(state.catalog && state.catalog.douyinUrl);
  });
  document.getElementById('modalCancel').addEventListener('click', closeRiskModal);
  document.getElementById('modalConfirm').addEventListener('click', () => {
    const fn = state.modalAction;
    closeRiskModal();
    if (fn) fn();
  });
  document.getElementById('riskModal').addEventListener('click', (e) => {
    if (e.target.id === 'riskModal') closeRiskModal();
  });
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') closeRiskModal();
  });

  boot();
})();
