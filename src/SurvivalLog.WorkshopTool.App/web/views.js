(function () {
  'use strict';

  const { esc, ICONS, coverPlaceholderSvg } = window.WSIcons;

  const UNSUPPORTED_LABELS = {
    UnsupportedArchiveFormat: '不支持的压缩格式',
    MultipleArchives: '含多个压缩包',
    CorruptOrEncryptedArchive: '压缩包损坏或加密',
    UnsafePath: '含不安全路径',
    NestedOfficialManifest: '含嵌套官方清单',
    OnlyBaseOrEmpty: '仅含基座或为空',
    UnrecognizedStructure: '未识别的目录结构'
  };

  function formatBytes(bytes) {
    const n = Number(bytes) || 0;
    if (n <= 0) return '—';
    if (n < 1024) return n + ' B';
    return n < 1024 * 1024 ? Math.round(n / 1024) + ' KB' : (n / (1024 * 1024)).toFixed(1) + ' MB';
  }

  function formatTime(value) {
    if (!value) return '';
    const d = typeof value === 'number' ? new Date(value * 1000) : new Date(value);
    if (!Number.isFinite(d.getTime()) || d.getUTCFullYear() < 2000) return '';
    const pad = (x) => String(x).padStart(2, '0');
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}`;
  }

  const RISKY_FILE_EXT_RE = /\.(bat|cmd|ps1|psm1|exe|vbs|vbe|js|jse|wsf|wsh|hta|msi|msp|com|scr|pif|reg|lnk|sh)$/i;
  const OFFICIAL_ROOT_ASSET_RE = /^(mod\.json|(data|models|icons|textures|audio|sounds|localization|locales|meshes|prefabs)\/)/i;
  const canSelectForSync = (item) => item.status === 'NotInstalled' || item.status === 'UpdateAvailable';
  const isHybridItem = (item) => Boolean(item && item.status !== 'Official' && (item.hasCompanionOfficialMod || item.hasOfficialManifest));
  const isPureBepInExItem = (item) => Boolean(item && !isHybridItem(item) && (item.kind === 'BepInExZip' || item.kind === 'BepInExDirectory' || item.kind === 'LooseDll'));
  const isRiskyScriptOrExecutable = (relPath) => RISKY_FILE_EXT_RE.test(String(relPath || '').trim());
  const isNativeOfficialRootAsset = (item, relPath) => Boolean(item && item.hasOfficialManifest && item.status !== 'Official' && OFFICIAL_ROOT_ASSET_RE.test(String(relPath || '').replace(/\\/g, '/').trim()));
  const getBlockedRiskFiles = (item) => (Array.isArray(item && item.ignoredFiles) ? item.ignoredFiles : []).filter(isRiskyScriptOrExecutable);
  const getRiskyPlannedFiles = (item) => (Array.isArray(item && item.files) ? item.files : []).filter((f) => isRiskyScriptOrExecutable(f && (f.targetRelPath || f.sourceEntryName)));
  const getDisplayTitle = (item) => item.title || item.fallbackTitle || item.workshopId || '未命名条目';

  function getCoverUrl(item) {
    if (!item || !item.hasCover || !item.workshopId) return '';
    return `https://app.local/cover/${encodeURIComponent(item.workshopId)}?v=${encodeURIComponent(item.coverVersionToken || '')}`;
  }

  function getKindLabel(item) {
    const hasStrip = Array.isArray(item.strippedBaseFiles) && item.strippedBaseFiles.length > 0;
    switch (item.kind) {
      case 'OfficialNative': return '官方格式（含 mod.json）';
      case 'BepInExZip': return hasStrip ? 'ZIP（含多余基座 · 已剥离）' : '标准 ZIP';
      case 'BepInExDirectory': return hasStrip ? '直解目录（已剥离基座）' : '直解目录';
      case 'LooseDll': return '散装 DLL';
      case 'Orphaned': return 'Steam 已取消订阅';
      case 'Unsupported': return UNSUPPORTED_LABELS[item.unsupportedReason] || '需手动处理';
      default: return '工坊条目';
    }
  }

  function getItemDescription(item) {
    if (item.status === 'Unsupported') return item.unsupportedMessage || '目录结构无法自动安全部署，可打开工坊原目录手动查看。';
    if (item.status === 'Official') return 'Steam 原生支持的官方格式 MOD，订阅后启动游戏自动加载，无需本工具搬运。';
    if (item.status === 'Orphaned') return '已在 Steam 取消订阅，但游戏目录中仍有台账记录的插件文件残留，可一键清理。';
    if (item.status === 'UpdateAvailable') return '检测到工坊内容或本地文件有变动，点击更新可同步并保留个人 .cfg 配置。';
    if (item.status === 'Installed') {
      return item.hasDisabledNotice
        ? '已由本工具托管；检测到该插件目前在游戏内处于停用（.disabled）状态。'
        : '已由本工具托管且为最新版本，可随时一键无痕卸载（保留个人配置）。';
    }
    if (Array.isArray(item.strippedBaseFiles) && item.strippedBaseFiles.length > 0) {
      return '检测到压缩包内夹带了基座文件；同步时会自动剥离保护现有 BepInEx 基座。';
    }
    if (item.hasPatchers) return '包含底层 patchers 补丁文件，拥有较高权限，安装前会再次提示风险。';
    if (item.hasCompanionOfficialMod) return '双轨混合 MOD：将一并同步 BepInEx 插件与配套 Mods/ 模型资源包，卸载时一起无痕清理。';
    if (item.hasOfficialManifest) return '双轨混合 MOD：官方资源由游戏直读，安装仅同步其中的 BepInEx 插件与配套资源。';
    return '已识别为合法 BepInEx 插件，安装后将自动登记至本地台账便于更新与卸载。';
  }

  function filterItems(items, tab, search) {
    const q = String(search || '').trim().toLowerCase();
    return items.filter((it) => {
      if (tab === 'actionable' && !canSelectForSync(it)) return false;
      if (tab === 'installed' && it.status !== 'Installed' && it.status !== 'UpdateAvailable') return false;
      if (tab === 'official' && it.status !== 'Official') return false;
      if (tab === 'issues' && it.status !== 'Orphaned' && it.status !== 'Unsupported') return false;
      if (q) {
        const tags = Array.isArray(it.tags) ? it.tags.join(' ') : '';
        if (!`${it.title || ''} ${it.fallbackTitle || ''} ${it.workshopId || ''} ${tags}`.toLowerCase().includes(q)) return false;
      }
      return true;
    });
  }

  function statusBadgeHtml(status) {
    const map = {
      NotInstalled: '<span class="status-badge st-new">未安装</span>',
      UpdateAvailable: '<span class="status-badge st-update">工坊有更新</span>',
      Installed: `<span class="status-badge st-installed">${ICONS.check} 已安装</span>`,
      Orphaned: '<span class="status-badge st-orphan">已取关 · 有残留</span>',
      Unsupported: '<span class="status-badge st-unsupported">需手动处理</span>'
    };
    return map[status] || '';
  }

  function coverBottomBadgesHtml(item) {
    const badges = [];
    if (item.status === 'Official') badges.push(`<span class="official-badge">${ICONS.shieldSm} 官方格式 · 免搬运</span>`);
    else if (isHybridItem(item)) badges.push(`<span class="hybrid-badge">${ICONS.layers} 官方+插件混合</span>`);
    else if (isPureBepInExItem(item)) badges.push(`<span class="bepinex-badge">${ICONS.plug} BepInEx 插件</span>`);
    const blockedRiskCount = getBlockedRiskFiles(item).length;
    const riskyPlannedCount = getRiskyPlannedFiles(item).length;
    if (item.hasPatchers || riskyPlannedCount > 0) {
      badges.push(`<span class="risk-corner-badge risk-high">${ICONS.alertSm} 含高风险文件</span>`);
    } else if (blockedRiskCount > 0) {
      badges.push(`<span class="risk-corner-badge risk-warn">${ICONS.alertSm} 含风险脚本</span>`);
    }
    return badges.length > 0 ? `<div class="cover-bottom-badges">${badges.join('')}</div>` : '';
  }

  function renderTopEnv(state) {
    const busy = state.scanning || state.executing;
    const baseText = state.baseState === 'Installed'
      ? `BepInEx 基座 ${state.baseVersion ? 'v' + esc(state.baseVersion) : ''} 正常`
      : state.baseState === 'Broken' ? '基座残缺' : '未检测到 BepInEx 基座';
    const basePill = state.validGameDir
      ? `<span class="env-pill ${state.baseState === 'Installed' ? 'ok' : 'danger'}">${state.baseState === 'Installed' ? ICONS.shield : ICONS.alert} ${baseText}</span>`
      : '<span class="env-pill warn">未选择有效游戏目录</span>';
    const netPill = state.offline ? `<span class="env-pill warn">${ICONS.wifiOff} 离线模式</span>` : '';
    const runPill = state.gameRunning ? `<span class="env-pill danger">${ICONS.alert} 游戏运行中</span>` : '';
    return `${runPill}${netPill}${basePill}
      <button type="button" class="btn btn-sm" id="btnRescan" ${busy ? 'disabled' : ''}>${ICONS.refresh} ${state.scanning ? '扫描中…' : '重新扫描工坊'}</button>`;
  }

  function renderDirStrip(state) {
    const dirs = Array.isArray(state.workshopAppDirs) ? state.workshopAppDirs : [];
    const gameLabel = state.gameDir ? esc(state.gameDir) : '未检测到';
    const wsFirst = dirs.length > 0 ? esc(dirs[0]) : '未检测到 Steam 4164790 工坊目录';
    const wsTitle = dirs.length > 0 ? esc(dirs.join('\n')) : '未检测到工坊目录';
    const wsExtra = dirs.length > 1 ? `<span class="dir-count" title="${wsTitle}">共 ${dirs.length} 个库</span>` : '';
    return `
      <div class="dir-item"><span class="dir-label">游戏目录：</span><span class="dir-path ${state.validGameDir ? '' : 'missing'}" title="${gameLabel}">${gameLabel}</span></div>
      <div class="dir-item"><span class="dir-label">工坊目录：</span><span class="dir-path ${dirs.length > 0 ? '' : 'missing'}" title="${wsTitle}">${wsFirst}</span>${wsExtra}</div>
      <div class="dir-actions">
        <button type="button" class="btn btn-sm" id="btnChangeDir" ${state.executing ? 'disabled' : ''}>${ICONS.folder} 切换游戏目录</button>
        <button type="button" class="btn btn-sm" id="btnOpenPlugins" ${!state.validGameDir ? 'disabled' : ''}>${ICONS.ext} 打开 plugins 目录</button>
      </div>`;
  }

  function renderOfflineBanner(state) {
    if (!state.offline) return '';
    const detail = state.offlineError ? `（${esc(state.offlineError)}）` : '';
    return `<div class="banner banner-warn" role="status"><span class="banner-icon">${ICONS.wifiOff}</span><div class="banner-body">
      <div class="banner-title">当前处于离线模式，已使用本地缓存与文件名显示</div>
      <div class="banner-desc">封面与在线标题暂时无法拉取${detail}；ACF 更新检测与工坊同步、卸载功能均 100% 正常工作。</div>
    </div></div>`;
  }

  function renderBasePinnedCard(state) {
    const isBroken = state.baseState === 'Broken';
    const checked = Boolean(state.baseChecked);
    const hasBundled = Boolean(state.bundledBaseVersion);
    const verLabel = hasBundled ? `v${esc(state.bundledBaseVersion)}` : '未加载载荷';
    const missingParts = Array.isArray(state.baseMissingParts) && state.baseMissingParts.length > 0
      ? state.baseMissingParts.map((p) => `<code>${esc(p)}</code>`).join('、') : '';
    const title = isBroken ? `BepInEx 框架基座残缺 — 建议一键修复（${verLabel}）` : `BepInEx 框架基座 ${verLabel}`;
    let descHtml = '当前游戏目录尚未安装 BepInEx 基座。已自动为你勾选，点底部一键安装时会先装好基座再同步工坊插件。';
    if (!hasBundled) descHtml = '未检测到内置基座载荷（开发模式缺少 payload 目录），暂时无法自动安装或修复基座。';
    else if (!checked) descHtml = '你已取消勾选基座：若不安装或修复基座，下方 BepInEx 插件复制进目录后进游戏也不会生效（仍可继续，执行前会再次提醒）。';
    else if (isBroken) descHtml = `检测到基座缺失组件${missingParts ? '：' + missingParts : ''}。已默认勾选，安装插件时会优先修复基座。`;
    return `
      <div class="base-pinned-card ${checked ? '' : 'unchecked'}">
        <button type="button" class="base-check-btn ${checked ? 'checked' : ''}" id="btnToggleBase" aria-label="${checked ? '取消勾选' : '勾选'}安装 BepInEx 框架基座" aria-pressed="${checked}" ${!hasBundled ? 'disabled' : ''}>${checked ? ICONS.check : ''}</button>
        <div class="base-pinned-info">
          <div class="base-pinned-head"><span class="base-pinned-title">${title}</span><span class="pill pill-accent">前置必装 · 已内置 · 默认勾选</span></div>
          <div class="base-pinned-desc ${!checked && hasBundled ? 'danger-text' : ''}">${descHtml}</div>
        </div>
        <div class="base-pinned-actions">
          <button type="button" class="btn btn-sm" id="btnInspectBase">${ICONS.eye} 查看文件</button>
          <button type="button" class="btn btn-primary btn-sm" id="btnInstallBaseOnly" ${state.gameRunning || !hasBundled || state.executing ? 'disabled' : ''}>${ICONS.download} 仅装基座</button>
        </div>
      </div>`;
  }

  function renderBanners(state) {
    if (state.initLoading) return '';
    const parts = [];
    if (!state.validGameDir) {
      parts.push(`<div class="banner banner-danger" role="alert"><span class="banner-icon">${ICONS.alert}</span><div class="banner-body">
        <div class="banner-title">未找到有效的《生存日志》游戏目录</div>
        <div class="banner-desc">请点击上方「切换游戏目录」，选择包含 <code>SurvivalLog.exe</code> 的游戏根目录后再进行扫描与同步。</div>
      </div><button type="button" class="btn btn-primary btn-sm" id="btnBannerBrowse">${ICONS.folder} 切换游戏目录</button></div>`);
    }
    if (state.gameRunning) {
      parts.push(`<div class="banner banner-danger" role="alert"><span class="banner-icon">${ICONS.alert}</span><div class="banner-body">
        <div class="banner-title">检测到游戏正在运行（SurvivalLog.exe）</div>
        <div class="banner-desc">游戏运行时插件 DLL 被占用，无法写入、覆盖或删除。请完全退出游戏后点击「重新检测」。</div>
      </div><button type="button" class="btn btn-sm" id="btnRedetect">${ICONS.refresh} 重新检测</button></div>`);
    }
    if (state.validGameDir && state.baseState !== 'Installed') parts.push(renderBasePinnedCard(state));
    if (Array.isArray(state.warnings) && state.warnings.length > 0) {
      parts.push(`<div class="banner banner-warn"><span class="banner-icon">${ICONS.alert}</span><div class="banner-body">
        <div class="banner-title">扫描提示</div><div class="banner-desc">${state.warnings.map((w) => esc(w)).join('；')}</div>
      </div></div>`);
    }
    const orphanCount = state.items.filter((i) => i.status === 'Orphaned').length;
    if (state.validGameDir && state.items.length > 0 && orphanCount > 0 && state.tab !== 'issues') {
      parts.push(`<div class="banner banner-info"><span class="banner-icon">${ICONS.alert}</span><div class="banner-body">
        <div class="banner-title">检测到 ${orphanCount} 个你在 Steam 已取消订阅的插件仍有本地残留</div>
        <div class="banner-desc">取消订阅后 Steam 只会删下载缓存，不会删除已同步进游戏目录的插件文件。可前往「残留与异常」页一键清理。</div>
      </div><button type="button" class="btn btn-sm" id="btnJumpIssues">去清理残留</button></div>`);
    }
    return parts.join('');
  }

  function renderCoverMedia(item, offline) {
    const title = getDisplayTitle(item);
    const coverUrl = getCoverUrl(item);
    const idAttr = esc(item.workshopId);
    if (coverUrl) {
      const safeUrl = esc(coverUrl);
      return `<button type="button" class="cover-preview-btn" data-act="previewCover" data-id="${idAttr}" aria-label="放大预览封面：${esc(title)}" title="点击放大预览封面">
        <img class="cover-bg" src="${safeUrl}" alt="" aria-hidden="true" loading="lazy" />
        <img class="cover-img" src="${safeUrl}" data-wid="${idAttr}" data-title="${esc(title)}" data-offline="${offline ? '1' : '0'}" alt="${esc(title)} 封面" loading="lazy" />
        <span class="cover-zoom-hint" aria-hidden="true">${ICONS.zoomIn} 放大预览</span>
      </button>`;
    }
    return coverPlaceholderSvg(item.workshopId, title, offline) + (offline ? '<span class="cover-offline-tag">离线 · 仅本地信息</span>' : '');
  }

  function renderCard(item, state) {
    const title = getDisplayTitle(item);
    const selectable = canSelectForSync(item);
    const selected = selectable && state.selectedIds.has(item.workshopId);
    const dis = !state.validGameDir || state.gameRunning || state.executing ? 'disabled' : '';
    const sizeText = formatBytes(item.totalSizeBytes);
    const timeVal = item.acfTimeUpdated > 0 ? formatTime(item.acfTimeUpdated) : formatTime(item.installedAtUtc);
    const idAttr = esc(item.workshopId);

    const blockedRiskFiles = getBlockedRiskFiles(item);
    let pills = `<span class="pill">${esc(getKindLabel(item))}</span>`;
    if (Array.isArray(item.strippedBaseFiles) && item.strippedBaseFiles.length > 0) pills += '<span class="pill pill-safe">基座保护已开启</span>';
    if (item.hasPatchers) pills += `<span class="pill pill-danger">${ICONS.alertSm} 风险 · 含底层补丁 patchers</span>`;
    if (blockedRiskFiles.length > 0) pills += `<span class="pill pill-warn">${ICONS.alertSm} 含风险脚本 · 已拦截 (${blockedRiskFiles.length})</span>`;
    if (item.hasDisabledNotice) pills += '<span class="pill pill-warn">游戏内已停用 .disabled</span>';
    if (item.status === 'Official') pills += '<span class="pill pill-official">Steam 原生加载</span>';
    else if (item.hasCompanionOfficialMod) pills += `<span class="pill pill-hybrid">${ICONS.layers} 双轨混合 · 插件 + 配套 Mods/</span>`;
    else if (item.hasOfficialManifest) pills += `<span class="pill pill-hybrid">${ICONS.layers} 双轨混合 · 仅同步插件</span>`;
    else if (isPureBepInExItem(item)) pills += `<span class="pill pill-bepinex">${ICONS.plug} BepInEx 插件</span>`;

    let primaryBtn = '';
    if (item.status === 'NotInstalled') primaryBtn = `<button type="button" class="btn btn-primary btn-sm" data-act="install" data-id="${idAttr}" ${dis}>${ICONS.download} 安装</button>`;
    else if (item.status === 'UpdateAvailable') primaryBtn = `<button type="button" class="btn btn-ws btn-sm" data-act="install" data-id="${idAttr}" ${dis}>${ICONS.refresh} 更新</button><button type="button" class="btn btn-danger-ghost btn-sm btn-icon" data-act="uninstall" data-id="${idAttr}" aria-label="卸载 ${esc(title)}" title="卸载" ${dis}>${ICONS.trash}</button>`;
    else if (item.status === 'Installed') primaryBtn = `<button type="button" class="btn btn-danger-ghost btn-sm" data-act="uninstall" data-id="${idAttr}" ${dis}>${ICONS.trash} 卸载</button>`;
    else if (item.status === 'Orphaned') primaryBtn = `<button type="button" class="btn btn-danger-ghost btn-sm" data-act="uninstall" data-id="${idAttr}" ${dis}>${ICONS.trash} 清理残留</button>`;
    else if (item.status === 'Unsupported') primaryBtn = `<button type="button" class="btn btn-sm" data-act="openDir" data-id="${idAttr}">${ICONS.folder} 打开工坊目录</button>`;
    else if (item.status === 'Official') primaryBtn = `<button type="button" class="btn btn-sm" data-act="openSteam" data-id="${idAttr}">${ICONS.ext} 工坊主页</button>`;

    return `
      <article class="ws-card ${selected ? 'selected' : ''} ${item.status === 'Official' ? 'official-muted' : ''}" data-card-id="${idAttr}">
        <div class="card-cover">
          <div class="card-cover-media">${renderCoverMedia(item, state.offline)}</div>
          ${selectable ? `<button type="button" class="cover-check" data-act="toggle" data-id="${idAttr}" aria-label="${selected ? '取消勾选' : '勾选'} ${esc(title)}" aria-pressed="${selected}">${selected ? ICONS.check : ''}</button>` : ''}
          ${statusBadgeHtml(item.status)}
          ${coverBottomBadgesHtml(item)}
        </div>
        <div class="card-body">
          <div class="card-title" title="${esc(title)}">${esc(title)}</div>
          <div class="card-meta"><span>工坊 ID ${idAttr}</span>${sizeText !== '—' ? `<span class="meta-dot">•</span><span>${esc(sizeText)}</span>` : ''}${timeVal ? `<span class="meta-dot">•</span><span>${item.acfTimeUpdated > 0 ? '工坊更新 ' : '同步于 '}${esc(timeVal)}</span>` : ''}</div>
          <div class="card-pills">${pills}</div>
          <div class="card-desc">${esc(getItemDescription(item))}</div>
        </div>
        <div class="card-foot">
          <button type="button" class="btn btn-sm" data-act="inspect" data-id="${idAttr}">${ICONS.eye} 文件与说明</button>
          <div class="spacer"></div>${primaryBtn}
        </div>
      </article>`;
  }

  function renderToolbar(state) {
    if (state.initLoading || !state.validGameDir || state.items.length === 0) return '';
    const cAct = state.items.filter(canSelectForSync).length;
    const tabs = [
      { id: 'actionable', label: '待安装 / 有更新', count: cAct, alert: cAct > 0 },
      { id: 'all', label: '全部订阅', count: state.items.length },
      { id: 'installed', label: '已安装托管', count: state.items.filter((i) => i.status === 'Installed' || i.status === 'UpdateAvailable').length },
      { id: 'official', label: '官方格式 (免搬运)', count: state.items.filter((i) => i.status === 'Official').length },
      { id: 'issues', label: '残留与异常', count: state.items.filter((i) => i.status === 'Orphaned' || i.status === 'Unsupported').length }
    ];
    return `
      <div class="toolbar">
        <div class="tabs" role="tablist" aria-label="工坊条目分类">
          ${tabs.map((t) => `<button type="button" role="tab" aria-selected="${state.tab === t.id}" class="tab-btn ${state.tab === t.id ? 'active' : ''}" data-tab="${t.id}">${t.label} <span class="tab-count ${t.alert ? 'alert' : ''}" data-tab-count="${t.id}">${t.count}</span></button>`).join('')}
        </div>
        <div class="search-box">
          <span class="search-icon">${ICONS.search}</span>
          <input type="text" class="search-input" id="searchInput" value="${esc(state.search)}" placeholder="搜索名称、标签或工坊 ID…" aria-label="搜索工坊条目" autocomplete="off" />
        </div>
      </div>`;
  }

  function renderCardsSlot(state) {
    if (state.initLoading) {
      return '<div class="empty-state"><div class="spinner" aria-hidden="true"></div><h2>正在扫描游戏目录与 Steam 创意工坊…</h2><p>读取本地工坊缓存与 ACF 更新记录，通常只需 1 秒。</p></div>';
    }
    if (!state.validGameDir) {
      return `<div class="empty-state">${ICONS.box}<h2>请先选择《生存日志》游戏根目录</h2><p>未在当前路径检测到 <code>SurvivalLog.exe</code>，请点击「切换游戏目录」手动指定安装位置。</p><div class="empty-actions"><button type="button" class="btn btn-primary" id="btnEmptyBrowse">${ICONS.folder} 切换游戏目录</button></div></div>`;
    }
    if (state.items.length === 0) {
      return `<div class="empty-state">${ICONS.box}
        <h2>暂未扫描到已订阅的创意工坊 MOD</h2>
        <p>前往 Steam《生存日志》创意工坊点击「订阅」并等待下载完成后，回到这里点击「重新扫描工坊」。</p>
        <div class="empty-steps">
          <div class="empty-step"><div class="empty-step-num">第 1 步</div><div class="empty-step-txt">在 Steam 打开《生存日志》创意工坊，找到喜欢的 BepInEx 插件点「订阅」。</div></div>
          <div class="empty-step"><div class="empty-step-num">第 2 步</div><div class="empty-step-txt">等 Steam 下载条走完，切回本工具点「重新扫描工坊」。</div></div>
          <div class="empty-step"><div class="empty-step-num">第 3 步</div><div class="empty-step-txt">勾选卡片点「一键安装」，自动解压归位并保护基座与个人配置。</div></div>
        </div>
        <div class="empty-actions">
          <button type="button" class="btn btn-primary" id="btnOpenWorkshopPage">${ICONS.ext} 打开 Steam 创意工坊</button>
          <button type="button" class="btn" id="btnEmptyRescan" ${state.scanning ? 'disabled' : ''}>${ICONS.refresh} 重新扫描工坊</button>
        </div></div>`;
    }
    const list = filterItems(state.items, state.tab, state.search);
    if (list.length === 0) return '<div class="empty-state"><p>当前筛选条件下没有匹配的工坊条目。</p></div>';
    return `<div class="card-grid">${list.map((it) => renderCard(it, state)).join('')}</div>`;
  }

  function renderActionBar(state) {
    const selectable = state.validGameDir ? state.items.filter(canSelectForSync) : [];
    const selectedMods = selectable.filter((i) => state.selectedIds.has(i.workshopId));
    const includeBase = state.validGameDir && state.baseState !== 'Installed' && Boolean(state.bundledBaseVersion) && state.baseChecked;
    const totalCount = selectedMods.length + (includeBase ? 1 : 0);
    const missingBaseWarn = state.validGameDir && state.baseState !== 'Installed' && !state.baseChecked && selectedMods.length > 0;
    const disabledWrite = !state.validGameDir || state.gameRunning || state.executing || totalCount === 0;
    let summary = '等待选择有效游戏目录…';
    if (state.validGameDir) {
      summary = state.items.length === 0
        ? (includeBase ? '已默认勾选 <strong>BepInEx 框架基座</strong>，可先装基座再订阅工坊' : '等待扫描 Steam 创意工坊目录…')
        : `已勾选 <strong>${totalCount}</strong> 项${includeBase ? '（含前置基座）' : ''}${missingBaseWarn ? ' · <span class="batch-danger">未勾基座，插件装完暂不生效</span>' : ''}`;
    }
    const allSelected = selectable.length > 0 && selectedMods.length === selectable.length;
    return `
      <div class="batch-summary">${summary}</div>
      <div class="actions-right">
        ${selectable.length > 0 ? `<button type="button" class="btn btn-sm" id="btnSelectAll" ${state.executing ? 'disabled' : ''}>${allSelected ? '取消全选插件' : '全选待装/待更 (' + selectable.length + ')'}</button>` : ''}
        <button type="button" class="btn btn-primary" id="btnBatchRun" ${disabledWrite ? 'disabled' : ''}>${ICONS.download} 一键安装 / 更新已选（${totalCount}）</button>
      </div>`;
  }

  function patchCardMeta(cardEl, item, offline, updateCover = true) {
    if (!cardEl || !item) return;
    const title = getDisplayTitle(item);
    if (updateCover) {
      const mediaEl = cardEl.querySelector('.card-cover-media');
      if (mediaEl) mediaEl.innerHTML = renderCoverMedia(item, offline);
    }
    const titleEl = cardEl.querySelector('.card-title');
    if (titleEl) { titleEl.textContent = title; titleEl.title = title; }
    const checkBtn = cardEl.querySelector('.cover-check');
    if (checkBtn) {
      const pressed = checkBtn.getAttribute('aria-pressed') === 'true';
      checkBtn.setAttribute('aria-label', `${pressed ? '取消勾选' : '勾选'} ${title}`);
    }
  }

  window.WSViews = {
    formatBytes, formatTime, canSelectForSync, isHybridItem, isPureBepInExItem, isRiskyScriptOrExecutable, isNativeOfficialRootAsset,
    getBlockedRiskFiles, getRiskyPlannedFiles, getDisplayTitle, getCoverUrl, getKindLabel, filterItems,
    renderTopEnv, renderDirStrip, renderOfflineBanner, renderBanners, renderToolbar,
    renderCardsSlot, renderActionBar, patchCardMeta
  };
})();
