(function () {
  function on(id, ev, fn) {
    const el = document.getElementById(id);
    if (el) el.addEventListener(ev, fn);
  }

  function normalizeDirForCompare(p) {
    return String(p || '').trim().replace(/\//g, '\\').replace(/\\+$/, '').toLowerCase();
  }

  function bindModGridEvents(ctx) {
    const { state, render } = ctx;
    document.querySelectorAll('input[data-mod]').forEach((cb) => {
      cb.addEventListener('change', () => {
        const id = cb.dataset.mod;
        if (cb.checked) state.selected.add(id);
        else state.selected.delete(id);
        delete state.conflictDecisions[id];
        delete state.unselectedDecisions[id];
        render();
      });
    });
    document.querySelectorAll('input[data-qa-sub]').forEach((cb) => {
      cb.addEventListener('change', () => {
        state.qaSubs[cb.dataset.qaSub] = cb.checked;
        state.qaSubModified = true;
        render();
      });
    });
    document.querySelectorAll('[data-qa-toggle]').forEach((btn) => {
      btn.addEventListener('click', () => {
        state.qaExpanded = !state.qaExpanded;
        render();
      });
    });
  }

  function bindScreenEvents(ctx) {
    const { state, render } = ctx;

    async function ensureHomeDirScanned() {
      const inputDir = state.gameDirInput.trim();
      const scannedDir = (state.scan && state.scan.gameDir) || '';
      if (normalizeDirForCompare(inputDir) !== normalizeDirForCompare(scannedDir)) {
        return Boolean(await ctx.rescanDirectory(inputDir));
      }
      return true;
    }

    on('btnRetryInit', 'click', ctx.boot);
    on('btnRescan', 'click', () => ctx.rescanDirectory());
    on('btnRescanProc', 'click', () => ctx.rescanDirectory());
    on('btnUninstRescan', 'click', () => ctx.rescanDirectory());
    on('btnBrowse', 'click', ctx.browseDirectory);
    on('btnGoUninstall', 'click', async () => {
      if (!(await ensureHomeDirScanned())) return;
      if (state.scan && state.scan.validGameDir) {
        state.screen = 'uninstall';
        render();
      }
    });
    on('btnHomeNext', 'click', async () => {
      if (!(await ensureHomeDirScanned())) return;
      if (state.scan && state.scan.validGameDir && !state.scan.gameRunning) {
        state.screen = 'mode';
        render();
      }
    });

    const dirInput = document.getElementById('gameDirInput');
    if (dirInput) {
      dirInput.addEventListener('input', (e) => { state.gameDirInput = e.target.value; });
      dirInput.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') {
          e.preventDefault();
          ctx.rescanDirectory(dirInput.value);
        }
      });
    }

    document.querySelectorAll('.mode-card').forEach((card) => {
      card.addEventListener('click', () => {
        const picked = card.dataset.mode;
        state.mode = picked;
        if (picked !== 'custom') {
          ctx.applyPresetSelection(picked);
        }
        render();
      });
    });
    on('btnModePrev', 'click', () => { state.screen = 'home'; render(); });
    on('btnModeNext', 'click', () => {
      if (state.mode === 'custom') {
        if (state.lastSelectionMode !== 'custom') {
          ctx.applyPresetSelection('custom');
        }
        state.catIndex = 0;
        state.searchQuery = '';
        state.screen = 'custom';
        render();
      } else {
        ctx.applyPresetSelection(state.mode);
        state.plan = null;
        state.screen = 'confirm';
        render();
        ctx.refreshPlan();
      }
    });

    document.querySelectorAll('.cat-tab').forEach((tab) => {
      tab.addEventListener('click', () => {
        state.catIndex = Number(tab.dataset.cat);
        state.searchQuery = '';
        render();
      });
    });
    const searchEl = document.getElementById('catSearch');
    if (searchEl) {
      let isComposing = false;
      const applySearchUpdate = (value) => {
        state.searchQuery = value;
        const grid = document.querySelector('.mod-grid');
        if (grid && window.SLViewsSetup && typeof window.SLViewsSetup.renderModGridInner === 'function') {
          grid.innerHTML = window.SLViewsSetup.renderModGridInner(state);
          bindModGridEvents(ctx);
        } else {
          const pos = searchEl.selectionStart;
          render();
          const again = document.getElementById('catSearch');
          if (again) {
            again.focus();
            again.setSelectionRange(pos, pos);
          }
        }
      };
      searchEl.addEventListener('compositionstart', () => { isComposing = true; });
      searchEl.addEventListener('compositionend', (e) => {
        isComposing = false;
        applySearchUpdate(e.target.value);
      });
      searchEl.addEventListener('input', (e) => {
        if (e.isComposing || isComposing) return;
        applySearchUpdate(e.target.value);
      });
    }
    on('btnCatAll', 'click', () => {
      const cat = state.catalog.categories[state.catIndex];
      state.catalog.items.filter((m) => m.category === cat.id).forEach((m) => state.selected.add(m.id));
      render();
    });
    on('btnCatNone', 'click', () => {
      const cat = state.catalog.categories[state.catIndex];
      state.catalog.items.filter((m) => m.category === cat.id).forEach((m) => state.selected.delete(m.id));
      render();
    });
    bindModGridEvents(ctx);
    on('btnCustomPrev', 'click', () => {
      if (state.catIndex > 0) {
        state.catIndex--;
        state.searchQuery = '';
        render();
      } else {
        state.screen = 'mode';
        render();
      }
    });
    on('btnCustomNext', 'click', () => {
      if (state.catIndex < state.catalog.categories.length - 1) {
        state.catIndex++;
        state.searchQuery = '';
        render();
      } else {
        state.plan = null;
        state.screen = 'confirm';
        render();
        ctx.refreshPlan();
      }
    });

    on('btnRetryPlan', 'click', ctx.refreshPlan);
    document.querySelectorAll('[data-dec-id]').forEach((btn) => {
      btn.addEventListener('click', () => {
        state.conflictDecisions[btn.dataset.decId] = btn.dataset.decVal;
        ctx.refreshPlan();
      });
    });
    document.querySelectorAll('[data-unsel-id]').forEach((btn) => {
      btn.addEventListener('click', () => {
        state.unselectedDecisions[btn.dataset.unselId] = btn.dataset.unselVal;
        ctx.refreshPlan();
      });
    });
    on('btnAllSkip', 'click', () => {
      ((state.plan && state.plan.conflicts) || []).forEach((c) => {
        state.conflictDecisions[c.mod.id] = 'Skip';
      });
      ctx.refreshPlan();
    });
    on('btnAllOver', 'click', () => {
      ((state.plan && state.plan.conflicts) || []).forEach((c) => {
        state.conflictDecisions[c.mod.id] = 'Overwrite';
      });
      ctx.refreshPlan();
    });
    on('btnConfirmPrev', 'click', () => {
      state.screen = state.mode === 'custom' ? 'custom' : 'mode';
      render();
    });
    on('btnStartInstall', 'click', () => {
      if (state.planLoading || state.planError || !state.plan || state.busy) return;
      const risks = state.plan.blockingRisks || [];
      if (risks.length > 0) {
        ctx.openRiskModal(`发现 ${risks.length} 项风险提示，请确认后再安装`, risks, '我已了解风险，开始安装', ctx.executeInstall);
      } else {
        ctx.executeInstall();
      }
    });

    on('btnProgBack', 'click', () => {
      state.progressError = '';
      if (state.progressMode === 'uninstall') {
        state.screen = 'uninstall';
        render();
      } else {
        state.screen = 'confirm';
        ctx.refreshPlan();
      }
    });

    on('btnDoneHome', 'click', () => { state.screen = 'home'; render(); });
    on('btnLaunchGame', 'click', () => {
      const appId = (state.catalog && state.catalog.gameAppId) || '4164790';
      ctx.openExternalUrl('steam://rungameid/' + appId);
    });

    document.querySelectorAll('input[data-uninst]').forEach((cb) => {
      cb.addEventListener('change', () => {
        if (cb.checked) state.uninstSelected.add(cb.dataset.uninst);
        else state.uninstSelected.delete(cb.dataset.uninst);
        render();
      });
    });
    on('btnUninstBack', 'click', () => { state.screen = 'home'; render(); });
    on('btnUninstSel', 'click', () => ctx.requestUninstall([...state.uninstSelected], false));
    on('btnUninstAll', 'click', () => ctx.requestUninstall([], true));
  }

  window.SLEvents = { bindScreenEvents };
})();
