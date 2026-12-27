(function () {
  'use strict';

  const { esc, ICONS } = window.WSIcons;
  const {
    formatBytes, formatTime, isHybridItem, isPureBepInExItem, isRiskyScriptOrExecutable, isNativeOfficialRootAsset,
    getBlockedRiskFiles, getDisplayTitle, getCoverUrl, getKindLabel
  } = window.WSViews;

  const CONFLICT_LABELS = {
    SamePathExisting: '目标路径已存在文件',
    SamePathDisabled: '存在禁用副本 (.disabled)',
    DuplicateDllElsewhere: '其他目录存在同名 DLL',
    DuplicateDllDisabledElsewhere: '其他目录存在禁用同名 DLL',
    ExternallyModifiedOnUpdate: '曾被外部修改'
  };

  function createModalController({ rpc, onAfterMutation, onShowToast, onBusyChange }) {
    const scrim = document.getElementById('modalScrim');
    const cardEl = document.getElementById('modalCard');
    const headEl = document.getElementById('modalHead');
    const bodyEl = document.getElementById('modalBody');
    const footEl = document.getElementById('modalFoot');
    const bgSections = ['.win-topbar', '.dir-strip', '.win-body', '.win-actions', '.sig-footer']
      .map((sel) => document.querySelector(sel)).filter(Boolean);
    let isOpen = false, locked = false, seq = 0, activeMode = null, returnFocusEl = null;

    function setBackgroundInert(flag) {
      bgSections.forEach((el) => {
        el.inert = flag;
        if (flag) el.setAttribute('aria-hidden', 'true');
        else el.removeAttribute('aria-hidden');
      });
    }

    function focusInsideModal() {
      const target = scrim.querySelector('button:not([disabled]), [href], input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])');
      const el = target || cardEl;
      if (el && typeof el.focus === 'function') el.focus({ preventScroll: true });
    }

    function setModal(iconHtml, titleText, bodyHtml, footHtml, allowClose = true, extraCardClass = '') {
      if (!isOpen) {
        returnFocusEl = document.activeElement instanceof HTMLElement ? document.activeElement : null;
        setBackgroundInert(true);
      }
      cardEl.className = extraCardClass ? `modal-card ${extraCardClass}` : 'modal-card';
      const xBtnHtml = allowClose && !locked
        ? `<button type="button" class="btn btn-icon btn-close" id="modalCloseX" aria-label="关闭弹窗">${ICONS.close}</button>` : '';
      headEl.innerHTML = `<span class="modal-head-icon">${iconHtml}</span><h2 id="modalTitle">${esc(titleText)}</h2>${xBtnHtml}`;
      bodyEl.innerHTML = bodyHtml;
      footEl.innerHTML = footHtml;
      scrim.classList.add('open');
      scrim.setAttribute('aria-hidden', 'false');
      isOpen = true;
      const xBtn = document.getElementById('modalCloseX');
      if (xBtn) xBtn.onclick = close;
      focusInsideModal();
    }

    function close() {
      if (locked) return;
      seq++; activeMode = null; isOpen = false;
      scrim.classList.remove('open');
      scrim.setAttribute('aria-hidden', 'true');
      cardEl.className = 'modal-card';
      headEl.innerHTML = ''; bodyEl.innerHTML = ''; footEl.innerHTML = '';
      setBackgroundInert(false);
      const prev = returnFocusEl;
      returnFocusEl = null;
      if (prev && prev.isConnected && typeof prev.focus === 'function') prev.focus({ preventScroll: true });
    }

    function setBusy(nextBusy) {
      locked = nextBusy;
      if (typeof onBusyChange === 'function') onBusyChange(nextBusy);
    }

    function showLoading(iconHtml, titleText, subText) {
      setModal(iconHtml, titleText, `<div class="empty-state" style="border:none;padding:24px;"><div class="spinner" aria-hidden="true"></div><p>${esc(subText)}</p></div>`, '<button type="button" class="btn" id="mCancel">取消</button>');
      document.getElementById('mCancel').onclick = close;
    }

    function showError(titleText, headText, msg, onRetry) {
      setModal(
        `<span style="color:var(--danger)">${ICONS.alert}</span>`,
        titleText,
        `<div class="modal-risk-box modal-danger-box"><div class="risk-head">${ICONS.alert} ${esc(headText)}</div><div class="risk-item-detail">${esc(msg)}</div></div>${onRetry ? '<p class="modal-note">你已选择的决策已保留，可返回修改或重新尝试。</p>' : ''}`,
        onRetry ? '<button type="button" class="btn" id="mClose">关闭</button><button type="button" class="btn btn-primary" id="mRetry">返回修改</button>' : '<button type="button" class="btn btn-primary" id="mClose">关闭</button>'
      );
      document.getElementById('mClose').onclick = close;
      if (onRetry) document.getElementById('mRetry').onclick = onRetry;
    }

    function showDone(titleText, headText, detailText, warnings, toastMsg) {
      const warnHtml = Array.isArray(warnings) && warnings.length > 0
        ? `<div class="modal-risk-box modal-warn-box"><div class="risk-head">${ICONS.alert} 提示</div><div class="risk-item-detail">${warnings.map(esc).join('<br/>')}</div></div>` : '';
      setModal(
        `<span style="color:var(--safe)">${ICONS.check}</span>`,
        titleText,
        `<div class="modal-risk-box modal-ok-box"><div class="risk-head">${ICONS.check} ${esc(headText)}</div><div class="risk-item-detail">${esc(detailText)}</div></div>${warnHtml}`,
        '<button type="button" class="btn btn-primary" id="mFinish">完成并返回列表</button>'
      );
      document.getElementById('mFinish').onclick = () => { close(); onAfterMutation(toastMsg); };
    }

    function renderProgressShell(titleText, initStage) {
      setModal(
        `<span style="color:var(--accent)">${ICONS.refresh}</span>`,
        titleText,
        `<div class="progress-head"><span id="progStage">${esc(initStage)}</span><strong id="progPct">0%</strong></div>
         <div class="progress-bar-wrap" role="progressbar" aria-valuemin="0" aria-valuemax="100" aria-valuenow="0" id="progBar"><div class="progress-bar-fill" id="progFill"></div></div>
         <div class="prog-log" id="progLog" aria-live="polite"></div>`,
        '<button type="button" class="btn btn-primary" disabled>执行中，请勿关闭…</button>',
        false
      );
    }

    function handleProgress(evt) {
      if (!isOpen || !locked) return;
      const pct = Math.max(0, Math.min(100, Math.round(Number(evt.percent) || 0)));
      const fill = document.getElementById('progFill'), pctEl = document.getElementById('progPct');
      const barEl = document.getElementById('progBar'), stageEl = document.getElementById('progStage');
      const logEl = document.getElementById('progLog');
      if (fill) fill.style.width = pct + '%';
      if (pctEl) pctEl.textContent = pct + '%';
      if (barEl) barEl.setAttribute('aria-valuenow', String(pct));
      if (stageEl && evt.stage) stageEl.textContent = evt.stage;
      if (logEl && evt.message) {
        const clsMap = { ok: 'log-ok', warn: 'log-warn', error: 'log-error', info: 'log-info' };
        const div = document.createElement('div');
        div.className = clsMap[evt.logLevel] || 'log-info';
        div.textContent = `[${evt.stage || '进度'}] ${evt.message}`;
        logEl.appendChild(div);
        logEl.scrollTop = logEl.scrollHeight;
      }
    }

    function openCoverPreview(item) {
      if (locked) return;
      const coverUrl = getCoverUrl(item);
      if (!coverUrl) return;
      activeMode = 'cover';
      const title = getDisplayTitle(item);
      setModal(
        `<span style="color:var(--workshop)">${ICONS.zoomIn}</span>`,
        title,
        `<div class="lightbox-stage" id="lbStage">
           <img class="lightbox-img" id="lbImg" src="${esc(coverUrl)}" alt="${esc(title)} 封面大图" />
         </div>`,
        `<span class="lightbox-meta" id="lbMeta">工坊 ID <code>${esc(item.workshopId)}</code></span>
         <div class="spacer"></div>
         <button type="button" class="btn btn-sm" id="lbZoomToggle">${ICONS.zoomIn} 1:1 原图</button>
         <button type="button" class="btn btn-sm" id="lbOpenSteam">${ICONS.ext} 工坊主页</button>
         <button type="button" class="btn btn-primary btn-sm" id="mClose">关闭</button>`,
        true,
        'modal-lightbox'
      );
      const stage = document.getElementById('lbStage');
      const img = document.getElementById('lbImg');
      const meta = document.getElementById('lbMeta');
      const zoomBtn = document.getElementById('lbZoomToggle');
      let zoomed = false;
      function toggleZoom() {
        zoomed = !zoomed;
        stage.classList.toggle('zoomed', zoomed);
        zoomBtn.innerHTML = zoomed ? `${ICONS.zoomOut} 适应窗口` : `${ICONS.zoomIn} 1:1 原图`;
      }
      img.onload = () => {
        if (img.naturalWidth > 0 && img.naturalHeight > 0) {
          meta.innerHTML = `工坊 ID <code>${esc(item.workshopId)}</code> · ${img.naturalWidth} × ${img.naturalHeight}`;
        }
      };
      img.onerror = () => {
        stage.innerHTML = '<div class="empty-state" style="border:none;padding:32px;"><p>封面图片暂时无法加载，请点击「重新扫描工坊」刷新缓存。</p></div>';
        zoomBtn.disabled = true;
      };
      img.onclick = toggleZoom;
      zoomBtn.onclick = toggleZoom;
      document.getElementById('lbOpenSteam').onclick = () => rpc.openPath('workshopItemPage', item.workshopId).catch((e) => onShowToast(e.message));
      document.getElementById('mClose').onclick = close;
    }

    function openInspectBase(baseState, bundledBaseVersion, baseMissingParts) {
      if (locked) return;
      activeMode = 'inspect';
      const missing = Array.isArray(baseMissingParts) && baseMissingParts.length > 0
        ? `<div class="modal-risk-box modal-warn-box"><div class="risk-head">${ICONS.alert} 缺失组件</div><div class="risk-item-detail">${baseMissingParts.map((p) => `<code>${esc(p)}</code>`).join('、')}</div></div>` : '';
      setModal(
        `<span style="color:var(--accent)">${ICONS.shield}</span>`,
        `BepInEx 框架基座 ${bundledBaseVersion ? 'v' + bundledBaseVersion : ''}`,
        `<div class="modal-meta"><span>当前状态：${baseState === 'Broken' ? '基座残缺（建议修复）' : '尚未安装'}</span><span>来源：已内置于本工具</span></div>
         ${missing}
         <div><div class="modal-sec-title">基座包含的关键文件（如已有个人 .cfg 将自动保留）</div>
           <div class="file-list">
             <div class="file-row"><span class="file-path">winhttp.dll / doorstop_config.ini / .doorstop_version</span><span class="file-tag ft-install">写入根目录</span></div>
             <div class="file-row"><span class="file-path">dotnet/ · BepInEx/core/ · BepInEx/unity-libs/</span><span class="file-tag ft-install">写入游戏目录</span></div>
             <div class="file-row"><span class="file-path">BepInEx/config/BepInEx.cfg</span><span class="file-tag ft-skip-base">配置保护</span></div>
             <div class="file-row"><span class="file-path">BepInEx/.sl_base_version</span><span class="file-tag ft-install">版本标记</span></div>
           </div></div>
         <div><div class="modal-sec-title">说明</div><div class="readme-box">内置 BepInEx 6 IL2CPP 基座。安装时会优先部署或修复基座，再解压所选工坊插件。</div></div>`,
        '<button type="button" class="btn btn-primary" id="mClose">关闭</button>'
      );
      document.getElementById('mClose').onclick = close;
    }

    function openInspect(item) {
      if (locked) return;
      activeMode = 'inspect';
      const blockedRiskFiles = getBlockedRiskFiles(item);
      const rows = (Array.isArray(item.files) ? item.files : []).map((f) => {
        const pathText = f.targetRelPath || f.sourceEntryName;
        const riskyWrite = isRiskyScriptOrExecutable(pathText);
        const tagCls = riskyWrite ? 'ft-risk-danger' : (f.isConfig ? 'ft-skip-base' : 'ft-install');
        const tagHtml = riskyWrite ? `${ICONS.alertSm} 脚本/程序风险` : (f.isConfig ? '配置保护' : '写入');
        return `<div class="file-row"><span class="file-path">${esc(pathText)}</span><span class="file-tag ${tagCls}">${tagHtml}</span></div>`;
      });
      (item.strippedBaseFiles || []).forEach((p) => rows.push(`<div class="file-row"><span class="file-path">${esc(p)}</span><span class="file-tag ft-skip-base">基座保护已剥离</span></div>`));
      (item.ignoredFiles || []).forEach((p) => {
        const risky = isRiskyScriptOrExecutable(p);
        const nativeAsset = !risky && isNativeOfficialRootAsset(item, p);
        const tagCls = risky ? 'ft-risk' : (nativeAsset ? 'ft-skip-base' : 'ft-muted');
        const tagHtml = risky ? `${ICONS.alertSm} 风险 · 已拦截` : (nativeAsset ? '游戏直读 · 免复制' : '已忽略');
        rows.push(`<div class="file-row"><span class="file-path">${esc(p)}</span><span class="file-tag ${tagCls}">${tagHtml}</span></div>`);
      });
      if (item.status === 'Orphaned' || (rows.length === 0 && Array.isArray(item.ledgerFiles) && item.ledgerFiles.length > 0)) {
        const tagCls = item.status === 'Orphaned' ? 'ft-delete' : 'ft-install';
        const tagText = item.status === 'Orphaned' ? '残留' : '已托管';
        (item.ledgerFiles || []).forEach((p) => rows.push(`<div class="file-row"><span class="file-path">${esc(p)}</span><span class="file-tag ${tagCls}">${tagText}</span></div>`));
      }
      const riskPreview = blockedRiskFiles.slice(0, 4).map((p) => `<code>${esc(p)}</code>`).join('、')
        + (blockedRiskFiles.length > 4 ? ` 等 ${blockedRiskFiles.length} 个` : '');
      const riskBoxes = [];
      if (item.hasPatchers) {
        riskBoxes.push(`<div class="modal-risk-box modal-danger-box"><div class="risk-head">${ICONS.alert} 高风险提醒：包含底层 patchers 补丁</div><div class="risk-item-detail">此条目包含 <code>BepInEx/patchers/</code> 底层补丁，启动时机早于普通插件且权限更高，请确认来源可信后再安装。</div></div>`);
      }
      if (blockedRiskFiles.length > 0) {
        riskBoxes.push(`<div class="modal-risk-box modal-warn-box"><div class="risk-head">${ICONS.alert} 风险拦截：包内含 ${blockedRiskFiles.length} 个脚本 / 可执行文件</div><div class="risk-item-detail">检测到 ${riskPreview}。第三方脚本或可执行程序存在安全风险，本工具已自动拦截不会复制到游戏目录，同步安装后也无需手动运行。</div></div>`);
      }
      const acfTime = item.acfTimeUpdated > 0 ? formatTime(item.acfTimeUpdated) : '';
      const instTime = formatTime(item.installedAtUtc);
      const sizeText = formatBytes(item.totalSizeBytes);
      setModal(
        `<span style="color:var(--workshop)">${ICONS.eye}</span>`,
        getDisplayTitle(item),
        `<div class="modal-meta">
           <span>工坊 ID：<code>${esc(item.workshopId)}</code></span>
           <span>类型：${esc(getKindLabel(item))}</span>
           ${isHybridItem(item) ? `<span class="pill pill-hybrid">${ICONS.layers} 官方+插件混合</span>` : (isPureBepInExItem(item) ? `<span class="pill pill-bepinex">${ICONS.plug} BepInEx 插件</span>` : '')}
           ${sizeText !== '—' ? `<span>体积：${esc(sizeText)}</span>` : ''}
           ${acfTime ? `<span>工坊更新：${esc(acfTime)}</span>` : ''}
           ${instTime ? `<span>上次同步：${esc(instTime)}</span>` : ''}
           ${Array.isArray(item.tags) && item.tags.length > 0 ? `<span>标签：${esc(item.tags.join('、'))}</span>` : ''}
         </div>
         ${riskBoxes.join('')}
         ${item.hasCompanionOfficialMod ? `<div class="modal-risk-box modal-info-box"><div class="risk-head">${ICONS.layers} 官方+插件混合说明</div><div class="risk-item-detail">此条目同时包含 <code>BepInEx/</code> 插件与配套的 <code>Mods/</code> 官方模型资源包，同步时会一并安装并登记台账，卸载时一起清理；根目录的脚本与说明文件已自动忽略。</div></div>` : (item.hasOfficialManifest && item.status !== 'Official' ? `<div class="modal-risk-box modal-info-box"><div class="risk-head">${ICONS.layers} 官方+插件混合说明</div><div class="risk-item-detail">根目录的 <code>mod.json</code> 及官方模型/贴图资源已由游戏直接从 Steam 工坊加载；本工具仅同步下方 <code>BepInEx/</code> 插件文件，不会向游戏根目录复制官方资源。</div></div>` : '')}
         <div><div class="modal-sec-title">文件映射与保护明细</div><div class="file-list">${rows.join('') || '<div class="file-row"><span class="file-path">无映射文件记录</span></div>'}</div></div>
         <div><div class="modal-sec-title">包内说明（README / 说明.txt）</div><div class="readme-box">${esc(item.readmeText || '作者未附说明文件。')}</div></div>`,
        `${item.status !== 'Orphaned' ? `<button type="button" class="btn" id="mOpenDir">${ICONS.folder} 打开工坊原目录</button>` : ''}
         <button type="button" class="btn" id="mOpenSteam">${ICONS.ext} 工坊主页</button>
         <button type="button" class="btn btn-primary" id="mClose">关闭</button>`
      );
      const openDir = document.getElementById('mOpenDir');
      if (openDir) openDir.onclick = () => rpc.openPath('workshopItem', item.workshopId).catch((err) => onShowToast(err.message));
      document.getElementById('mOpenSteam').onclick = () => rpc.openPath('workshopItemPage', item.workshopId).catch((err) => onShowToast(err.message));
      document.getElementById('mClose').onclick = close;
    }

    function isCollisionResolved(col, decisions) {
      return (col.workshopIds || []).filter((id) => (decisions[id] || 'Overwrite') === 'Overwrite').length <= 1;
    }

    function canConfirmSync(plan, decisions) {
      for (const it of plan.items || []) {
        if (Array.isArray(it.conflicts) && it.conflicts.length > 0 && decisions[it.workshopId] !== 'Overwrite' && decisions[it.workshopId] !== 'Skip') return false;
      }
      return (plan.intraBatchCollisions || []).every((col) => isCollisionResolved(col, decisions));
    }

    function openSync({ includeBase, workshopIds, baseVersion }) {
      if (locked) return;
      activeMode = 'sync';
      const mySeq = ++seq, decisions = {};
      showLoading(`<span style="color:var(--accent)">${ICONS.refresh}</span>`, '正在计算同步计划与冲突检查…', '正在扫描目标目录冲突与同批碰撞…');
      rpc.previewSync(includeBase, workshopIds).then((plan) => {
        if (mySeq === seq && activeMode === 'sync') renderSyncConfirm(plan, baseVersion, includeBase, workshopIds, decisions, mySeq);
      }).catch((err) => {
        if (mySeq === seq && activeMode === 'sync') showError('无法生成同步计划', '预览失败', err.message || '预览异常。');
      });
    }

    function renderSyncConfirm(plan, baseVersion, includeBase, workshopIds, decisions, mySeq) {
      const items = Array.isArray(plan.items) ? plan.items : [];
      const titleMap = new Map(items.map((it) => [it.workshopId, it.title || it.workshopId]));
      const collisions = Array.isArray(plan.intraBatchCollisions) ? plan.intraBatchCollisions : [];
      const conflictItems = items.filter((it) => Array.isArray(it.conflicts) && it.conflicts.length > 0);
      const totalCount = items.length + (plan.includeBase ? 1 : 0);

      const summaryRows = [];
      if (plan.includeBase) summaryRows.push(`<div class="file-row"><span class="file-path">[基座] BepInEx 框架基座 ${baseVersion ? 'v' + esc(baseVersion) : ''}</span><span class="file-tag ft-install">优先写入</span></div>`);
      items.forEach((it) => {
        const sc = (it.strippedBaseFiles || []).length;
        const hybridText = it.hasCompanionOfficialMod ? ' · 混合(含配套Mods)' : (it.hasOfficialManifest ? ' · 混合(仅插件)' : '');
        const tag = decisions[it.workshopId] === 'Skip'
          ? '<span class="file-tag ft-muted">将跳过</span>'
          : `<span class="file-tag ft-install">${(it.files || []).length} 个文件${hybridText}${sc > 0 ? ' · 剥离基座 ' + sc : ''}</span>`;
        summaryRows.push(`<div class="file-row"><span class="file-path">${it.isUpdate ? '[更新] ' : '[安装] '}${esc(it.title || it.workshopId)}</span>${tag}</div>`);
      });

      const risks = [];
      if (plan.hasMissingBaseRisk) risks.push(`<div class="modal-risk-box modal-danger-box"><div class="risk-head">${ICONS.alert} 风险提醒：当前未安装/未修复 BepInEx 基座</div><div class="risk-item-detail">你未勾选内置基座，继续同步仅会把插件 DLL 复制进目录，进游戏时不会加载。</div></div>`);
      if (plan.hasPatcherRisk) risks.push(`<div class="modal-risk-box modal-danger-box"><div class="risk-head">${ICONS.alert} 安全提醒：包含底层 patchers 补丁</div><div class="risk-item-detail">以下条目包含 <code>BepInEx/patchers</code> 底层补丁，具有更高执行权限，请确认来源可信：${items.filter((i) => i.hasPatchers).map((i) => esc(i.title || i.workshopId)).join('、')}</div></div>`);

      const colHtml = collisions.length === 0 ? '' : `<div class="modal-risk-box modal-warn-box">
        <div class="risk-head">${ICONS.alert} 同批碰撞（${collisions.length} 组）— 请选择保留哪一条或全组跳过</div>
        ${collisions.map((col, gIdx) => {
          const ids = col.workshopIds || [];
          const resolved = isCollisionResolved(col, decisions);
          const allSkipped = ids.length > 0 && ids.every((id) => decisions[id] === 'Skip');
          const status = !resolved ? '待选择：多条同时覆盖' : allSkipped ? '已选择：全组跳过' : '已解决';
          return `<div class="risk-item"><div class="risk-item-title">${esc(col.reason || col.collisionKey)} <span class="file-tag ${resolved ? 'ft-install' : 'ft-conflict'}">${status}</span></div>
            <div class="radio-row">${ids.map((id) => {
              const active = decisions[id] === 'Overwrite' && ids.every((o) => o === id || decisions[o] === 'Skip');
              return `<button type="button" class="choice-pill ${active ? 'active' : ''}" data-gidx="${gIdx}" data-pick="${esc(id)}" aria-pressed="${active}">仅安装：${esc(titleMap.get(id) || id)}</button>`;
            }).join('')}<button type="button" class="choice-pill ${allSkipped ? 'active' : ''}" data-gidx="${gIdx}" data-pick="__skip_all__" aria-pressed="${allSkipped}">全组跳过</button></div></div>`;
        }).join('')}</div>`;

      const cftHtml = conflictItems.length === 0 ? '' : `<div class="modal-risk-box modal-warn-box">
        <div class="risk-head">${ICONS.alert} 检测到 ${conflictItems.length} 条冲突项 — 请亲自决定覆盖或跳过</div>
        ${conflictItems.map((it) => {
          const dec = decisions[it.workshopId] || '';
          const details = it.conflicts.map((c) => `<div>• [${esc(CONFLICT_LABELS[c.kind] || c.kind)}] ${esc(c.reason || c.targetRelPath)}</div>`).join('');
          return `<div class="risk-item"><div class="risk-item-title">${esc(it.title || it.workshopId)} <span class="file-tag ${dec ? 'ft-install' : 'ft-conflict'}">${dec === 'Overwrite' ? '覆盖整条' : dec === 'Skip' ? '跳过整条' : '待选择'}</span></div>
            <div class="risk-item-detail">${details}</div>
            <div class="radio-row">
              <button type="button" class="choice-pill ${dec === 'Overwrite' ? 'active-danger' : ''}" data-cid="${esc(it.workshopId)}" data-dec="Overwrite" aria-pressed="${dec === 'Overwrite'}">覆盖安装整条</button>
              <button type="button" class="choice-pill ${dec === 'Skip' ? 'active' : ''}" data-cid="${esc(it.workshopId)}" data-dec="Skip" aria-pressed="${dec === 'Skip'}">跳过整条</button>
            </div></div>`;
        }).join('')}</div>`;

      const ready = canConfirmSync(plan, decisions);
      setModal(
        `<span style="color:var(--accent)">${ICONS.download}</span>`,
        `确认同步安装（共 ${totalCount} 项）`,
        `<p class="modal-note">将按顺序写入游戏目录（如有基座则优先落地），个人 <code>.cfg</code> 配置会自动保留。</p>
         <div class="file-list sans">${summaryRows.join('') || '<div class="file-row"><span class="file-path">无可同步条目</span></div>'}</div>
         ${risks.join('')}${colHtml}${cftHtml}`,
        `<button type="button" class="btn" id="mCancel">返回</button>
         <button type="button" class="btn btn-primary" id="mExec" ${ready && totalCount > 0 ? '' : 'disabled'}>${ICONS.download} ${ready ? '确认开始同步' : '请先处理全部冲突'}</button>`
      );

      const rerender = () => renderSyncConfirm(plan, baseVersion, includeBase, workshopIds, decisions, mySeq);
      bodyEl.querySelectorAll('[data-gidx]').forEach((btn) => {
        btn.onclick = () => {
          const col = collisions[Number(btn.dataset.gidx)], pick = btn.dataset.pick;
          (col.workshopIds || []).forEach((id) => { decisions[id] = pick === '__skip_all__' ? 'Skip' : (id === pick ? 'Overwrite' : 'Skip'); });
          rerender();
        };
      });
      bodyEl.querySelectorAll('[data-cid]').forEach((btn) => {
        btn.onclick = () => { decisions[btn.dataset.cid] = btn.dataset.dec; rerender(); };
      });
      document.getElementById('mCancel').onclick = close;
      document.getElementById('mExec').onclick = () => {
        setBusy(true);
        renderProgressShell('正在同步工坊 MOD…', '正在校验环境与冲突决策…');
        rpc.executeSync(includeBase, workshopIds, { ...decisions }).then((res) => {
          setBusy(false);
          if (mySeq !== seq || activeMode !== 'sync') return;
          if (!res || !res.success) return showError('同步失败', '未完成同步', (res && res.errorMessage) || '同步失败。', rerender);
          const parts = [];
          if (res.baseInstalled) parts.push('基座已就绪');
          if (res.installedCount) parts.push(`新安装 ${res.installedCount}`);
          if (res.updatedCount) parts.push(`已更新 ${res.updatedCount}`);
          if (res.skippedCount) parts.push(`已跳过 ${res.skippedCount}`);
          showDone('同步完成', '全部操作已成功完成', `${parts.join(' · ') || '已完成'}。重启游戏即可生效。`, res.warnings, '工坊同步完成');
        }).catch((err) => {
          setBusy(false);
          if (mySeq === seq && activeMode === 'sync') showError('同步失败', '未完成同步', err.message || '同步执行异常。', rerender);
        });
      };
    }

    function openUninstall(workshopIds) {
      if (locked) return;
      activeMode = 'uninstall';
      const mySeq = ++seq, modifiedDecisions = {};
      showLoading(`<span style="color:var(--danger)">${ICONS.trash}</span>`, '正在检查台账与文件哈希…', '正在核对将要删除的文件…');
      rpc.previewUninstall(workshopIds).then((plan) => {
        if (mySeq !== seq || activeMode !== 'uninstall') return;
        if (!Array.isArray(plan && plan.items) || plan.items.length === 0) {
          setModal(`<span style="color:var(--official)">${ICONS.alert}</span>`, '无可卸载记录', '<p class="modal-note">本地工坊台账中未找到对应条目记录，可能已被清理。</p>', '<button type="button" class="btn btn-primary" id="mClose">关闭</button>');
          document.getElementById('mClose').onclick = close;
          return;
        }
        renderUninstallConfirm(plan, workshopIds, modifiedDecisions, mySeq);
      }).catch((err) => {
        if (mySeq === seq && activeMode === 'uninstall') showError('预览卸载失败', '检查失败', err.message || '检查异常。');
      });
    }

    function renderUninstallConfirm(plan, workshopIds, modifiedDecisions, mySeq) {
      const items = plan.items || [];
      const hasOrphan = items.some((it) => it.isOrphaned);
      const modifiedItems = items.filter((it) => it.hasExternallyModifiedFiles);
      const ready = modifiedItems.every((it) => modifiedDecisions[it.workshopId] === 'KeepFileDetachLedger' || modifiedDecisions[it.workshopId] === 'Delete');

      const filesHtml = items.map((it) => {
        const rows = (it.files || []).map((f) => {
          const [tagCls, tagText] = !f.existsOnDisk ? ['ft-muted', '磁盘已不存在']
            : f.isExternallyModified ? ['ft-conflict', '曾被外部修改']
              : f.isDisabledCopy ? ['ft-delete', '已停用副本 .disabled'] : ['ft-delete', '将被删除'];
          return `<div class="file-row"><span class="file-path">${esc(f.relPath)}</span><span class="file-tag ${tagCls}">${tagText}</span></div>`;
        }).join('');
        return `<div class="modal-sec-title">${esc(it.title || it.workshopId)}</div><div class="file-list">${rows || '<div class="file-row"><span class="file-path">无非配置文件记录</span></div>'}</div>`;
      }).join('');

      const modHtml = modifiedItems.length === 0 ? '' : `<div class="modal-risk-box modal-warn-box">
        <div class="risk-head">${ICONS.alert} 检测到文件曾被 ModCenter 或外部修改/更新过</div>
        ${modifiedItems.map((it) => {
          const dec = modifiedDecisions[it.workshopId] || '';
          const modPaths = (it.files || []).filter((f) => f.isExternallyModified).map((f) => `<code>${esc(f.relPath)}</code>`).join('、');
          return `<div class="risk-item"><div class="risk-item-title">${esc(it.title || it.workshopId)} <span class="file-tag ${dec ? 'ft-install' : 'ft-conflict'}">${dec === 'KeepFileDetachLedger' ? '保留文件仅移台账' : dec === 'Delete' ? '仍要删除' : '待选择'}</span></div>
            <div class="risk-item-detail">受影响文件：${modPaths}</div>
            <div class="radio-row">
              <button type="button" class="choice-pill ${dec === 'KeepFileDetachLedger' ? 'active' : ''}" data-mid="${esc(it.workshopId)}" data-mdec="KeepFileDetachLedger" aria-pressed="${dec === 'KeepFileDetachLedger'}">保留磁盘文件（仅移除工坊台账）</button>
              <button type="button" class="choice-pill ${dec === 'Delete' ? 'active-danger' : ''}" data-mid="${esc(it.workshopId)}" data-mdec="Delete" aria-pressed="${dec === 'Delete'}">仍要删除磁盘文件</button>
            </div></div>`;
        }).join('')}</div>`;

      setModal(
        `<span style="color:var(--danger)">${ICONS.trash}</span>`,
        hasOrphan ? '清理已取关插件残留' : '确认卸载此工坊插件',
        `<p class="modal-note">仅移除以下台账记录的非配置文件；你的游戏存档、个人 <code>.cfg</code> 配置、BepInEx 基座及其他 MOD 均会原样保留。</p>${filesHtml}${modHtml}`,
        `<button type="button" class="btn" id="mCancel">取消</button>
         <button type="button" class="btn btn-danger" id="mExecDel" ${ready ? '' : 'disabled'}>${ICONS.trash} ${ready ? (hasOrphan ? '确认清理' : '确认卸载') : '请先选择修改文件处理方式'}</button>`
      );

      const rerender = () => renderUninstallConfirm(plan, workshopIds, modifiedDecisions, mySeq);
      bodyEl.querySelectorAll('[data-mid]').forEach((btn) => {
        btn.onclick = () => { modifiedDecisions[btn.dataset.mid] = btn.dataset.mdec; rerender(); };
      });
      document.getElementById('mCancel').onclick = close;
      document.getElementById('mExecDel').onclick = () => {
        setBusy(true);
        renderProgressShell(hasOrphan ? '正在清理残留文件…' : '正在卸载工坊插件…', '正在核对哈希并执行清理…');
        rpc.executeUninstall(workshopIds, { ...modifiedDecisions }).then((res) => {
          setBusy(false);
          if (mySeq !== seq || activeMode !== 'uninstall') return;
          if (!res || !res.success) return showError('卸载失败', '未完成操作', (res && res.errorMessage) || '卸载失败。', rerender);
          const parts = [];
          if (res.uninstalledCount) parts.push(`已卸载 ${res.uninstalledCount}`);
          if (res.detachedCount) parts.push(`已保留文件并移除台账 ${res.detachedCount}`);
          showDone('操作完成', '清理完成', `${parts.join(' · ') || '已完成'}，个人配置与存档已保留。`, res.warnings, '已完成卸载 / 清理');
        }).catch((err) => {
          setBusy(false);
          if (mySeq === seq && activeMode === 'uninstall') showError('卸载失败', '未完成操作', err.message || '卸载执行异常。', rerender);
        });
      };
    }

    scrim.addEventListener('click', (e) => { if (e.target === scrim && !locked) close(); });

    return { openCoverPreview, openInspect, openInspectBase, openSync, openUninstall, handleProgress, close, isLocked: () => locked, isOpen: () => isOpen };
  }

  window.WSModals = { createModalController };
})();
