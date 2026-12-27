(function () {
  const { ICONS, esc, safeTone, fmtSize, compareSemver } = window.SLUI;

  function countSuiteWorkshopMatches(catalog, scan) {
    const ws = (scan && scan.workshopOfficialMods) || {};
    let count = 0;
    for (const item of catalog.items) {
      if (item.format === 'official' && item.officialId && ws[item.officialId]) {
        count++;
      }
    }
    return count;
  }

  function renderHome(state) {
    if (state.initLoading) {
      return `
        <div class="loading-wrap">
          <div class="spinner" aria-hidden="true"></div>
          <div>正在读取安装清单并探测游戏目录…</div>
        </div>`;
    }

    if (state.initError) {
      return `
        <div class="page-head">
          <h1>初始化失败</h1>
          <p>无法加载安装器数据，请确认程序完整或重新启动。</p>
        </div>
        <div class="banner banner-danger">
          ${ICONS.alert}
          <div class="banner-body">
            <div class="banner-title">引擎初始化异常</div>
            <div>${esc(state.initError)}</div>
          </div>
          <button type="button" class="btn btn-sm" id="btnRetryInit">${ICONS.refresh} 重试</button>
        </div>`;
    }

    const { catalog, scan } = state;
    const modCount = Object.keys(scan.installedMods || {}).length;
    const hasBase = scan.baseState !== 'NotInstalled';
    const instTotal = modCount + (hasBase ? 1 : 0);
    const wsSuiteCount = countSuiteWorkshopMatches(catalog, scan);
    const missingParts = Array.isArray(scan.baseMissingParts) ? scan.baseMissingParts : [];
    const warnings = Array.isArray(scan.scanWarnings) ? scan.scanWarnings : [];

    let alerts = '';
    if (scan.gameRunning) {
      alerts += `
        <div class="banner banner-danger">
          ${ICONS.alert}
          <div class="banner-body">
            <div class="banner-title">检测到游戏正在运行（SurvivalLog.exe）</div>
            <div>运行期间插件文件被占用无法替换。请先完全退出游戏，再点击右侧重新检测。</div>
          </div>
          <button type="button" class="btn btn-sm" id="btnRescanProc">${ICONS.refresh} 重新检测</button>
        </div>`;
    } else if (!scan.validGameDir) {
      alerts += `
        <div class="banner banner-warn">
          ${ICONS.alert}
          <div class="banner-body">
            <div class="banner-title">该目录未找到 SurvivalLog.exe</div>
            <div>正确目录通常是 Steam 库里的 <code>steamapps\\common\\Survival Log</code>。请手动输入或点击「浏览目录」。</div>
          </div>
        </div>`;
    }

    if (scan.validGameDir && scan.baseState === 'Broken') {
      const partText = missingParts.length > 0 ? missingParts.map(esc).join('、') : '核心运行文件';
      alerts += `
        <div class="banner banner-danger">
          ${ICONS.alert}
          <div class="banner-body">
            <div class="banner-title">检测到 BepInEx 框架基座残缺（建议修复或清理）</div>
            <div>缺失关键文件/目录：<code>${partText}</code>。继续安装时勾选「BepInEx 框架基座」即可自动修复，也可进入卸载页清理残件。</div>
          </div>
        </div>`;
    }

    if (scan.validGameDir && !scan.gameRunning && (instTotal > 0 || wsSuiteCount > 0)) {
      alerts += `
        <div class="banner banner-info">
          ${ICONS.info}
          <div class="banner-body">
            <div class="banner-title">纯本地目录扫描完成（不联网）</div>
            <div>
              检测到本地已安装 <strong>${instTotal} 项</strong>本套件内容${wsSuiteCount > 0 ? `，且 Steam 创意工坊已订阅 <strong>${wsSuiteCount} 个</strong>同源官方格式 MOD` : ''}。
              确认页会列出所有重复或冲突项，全部交由你自主选择处理方式。
            </div>
          </div>
        </div>`;
    }

    if (warnings.length > 0) {
      alerts += `
        <div class="banner banner-warn">
          ${ICONS.alert}
          <div class="banner-body">
            <div class="banner-title">目录扫描附带 ${warnings.length} 条提示</div>
            <div>${warnings.map(esc).join('；')}</div>
          </div>
        </div>`;
    }

    let baseDot = 'info';
    let baseVal = '未安装';
    if (scan.baseState === 'Broken') {
      baseDot = 'err';
      baseVal = `基座残缺（缺失 ${missingParts.length} 项）`;
    } else if (scan.baseState === 'Installed') {
      if (String(scan.baseVersion).toLowerCase() === 'legacy') {
        baseDot = 'warn';
        baseVal = '本地旧版基座';
      } else {
        baseDot = 'ok';
        baseVal = `已安装 v${esc(scan.baseVersion)}`;
      }
    }

    return `
      <div class="page-head">
        <h1>定位游戏目录与环境体检</h1>
        <p>安装器已自动查找 Steam 正版《生存日志》目录，并仅通过本地文件核对现状。</p>
      </div>

      ${alerts}

      <div class="panel-box">
        <div class="panel-box-title">
          <span>游戏根目录（包含 SurvivalLog.exe 的文件夹）</span>
          <button type="button" class="btn btn-ghost btn-sm" id="btnRescan">${ICONS.refresh} 重新检测</button>
        </div>
        <div class="path-row">
          <input class="path-input" id="gameDirInput" type="text" value="${esc(state.gameDirInput)}" placeholder="例如：E:\\SteamLibrary\\steamapps\\common\\Survival Log" aria-label="游戏安装目录" />
          <button type="button" class="btn" id="btnBrowse">${ICONS.folder} 浏览目录</button>
        </div>

        <div class="check-grid">
          <div class="check-item">
            <div class="check-dot ${scan.validGameDir ? 'ok' : 'err'}">${scan.validGameDir ? ICONS.check : ICONS.alert}</div>
            <div>
              <div class="check-lbl">游戏本体校验</div>
              <div class="check-val">${scan.validGameDir ? '已找到 SurvivalLog.exe' : '目录无效'}</div>
            </div>
          </div>
          <div class="check-item">
            <div class="check-dot ${scan.gameRunning ? 'err' : 'ok'}">${scan.gameRunning ? ICONS.alert : ICONS.check}</div>
            <div>
              <div class="check-lbl">进程占用检查</div>
              <div class="check-val">${scan.gameRunning ? '游戏运行中（需先退出）' : '未运行，可安全写入'}</div>
            </div>
          </div>
          <div class="check-item">
            <div class="check-dot ${baseDot}">${scan.baseState === 'Broken' ? ICONS.alert : scan.baseState === 'Installed' ? ICONS.check : ICONS.info}</div>
            <div>
              <div class="check-lbl">BepInEx 框架基座</div>
              <div class="check-val">${baseVal}</div>
            </div>
          </div>
          <div class="check-item">
            <div class="check-dot ${modCount || wsSuiteCount ? 'info' : 'ok'}">${modCount || wsSuiteCount ? ICONS.info : ICONS.check}</div>
            <div>
              <div class="check-lbl">本地 MOD 现状</div>
              <div class="check-val">${modCount ? `已装 ${modCount} 项` : '无本套件 MOD'}${wsSuiteCount ? ` · 工坊 ${wsSuiteCount} 项` : ''}</div>
            </div>
          </div>
        </div>
      </div>

      <div class="maint-card">
        <div class="maint-card-info">
          <h3>已经装过，想单独卸载或一键恢复纯净游戏？</h3>
          <p>支持按项勾选卸载，或彻底清空基座与全部本套件 MOD；绝不删除游戏存档、个人配置和第三方插件。</p>
        </div>
        <button type="button" class="btn" id="btnGoUninstall" ${scan.validGameDir ? '' : 'disabled'}>${ICONS.trash} 管理 / 卸载已装 MOD</button>
      </div>`;
  }

  function renderMode(state) {
    const { catalog } = state;
    const items = catalog.items;
    const presetOf = (id) => (catalog.presets || []).find((p) => p.id === id) || {};
    const recPreset = presetOf('recommended');
    const fullPreset = presetOf('full');
    const recCount = items.filter((m) => (m.presets || []).includes('recommended')).length;
    const fullCount = items.filter((m) => (m.presets || []).includes('full')).length;
    const fullOfficial = items.filter((m) => (m.presets || []).includes('full') && m.format === 'official').length;

    return `
      <div class="page-head">
        <h1>选择你的安装方式</h1>
        <p>想省心直接选左侧快捷套餐直达确认页；想按分类精细挑选功能，选最右侧「自定义分页挑选」。</p>
      </div>

      <div class="mode-grid">
        <button type="button" class="mode-card ${state.mode === 'recommended' ? 'selected' : ''}" data-mode="recommended">
          <span class="mode-ribbon">新手首选</span>
          <div class="mode-icon">${ICONS.spark}</div>
          <div class="mode-title">${esc(recPreset.title || '省心推荐')}</div>
          <div class="mode-desc">${esc(recPreset.description || '只装核心前置 + 省心减负优化，闭眼装直接开玩。')}</div>
          <div class="mode-tags">
            <span class="pill pill-accent">跳过逐页选择</span>
            <span class="pill pill-safe">原版平衡</span>
          </div>
          <div class="mode-foot">
            <span>包含 <strong>${recCount} 项</strong></span>
            <span>直达安装确认</span>
          </div>
        </button>

        <button type="button" class="mode-card ${state.mode === 'full' ? 'selected' : ''}" data-mode="full">
          <div class="mode-icon">${ICONS.rocket}</div>
          <div class="mode-title">${esc(fullPreset.title || '全套爽玩')}</div>
          <div class="mode-desc">${esc(fullPreset.description || '一步到位装齐套件主流功能与官方格式扩展。')}</div>
          <div class="mode-tags">
            <span class="pill pill-accent">跳过逐页选择</span>
            <span class="pill pill-official">含 ${fullOfficial} 个官方 MOD</span>
          </div>
          <div class="mode-foot">
            <span>包含 <strong>${fullCount} 项</strong></span>
            <span>直达安装确认</span>
          </div>
        </button>

        <button type="button" class="mode-card ${state.mode === 'custom' ? 'selected' : ''}" data-mode="custom">
          <div class="mode-icon">${ICONS.sliders}</div>
          <div class="mode-title">自定义分页挑选</div>
          <div class="mode-desc">按核心前置、省心减负、提速改规则与玩法扩展分 4 页清晰介绍，支持取消基座、细选动作加速子项或只装官方格式 MOD。</div>
          <div class="mode-tags">
            <span class="pill">4 页清晰分类</span>
            <span class="pill">基座可取消</span>
          </div>
          <div class="mode-foot">
            <span>共 <strong>${items.length} 项可选</strong></span>
            <span>进入分页向导</span>
          </div>
        </button>
      </div>`;
  }

  function buildStatusPills(m, scan) {
    let html = '';
    if (m.format === 'base') {
      if (scan.baseState === 'Broken') {
        html += '<span class="pill pill-danger">基座残缺·建议修复</span>';
      } else if (scan.baseState === 'Installed') {
        const bv = String(scan.baseVersion || '');
        if (bv.toLowerCase() === 'legacy') {
          html += '<span class="pill pill-warn">本地旧版基座</span>';
        } else {
          const cmp = compareSemver(bv, m.version);
          if (cmp === null) html += `<span class="pill pill-safe">本地已装 v${esc(bv)}</span>`;
          else if (cmp > 0) html += `<span class="pill pill-danger">本地新版 v${esc(bv)}</span>`;
          else if (cmp < 0) html += `<span class="pill pill-warn">本地旧版 v${esc(bv)}</span>`;
          else html += `<span class="pill pill-safe">本地已装 v${esc(bv)}</span>`;
        }
      }
      return html;
    }

    const local = (scan.installedMods || {})[m.id];
    if (local) {
      const lv = String(local.version || '');
      if (!lv || lv.toLowerCase() === 'unknown') {
        html += '<span class="pill pill-safe">本地已装（版本未知）</span>';
      } else {
        const cmp = compareSemver(lv, m.version);
        if (cmp === null) html += `<span class="pill pill-safe">本地已装 v${esc(lv)}</span>`;
        else if (cmp > 0) html += `<span class="pill pill-danger">本地新版 v${esc(lv)}</span>`;
        else if (cmp < 0) html += `<span class="pill pill-warn">本地旧版 v${esc(lv)}</span>`;
        else html += `<span class="pill pill-safe">本地已装 v${esc(lv)}</span>`;
      }
      if (local.isDisabled) {
        html += '<span class="pill pill-warn">已停用</span>';
      }
    }

    if (m.format === 'official' && m.officialId) {
      const ws = (scan.workshopOfficialMods || {})[m.officialId];
      if (ws) {
        const wv = ws.version && ws.version !== 'unknown' ? ` v${esc(ws.version)}` : '';
        html += `<span class="pill pill-workshop">工坊已订阅${wv}</span>`;
      }
    }
    return html;
  }

  function renderSubDrawer(m, state) {
    const subs = Array.isArray(m.subOptions) ? m.subOptions : [];
    if (subs.length === 0) return '';
    const checkedCount = subs.filter((s) => state.qaSubs[s.id]).length;
    let hint = '安装时直写配置';
    if (state.scan.hasQuickActionCfg) {
      hint = state.qaSubModified ? '已修改，安装时写入勾选' : '沿用当前本地配置';
    }
    return `
      <div class="sub-drawer">
        <div class="sub-drawer-head">
          <span>加速分类细选（已选 ${checkedCount}/${subs.length} 项 · ${esc(hint)}）</span>
          <button type="button" class="btn btn-ghost btn-sm sub-drawer-btn" data-qa-toggle="1">${state.qaExpanded ? '收起' : '展开'}</button>
        </div>
        ${state.qaExpanded ? `<div class="sub-list">
          ${subs.map((s) => `
            <label class="sub-item">
              <input type="checkbox" data-qa-sub="${esc(s.id)}" ${state.qaSubs[s.id] ? 'checked' : ''} />
              <div>${esc(s.label)} <span>(${esc(s.detail)})</span></div>
            </label>`).join('')}
        </div>` : ''}
      </div>`;
  }

  function renderModGridInner(state) {
    const { catalog, scan } = state;
    const categories = catalog.categories || [];
    const cat = categories[state.catIndex] || categories[0];
    if (!cat) return '';

    const q = state.searchQuery.trim().toLowerCase();
    const catItems = catalog.items.filter((m) => m.category === cat.id);
    const list = catItems.filter((m) => !q || String(m.name || '').toLowerCase().includes(q) || String(m.desc || '').toLowerCase().includes(q));

    const cardsHtml = list.map((m) => {
      const checked = state.selected.has(m.id);
      const isOfficial = m.format === 'official';
      const hasRisk = m.riskLevel === 'high' || m.riskLevel === 'med';
      const badges = (m.badges || []).map((b) => `<span class="pill pill-${safeTone(b.tone)}">${esc(b.text)}</span>`).join('');
      const statusPills = buildStatusPills(m, scan);
      const brokenParts = m.format === 'base' && scan.baseState === 'Broken' && (scan.baseMissingParts || []).length > 0
        ? `<div class="risk-note high">${ICONS.alert}<div><strong>基座缺失项：</strong><code>${scan.baseMissingParts.map(esc).join('、')}</code></div></div>`
        : '';
      const riskBox = hasRisk && m.riskText ? `
        <div class="risk-note ${m.riskLevel === 'high' ? 'high' : 'med'}">
          ${ICONS.alert}
          <div><strong>${esc(m.riskTitle || '风险提示')}：</strong>${esc(m.riskText)}</div>
        </div>` : '';
      const qaDrawer = checked && m.subOptions && m.subOptions.length > 0 ? renderSubDrawer(m, state) : '';

      return `
        <div class="mod-card ${checked ? 'checked' : ''} ${isOfficial ? 'official-card' : ''} ${m.riskLevel === 'high' ? 'risk-card' : ''}">
          ${isOfficial ? `<div class="corner-badge">${ICONS.official} 官方格式 · 免基座</div>` : ''}
          <label class="mod-head">
            <input class="mod-cb" type="checkbox" data-mod="${esc(m.id)}" ${checked ? 'checked' : ''} />
            <div class="mod-title-wrap">
              <div class="mod-name-row">
                <span class="mod-name">${esc(m.name)}</span>
                <span class="mod-ver">v${esc(m.version)} · ${esc(fmtSize(m.sizeKB))}</span>
              </div>
            </div>
          </label>
          <div class="badge-row">${badges}${statusPills}</div>
          <div class="mod-desc">${esc(m.desc)}</div>
          ${brokenParts}
          ${riskBox}
          ${qaDrawer}
        </div>`;
    }).join('');

    return cardsHtml || '<div class="panel-box" style="grid-column:1/-1;text-align:center;color:var(--text-muted)">本页没有匹配的 MOD</div>';
  }

  function renderCustom(state) {
    const { catalog, scan } = state;
    const categories = catalog.categories || [];
    const cat = categories[state.catIndex] || categories[0];
    if (!cat) return '';

    const hasBaseSelected = state.selected.has('base');
    const selectedBep = catalog.items.filter((m) => m.format === 'bepinex' && state.selected.has(m.id)).length;
    const baseMissingWarn = !hasBaseSelected && selectedBep > 0 && scan.baseState !== 'Installed';

    const tabSubs = {
      core: '前置默认勾·可取消',
      qol: '高推荐·原版平衡',
      balance: '按需·影响平衡',
      content: '含官方格式角标'
    };

    const tabsHtml = categories.map((c, idx) => {
      const catItems = catalog.items.filter((m) => m.category === c.id);
      const cnt = catItems.filter((m) => state.selected.has(m.id)).length;
      return `
        <button type="button" class="cat-tab ${idx === state.catIndex ? 'active' : ''}" data-cat="${idx}">
          <div class="cat-tab-top">
            <span class="cat-tab-title">${esc(c.title)}</span>
            <span class="cat-tab-count">${cnt}/${catItems.length}</span>
          </div>
          <div class="cat-tab-sub">${esc(tabSubs[c.id] || c.shortTitle || '')}</div>
        </button>`;
    }).join('');

    const q = state.searchQuery.trim().toLowerCase();
    const catItems = catalog.items.filter((m) => m.category === cat.id);
    const showSearch = catItems.length > 3 || q.length > 0;
    return `
      <div class="cat-tabs">${tabsHtml}</div>
      ${baseMissingWarn ? `
        <div class="banner banner-warn">
          ${ICONS.alert}
          <div class="banner-body">
            <div class="banner-title">你取消了「BepInEx 框架基座」，但已勾选 ${selectedBep} 个 BepInEx 插件</div>
            <div>当前目录${scan.baseState === 'Broken' ? '检测到基座残缺' : '未检测到基座'}。安装器不会强制阻止你，但在开始安装前会弹窗再次确认。</div>
          </div>
        </div>` : ''}
      <div class="page-toolbar">
        <div class="page-tip">${esc(cat.description || '')}</div>
        <div class="toolbar-actions">
          ${showSearch ? `<input class="search-input" id="catSearch" type="text" placeholder="筛选本页 MOD..." value="${esc(state.searchQuery)}" aria-label="筛选本页 MOD" />` : ''}
          <button type="button" class="btn btn-sm" id="btnCatAll">全选本页</button>
          <button type="button" class="btn btn-sm" id="btnCatNone">清空本页</button>
        </div>
      </div>
      <div class="mod-grid ${cat.id === 'core' ? 'single-col' : ''}">
        ${renderModGridInner(state)}
      </div>`;
  }

  window.SLViewsSetup = { renderHome, renderMode, renderCustom, renderModGridInner };
})();
