(function () {
  const { ICONS, esc, fmtSize, joinGamePath } = window.SLUI;

  function renderStepper(state) {
    if (state.screen === 'uninstall' || (state.screen === 'progress' && state.progressMode === 'uninstall')) {
      return '<span class="step-node current"><span class="num">管</span>卸载与恢复纯净</span>';
    }
    const steps = state.mode === 'custom'
      ? [
          { id: 'home', label: '目录' },
          { id: 'mode', label: '方式' },
          { id: 'custom', label: '分页挑选' },
          { id: 'confirm', label: '确认安装' },
          { id: 'done', label: '完成' }
        ]
      : [
          { id: 'home', label: '目录' },
          { id: 'mode', label: '快捷分流' },
          { id: 'confirm', label: '确认安装' },
          { id: 'done', label: '完成' }
        ];
    const curKey = state.screen === 'progress' ? 'confirm' : state.screen;
    const curIdx = steps.findIndex((s) => s.id === curKey);
    return steps.map((s, i) => {
      const cls = i < curIdx ? 'done' : i === curIdx ? 'current' : '';
      const num = i < curIdx ? ICONS.check : String(i + 1);
      return (i > 0 ? '<span class="step-line"></span>' : '') +
        `<span class="step-node ${cls}"><span class="num">${num}</span>${esc(s.label)}</span>`;
    }).join('');
  }

  function formatLocalVer(ver) {
    if (!ver || String(ver).toLowerCase() === 'unknown') return '版本未知';
    return 'v' + String(ver);
  }

  function buildConflictCard(c) {
    const m = c.mod;
    const localLabel = formatLocalVer(c.localVersion);
    const wsVer = c.workshopVersion && c.workshopVersion !== 'unknown' ? ` v${esc(c.workshopVersion)}` : '';
    const wsId = c.workshopItemId ? `<code>${esc(c.workshopItemId)}</code>` : '本地工坊目录';
    const disabledBadge = c.wasDisabled ? '<span class="pill pill-warn">此前已停用</span>' : '';
    const disabledLine = c.wasDisabled
      ? '<span class="risk-disabled">此前在 MOD 管理中心被停用，覆盖安装将同时恢复启用。</span>'
      : '';

    let rowCls = 'kind-upgrade';
    let badges = '';
    let desc = '';
    let buttons = '';

    if (c.kind === 'BaseLegacy') {
      rowCls = 'kind-base';
      badges = '<span class="pill pill-warn">本地旧版基座</span>';
      desc = `检测到本地已存在旧版 BepInEx 基座（未写入版本标记），覆盖后将升级至包内 v${esc(m.version)}；已有配置文件（cfg）会原样保留。`;
      buttons = segBtn(m.id, 'Skip', '跳过保留', c.action, 'active-safe') +
        segBtn(m.id, 'Overwrite', '覆盖升级', c.action, 'active-accent');
    } else if (c.kind === 'BaseBroken') {
      rowCls = 'kind-broken';
      const missing = (c.baseMissingParts || []).length > 0
        ? `<code>${c.baseMissingParts.map(esc).join('、')}</code>`
        : '关键运行文件';
      badges = '<span class="pill pill-danger">基座残缺·建议修复</span>';
      desc = `检测到 BepInEx 基座缺失：${missing}。覆盖安装将补齐缺失文件并升级至 v${esc(m.version)}；已有配置（cfg）保留。`;
      buttons = segBtn(m.id, 'Skip', '跳过保留', c.action, 'active-safe') +
        segBtn(m.id, 'Overwrite', '覆盖修复', c.action, 'active-accent');
    } else if (c.kind === 'DualLocalAndWorkshop') {
      rowCls = c.isDowngrade ? 'kind-downgrade' : 'kind-dual';
      badges = '<span class="pill pill-workshop">本地 + 工坊双副本</span>' +
        '<span class="pill pill-official">官方格式</span>' +
        (c.isDowngrade
          ? `<span class="pill pill-danger">本地版本更新 ${esc(localLabel)} → 包内 v${esc(m.version)}</span>`
          : `<span class="pill pill-warn">本地 ${esc(localLabel)} · 工坊${wsVer || '已订阅'}</span>`);
      desc = `本地 <code>Mods\\</code> 与 Steam 创意工坊（ID: ${wsId}）同时存在该 MOD。<strong>游戏会优先加载本地副本，导致工坊自动更新无法生效。</strong>推荐「移除本地改用工坊」。`;
      if (c.isDowngrade) {
        desc += `<br /><span class="risk-danger">降级提示：本地 ${esc(localLabel)} 高于安装包内 v${esc(m.version)}，若选择「覆盖本地版」将退回旧版本。</span>`;
      }
      buttons = segBtn(m.id, 'RemoveLocalUseWorkshop', '移除本地改用工坊', c.action, 'active-safe') +
        segBtn(m.id, 'Skip', '跳过（保留本地版）', c.action, 'active-info') +
        segBtn(m.id, 'Overwrite', '覆盖本地版', c.action, c.isDowngrade ? 'active-danger' : 'active-accent');
    } else if (c.kind === 'WorkshopOnly') {
      rowCls = 'kind-workshop';
      badges = '<span class="pill pill-workshop">创意工坊已订阅</span><span class="pill pill-official">官方格式</span>';
      desc = `在本地 Steam 工坊目录检测到已订阅同 ID 模组（ID: ${wsId}${wsVer}）。<strong>安装到本地 Mods\\ 后游戏会优先加载本地副本，工坊后续自动更新将不会生效。</strong>`;
      buttons = segBtn(m.id, 'Skip', '跳过（用工坊版）', c.action, 'active-safe') +
        segBtn(m.id, 'Overwrite', '仍装本地版', c.action, 'active-accent');
    } else if (c.kind === 'Downgrade') {
      rowCls = 'kind-downgrade';
      badges = `<span class="pill pill-danger">本地版本更新 ${esc(localLabel)} → 包内 v${esc(m.version)}</span>`;
      desc = '<strong>降级风险：你电脑里的版本比本安装包更新</strong>（可能刚在游戏内更新过），覆盖会退回旧版本；个人配置（cfg）会保留。';
      buttons = segBtn(m.id, 'Skip', '跳过保留新版', c.action, 'active-safe') +
        segBtn(m.id, 'Overwrite', '仍覆盖降级', c.action, 'active-danger');
    } else if (c.kind === 'SameVersion') {
      badges = `<span class="pill pill-warn">版本相同 ${esc(localLabel)}</span>`;
      desc = '本地已装同版本，覆盖将重新修复落盘文件；你已调好的配置（cfg）不会丢失。';
      buttons = segBtn(m.id, 'Skip', '跳过不动', c.action, 'active-safe') +
        segBtn(m.id, 'Overwrite', '覆盖修复', c.action, 'active-accent');
    } else {
      badges = `<span class="pill pill-warn">本地 ${esc(localLabel)} → 新版 v${esc(m.version)}</span>`;
      desc = '覆盖后将升级到安装包内新版；你已调好的配置（cfg）会原样保留。';
      buttons = segBtn(m.id, 'Skip', '跳过不动', c.action, 'active-safe') +
        segBtn(m.id, 'Overwrite', '覆盖升级', c.action, 'active-accent');
    }

    return `
      <div class="conflict-row ${rowCls}">
        <div class="conflict-info">
          <div class="conflict-title">${esc(m.name)} ${badges}${disabledBadge}</div>
          <div class="conflict-risk">${desc}${disabledLine}</div>
        </div>
        <div class="seg-toggle" role="group" aria-label="${esc(m.name)} 冲突处理">${buttons}</div>
      </div>`;
  }

  function segBtn(id, val, label, current, activeCls) {
    const isActive = current === val;
    return `<button type="button" class="seg-btn ${isActive ? activeCls : ''}" data-dec-id="${esc(id)}" data-dec-val="${esc(val)}">${esc(label)}</button>`;
  }

  function renderConfirm(state) {
    if (state.planError) {
      return `
        <div class="page-head"><h1>安装前确认与冲突处理</h1></div>
        <div class="banner banner-danger">
          ${ICONS.alert}
          <div class="banner-body">
            <div class="banner-title">生成安装计划失败</div>
            <div>${esc(state.planError)}</div>
          </div>
          <button type="button" class="btn btn-sm" id="btnRetryPlan">${ICONS.refresh} 重试</button>
        </div>`;
    }

    const plan = state.plan;
    if (!plan) {
      return '<div class="loading-wrap"><div class="spinner" aria-hidden="true"></div><div>正在计算安装计划与冲突检查…</div></div>';
    }

    const fresh = plan.freshInstalls || [];
    const conflicts = plan.conflicts || [];
    const unselected = plan.unselectedInstalled || [];

    const writes = [...fresh, ...conflicts.filter((c) => c.action === 'Overwrite').map((c) => c.mod)];
    const bepCount = writes.filter((m) => m.format === 'base' || m.format === 'bepinex').length;
    const offCount = writes.filter((m) => m.format === 'official').length;

    const conflictsHtml = conflicts.length > 0 ? `
      <div class="section-head">
        <h2>${ICONS.alert} 检测到本地已装或工坊冲突（${conflicts.length} 项 · 请自行决定处理方式）</h2>
        <div class="section-actions">
          <button type="button" class="btn btn-sm" id="btnAllSkip">全部跳过</button>
          <button type="button" class="btn btn-sm" id="btnAllOver">全部覆盖</button>
        </div>
      </div>
      <div class="conflict-list">${conflicts.map(buildConflictCard).join('')}</div>` : '';

    const unselectedHtml = unselected.length > 0 ? `
      <div class="section-head">
        <h2>${ICONS.info} 本地已装但本次未勾选的本套件 MOD（${unselected.length} 项）</h2>
      </div>
      <div class="conflict-list">
        ${unselected.map((u) => {
          const m = u.mod;
          const isRisk = m.riskLevel === 'high' || m.riskLevel === 'med';
          return `
            <div class="conflict-row kind-unselected">
              <div class="conflict-info">
                <div class="conflict-title">
                  ${esc(m.name)}
                  <span class="pill pill-safe">已装 ${esc(formatLocalVer(u.localVersion))}</span>
                  ${u.wasDisabled ? '<span class="pill pill-warn">此前已停用</span>' : ''}
                  ${m.riskLevel === 'high' ? '<span class="pill pill-danger">高卸载风险</span>' : ''}
                  ${m.riskLevel === 'med' ? '<span class="pill pill-warn">卸载注意</span>' : ''}
                </div>
                <div class="conflict-risk">
                  ${isRisk && m.riskText
                    ? `<strong>${esc(m.riskTitle || '卸载提示')}：</strong>${esc(m.riskText)}`
                    : '未勾选时默认保留不动，不替你擅自删除；如确实不需要可切换为「顺带卸载」。'}
                </div>
              </div>
              <div class="seg-toggle" role="group" aria-label="${esc(m.name)} 保留或卸载">
                <button type="button" class="seg-btn ${u.action === 'Keep' ? 'active-safe' : ''}" data-unsel-id="${esc(m.id)}" data-unsel-val="Keep">保留不动</button>
                <button type="button" class="seg-btn ${u.action === 'Uninstall' ? 'active-danger' : ''}" data-unsel-id="${esc(m.id)}" data-unsel-val="Uninstall">顺带卸载</button>
              </div>
            </div>`;
        }).join('')}
      </div>` : '';

    const freshHtml = fresh.length > 0
      ? fresh.map((m) => `<span class="pill ${m.format === 'official' ? 'pill-official' : m.riskLevel === 'high' ? 'pill-danger' : 'pill-accent'}">${esc(m.name)} v${esc(m.version)}${m.format === 'official' ? ' · 官方' : ''}</span>`).join('')
      : '<span class="empty-hint">本次没有全新安装项（全部为覆盖、切换或跳过）。</span>';

    return `
      <div class="page-head">
        <h1>安装前确认与冲突处理</h1>
        <p>写入磁盘前请核对目标目录和每一项变更；所有重复或冲突项均由你明确选择，不会静默覆盖或删除。</p>
      </div>
      <div class="target-summary">
        <div class="target-box">
          <div class="target-box-lbl"><span>BepInEx 插件落盘位置</span><strong>本次写入 ${bepCount} 项</strong></div>
          <div class="target-box-path">${esc(joinGamePath(state.scan.gameDir, 'BepInEx\\plugins\\'))}</div>
        </div>
        <div class="target-box">
          <div class="target-box-lbl"><span>官方格式 MOD 落盘位置</span><strong>本次写入 ${offCount} 项</strong></div>
          <div class="target-box-path">${esc(joinGamePath(state.scan.gameDir, 'Mods\\'))}</div>
        </div>
      </div>
      ${conflictsHtml}
      ${unselectedHtml}
      <div class="section-head"><h2>${ICONS.check} 本次将全新安装（${fresh.length} 项）</h2></div>
      <div class="install-chip-grid">${freshHtml}</div>`;
  }

  function renderProgress(state) {
    const isUninst = state.progressMode === 'uninstall';
    const title = isUninst ? '正在卸载所选 MOD' : '正在部署 MOD 文件';
    const subtitle = isUninst ? '仅移除本套件文件，个人配置与游戏存档原样保留。' : '请勿在安装过程中启动游戏，全程离线写入通常只需几秒钟。';
    const errBanner = state.progressError ? `
      <div class="banner banner-danger">
        ${ICONS.alert}
        <div class="banner-body">
          <div class="banner-title">${isUninst ? '卸载未完成' : '安装未完成'}</div>
          <div>${esc(state.progressError)}</div>
        </div>
      </div>` : '';

    return `
      <div class="page-head"><h1>${title}</h1><p>${subtitle}</p></div>
      ${errBanner}
      <div class="progress-wrap">
        <div class="prog-head">
          <span class="prog-stage" id="progStage">${esc(state.progressStage || '准备执行...')}</span>
          <span class="prog-pct" id="progPct">${Math.round(state.progressPct || 0)}%</span>
        </div>
        <div class="prog-track"><div class="prog-fill ${state.progressError ? 'failed' : ''}" id="progFill" style="width:${Math.round(state.progressPct || 0)}%"></div></div>
        <div class="log-box" id="progLog"></div>
      </div>`;
  }

  function renderDone(state) {
    const r = state.lastResult || { added: 0, overwritten: 0, skipped: 0, uninstalled: 0, wroteBepInEx: false, wroteOfficial: false };
    const cards = [];
    if (r.wroteBepInEx) {
      cards.push(`
        <div class="tip-card">
          <h3>${ICONS.info} BepInEx 插件首启必读</h3>
          <ul>
            <li>首次启动游戏会本地生成适配文件，画面可能停留 <strong>1~2 分钟</strong>，属于正常现象，请耐心等待不要强关。</li>
            <li>进游戏后在主菜单或按 <strong>ESC</strong> 打开「MOD 管理」，即可可视化调参和在线更新。</li>
            <li>若杀软误拦截 <code>winhttp.dll</code>，将游戏目录加入信任区后重跑本安装器即可。</li>
          </ul>
        </div>`);
    }
    if (r.wroteOfficial) {
      cards.push(`
        <div class="tip-card">
          <h3>${ICONS.official} 官方格式 MOD 怎么用</h3>
          <ul>
            <li>带「官方格式 · 免基座」角标的 MOD 已放入游戏 <code>Mods\\</code> 文件夹。</li>
            <li>启动游戏后，在主菜单原生 <strong>「Mod 管理」</strong> 界面里即可随时启用或关闭。</li>
            <li>后续如改为订阅创意工坊版，请在本安装器的「管理/卸载」中移走本地副本，避免覆盖工坊更新。</li>
          </ul>
        </div>`);
    }
    const tipsHtml = cards.length > 0
      ? `<div class="tips-grid ${cards.length === 1 ? 'single' : ''}">${cards.join('')}</div>`
      : `<div class="banner banner-info">${ICONS.info}<div class="banner-body"><div class="banner-title">未写入新插件文件</div><div>本次仅执行了跳过或卸载操作，你可以直接启动游戏或返回首页调整。</div></div></div>`;

    return `
      <div class="done-hero">
        <div class="done-icon">${ICONS.check}</div>
        <div>
          <h1>全部操作已完成</h1>
          <p>所有更改已安全完成，个人配置（cfg）与第三方插件均原样保留。</p>
        </div>
      </div>
      <div class="stats-row">
        <div class="stat-card"><div class="stat-num safe">${r.added}</div><div class="stat-lbl">全新安装</div></div>
        <div class="stat-card"><div class="stat-num accent">${r.overwritten}</div><div class="stat-lbl">覆盖升级 / 修复</div></div>
        <div class="stat-card"><div class="stat-num muted">${r.skipped}</div><div class="stat-lbl">跳过保留</div></div>
        <div class="stat-card"><div class="stat-num danger">${r.uninstalled}</div><div class="stat-lbl">移除 / 卸载</div></div>
      </div>
      ${tipsHtml}`;
  }

  function renderUninstall(state) {
    const { catalog, scan } = state;
    const baseItem = catalog.items.find((m) => m.format === 'base');
    const hasBase = scan.baseState !== 'NotInstalled' && Boolean(baseItem);
    const installedMods = catalog.items.filter((m) => m.format !== 'base' && (scan.installedMods || {})[m.id]);

    const runningBanner = scan.gameRunning ? `
      <div class="banner banner-danger">
        ${ICONS.alert}
        <div class="banner-body">
          <div class="banner-title">检测到游戏正在运行（SurvivalLog.exe）</div>
          <div>请先完全退出游戏再执行卸载，避免文件占用导致卸载失败。</div>
        </div>
        <button type="button" class="btn btn-sm" id="btnUninstRescan">${ICONS.refresh} 重新检测</button>
      </div>` : '';

    if (!hasBase && installedMods.length === 0) {
      return `
        <div class="page-head">
          <h1>管理 / 卸载已装 MOD</h1>
          <p>当前目录未检测到任何本套件已安装的基座或 MOD，游戏处于纯净状态。</p>
        </div>
        ${runningBanner}
        <div class="banner banner-safe">
          ${ICONS.check}
          <div class="banner-body">
            <div class="banner-title">游戏目录很干净</div>
            <div>未发现本套件的 BepInEx 框架基座、插件或本地官方格式 MOD。</div>
          </div>
        </div>`;
    }

    const groups = [];
    if (hasBase) groups.push({ title: '核心框架基座', items: [baseItem], isBase: true });
    const bep = installedMods.filter((m) => m.format === 'bepinex');
    if (bep.length > 0) groups.push({ title: '已装 BepInEx 插件', items: bep });
    const off = installedMods.filter((m) => m.format === 'official');
    if (off.length > 0) groups.push({ title: '已装本地官方格式 MOD（Mods\\）', items: off });

    return `
      <div class="page-head">
        <h1>管理 / 卸载已装 MOD</h1>
        <p>勾选你想移除的项目，或直接点击底部一键恢复纯净游戏。执行前都会弹出风险确认框。</p>
      </div>
      ${runningBanner}
      <div class="banner banner-safe">
        ${ICONS.check}
        <div class="banner-body">
          <div class="banner-title">安全保障：不碰存档、不删配置、不删第三方插件</div>
          <div>卸载仅移除本套件安装的文件，你的存档、<code>BepInEx\\config</code> 已调参数和其他作者的插件均原样保留。</div>
        </div>
      </div>
      ${groups.map((g) => `
        <div class="uninst-group">
          <div class="section-head"><h2>${esc(g.title)}（${g.items.length}）</h2></div>
          ${g.items.map((m) => {
            const chk = state.uninstSelected.has(m.id);
            const info = g.isBase ? null : scan.installedMods[m.id];
            const isBroken = g.isBase && scan.baseState === 'Broken';
            const verText = g.isBase
              ? (isBroken ? '基座残缺' : String(scan.baseVersion).toLowerCase() === 'legacy' ? '旧版基座' : '已装 v' + scan.baseVersion)
              : '已装 ' + formatLocalVer(info && info.version);
            const missingNote = isBroken && (scan.baseMissingParts || []).length > 0
              ? `<div class="uninst-risk high">缺失项：<code>${scan.baseMissingParts.map(esc).join('、')}</code></div>`
              : '';
            const riskNote = m.riskText && (m.riskLevel === 'high' || m.riskLevel === 'med')
              ? `<div class="uninst-risk ${m.riskLevel === 'high' ? 'high' : 'med'}">${esc(m.riskText)}</div>`
              : '';
            return `
              <label class="uninst-row ${chk ? 'checked' : ''}">
                <input class="mod-cb" type="checkbox" data-uninst="${esc(m.id)}" ${chk ? 'checked' : ''} />
                <div class="uninst-info">
                  <div class="mod-name-row">
                    <span class="mod-name">${esc(m.name)}</span>
                    <span class="mod-ver">${esc(verText)}</span>
                    ${isBroken ? '<span class="pill pill-danger">基座残缺·可清理残件</span>' : ''}
                    ${info && info.isDisabled ? '<span class="pill pill-warn">已停用</span>' : ''}
                    ${m.format === 'official' ? '<span class="pill pill-official">官方格式</span>' : ''}
                    ${m.riskLevel === 'high' ? '<span class="pill pill-danger">高卸载风险</span>' : ''}
                    ${m.riskLevel === 'med' ? '<span class="pill pill-warn">卸载前需拆建筑</span>' : ''}
                  </div>
                  ${missingNote}${riskNote}
                </div>
              </label>`;
          }).join('')}
        </div>`).join('')}`;
  }

  function renderActionBar(state) {
    if (state.initLoading || state.initError) {
      return '<div class="action-meta">等待初始化完成…</div><div class="action-btns"></div>';
    }
    const { catalog, scan } = state;
    if (state.screen === 'home') {
      const canNext = scan.validGameDir && !scan.gameRunning;
      return `
        <div class="action-meta">目标目录：<strong>${scan.validGameDir ? (scan.gameRunning ? '等待退出游戏' : '已就绪') : '请选择有效目录'}</strong></div>
        <div class="action-btns">
          <button type="button" class="btn btn-primary" id="btnHomeNext" ${canNext ? '' : 'disabled'}>下一步：选择安装方式 ${ICONS.arrowR}</button>
        </div>`;
    }
    if (state.screen === 'mode') {
      const label = state.mode === 'custom' ? '进入分页挑选（4 页）' : '直达安装确认页';
      const modeName = state.mode === 'recommended' ? '省心推荐' : state.mode === 'full' ? '全套爽玩' : '自定义分页挑选';
      return `
        <div class="action-meta">当前模式：<strong>${esc(modeName)}</strong></div>
        <div class="action-btns">
          <button type="button" class="btn" id="btnModePrev">${ICONS.arrowL} 上一步</button>
          <button type="button" class="btn btn-primary" id="btnModeNext">${esc(label)} ${ICONS.arrowR}</button>
        </div>`;
    }
    if (state.screen === 'custom') {
      const cats = catalog.categories || [];
      const isLast = state.catIndex >= cats.length - 1;
      let bep = 0, off = 0, kb = 0;
      for (const m of catalog.items) {
        if (!state.selected.has(m.id)) continue;
        kb += m.sizeKB || 0;
        if (m.format === 'bepinex') bep++;
        if (m.format === 'official') off++;
      }
      const nextLbl = isLast ? '前往安装确认' : '下一页：' + ((cats[state.catIndex + 1] && cats[state.catIndex + 1].shortTitle) || '');
      return `
        <div class="action-meta">已选 <strong>${state.selected.size} 项</strong>（BepInEx ${bep} · 官方格式 ${off}${state.selected.has('base') ? ' · 含基座' : ' · 无基座'}）· 预计 <strong>${esc(fmtSize(kb))}</strong></div>
        <div class="action-btns">
          <button type="button" class="btn" id="btnCustomPrev">${ICONS.arrowL} ${state.catIndex === 0 ? '返回方式页' : '上一页'}</button>
          <button type="button" class="btn btn-primary" id="btnCustomNext">${esc(nextLbl)} ${ICONS.arrowR}</button>
        </div>`;
    }
    if (state.screen === 'confirm') {
      const p = state.plan;
      if (state.planError || state.planLoading || !p) {
        const meta = state.planError ? '安装计划计算失败，请重试或返回修改。' : '正在更新安装计划…';
        return `
          <div class="action-meta">${meta}</div>
          <div class="action-btns">
            <button type="button" class="btn" id="btnConfirmPrev">${ICONS.arrowL} 返回修改勾选</button>
            <button type="button" class="btn btn-primary" id="btnStartInstall" disabled>开始安装 ${ICONS.arrowR}</button>
          </div>`;
      }
      const conflicts = p.conflicts || [];
      const actionCount = (p.freshInstalls || []).length +
        conflicts.filter((c) => c.action === 'Overwrite' || c.action === 'RemoveLocalUseWorkshop').length +
        (p.unselectedInstalled || []).filter((u) => u.action === 'Uninstall').length;
      const skipCount = conflicts.filter((c) => c.action === 'Skip').length;
      return `
        <div class="action-meta">预计执行：<strong>${actionCount} 项变更</strong> · 跳过 <strong>${skipCount} 项</strong></div>
        <div class="action-btns">
          <button type="button" class="btn" id="btnConfirmPrev">${ICONS.arrowL} 返回修改勾选</button>
          <button type="button" class="btn btn-primary" id="btnStartInstall" ${actionCount === 0 || state.busy ? 'disabled' : ''}>开始安装 ${ICONS.arrowR}</button>
        </div>`;
    }
    if (state.screen === 'progress') {
      if (state.progressError) {
        const backLbl = state.progressMode === 'uninstall' ? '返回卸载页' : '返回确认页';
        return `
          <div class="action-meta">操作失败，请检查上方错误信息后重试。</div>
          <div class="action-btns"><button type="button" class="btn btn-primary" id="btnProgBack">${ICONS.arrowL} ${backLbl}</button></div>`;
      }
      return `<div class="action-meta">正在执行文件操作，请勿关闭窗口…</div><div class="action-btns"><button type="button" class="btn" disabled>${state.progressMode === 'uninstall' ? '卸载中…' : '安装中…'}</button></div>`;
    }
    if (state.screen === 'done') {
      return `
        <div class="action-meta">安装器可随时关闭，后续如需增删或卸载可重新打开。</div>
        <div class="action-btns">
          <button type="button" class="btn" id="btnDoneHome">返回首页</button>
          <button type="button" class="btn btn-primary" id="btnLaunchGame">${ICONS.play} 通过 Steam 启动游戏</button>
        </div>`;
    }
    if (state.screen === 'uninstall') {
      const hasAny = scan.baseState !== 'NotInstalled' || Object.keys(scan.installedMods || {}).length > 0;
      const blocked = scan.gameRunning || state.busy;
      return `
        <div class="action-meta">已勾选待卸载：<strong>${state.uninstSelected.size} 项</strong></div>
        <div class="action-btns">
          <button type="button" class="btn" id="btnUninstBack">${ICONS.arrowL} 返回首页</button>
          <button type="button" class="btn btn-danger" id="btnUninstSel" ${state.uninstSelected.size === 0 || blocked ? 'disabled' : ''}>${ICONS.trash} 卸载所选项</button>
          <button type="button" class="btn btn-danger" id="btnUninstAll" ${hasAny && !blocked ? '' : 'disabled'}>一键恢复纯净游戏</button>
        </div>`;
    }
    return '';
  }

  window.SLViewsReview = {
    renderStepper,
    renderConfirm,
    renderProgress,
    renderDone,
    renderUninstall,
    renderActionBar
  };
})();
