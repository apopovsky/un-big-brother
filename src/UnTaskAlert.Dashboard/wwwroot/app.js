const state = {
  config: null,
  overview: null,
  boardItems: [],
  prs: [],
  backlogItems: [],
  backlogFilter: 'available',
  backlogTag: null,
  closingTask: null,
  creatingForParent: null
};

const $ = (id) => document.getElementById(id);

function escapeHtml(text) {
  return String(text ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

function fmtHours(val) {
  return `${Number(val || 0).toFixed(2).replace(/\.00$/, '').replace(/(\.\d)0$/, '$1')}h`;
}

function showError(msg) {
  const el = $('errorBanner');
  el.textContent = msg;
  el.classList.remove('hidden');
}

function clearError() {
  $('errorBanner').classList.add('hidden');
}

function showToast(msg) {
  const el = $('toastBanner');
  el.textContent = msg;
  el.classList.remove('hidden');
  setTimeout(() => el.classList.add('hidden'), 4000);
}

async function api(url, options = {}) {
  const res = await fetch(url, {
    headers: { 'Content-Type': 'application/json' },
    ...options
  });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) {
    throw new Error(data.error || data.message || `Error HTTP ${res.status}`);
  }
  return data;
}

function extractAreaLeaf(areaPath) {
  if (!areaPath) return '';
  const parts = areaPath.split('\\').filter(Boolean);
  return parts.length > 1 ? parts[parts.length - 1] : '';
}

function buildSuggestedTaskTitle(parent) {
  const prefix = (parent.workItemType || '').toLowerCase() === 'bug' ? 'Bug' : 'US';
  const area = extractAreaLeaf(parent.areaPath);
  let title = (parent.title || '').trim();
  if (area) {
    const rx = new RegExp(`^\\[${area.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}\\]\\s*[-–:]?\\s*`, 'i');
    title = title.replace(rx, '');
  }
  return area ? `${prefix} ${parent.id} - ${area} - ${title}` : `${prefix} ${parent.id} - ${title}`;
}

async function loadAll() {
  clearError();
  try {
    state.config = await api('/api/config');
    $('userSubtitle').textContent = state.config.isConfigured
      ? `${state.config.userEmail} · ${state.config.defaultProject || 'ADO'} (${state.config.defaultTeam || 'Team'})`
      : '⚠️ Falta configurar AzureDevOpsAddress / PAT / UserEmail en appsettings.Development.json';

    if (!state.config.isConfigured) {
      showError('Configurá Dashboard:UserEmail y tu PAT en src/UnTaskAlert.Dashboard/appsettings.Development.json (o en src/UnTaskAlert/local.settings.json) y recargá.');
      return;
    }

    await Promise.all([loadOverview(), loadBoardItems(), loadPrs(), loadBacklog()]);
  } catch (err) {
    showError(err.message);
  }
}

async function loadOverview() {
  const off = Number($('timeOffInput').value || 0);
  state.overview = await api(`/api/overview?timeOffHours=${encodeURIComponent(off)}`);
  renderOverview();
}

function renderOverview() {
  const ov = state.overview;
  if (!ov) return;

  const active = ov.activeTasks || [];
  const badge = $('activeCountBadge');
  badge.textContent = `${active.length}`;
  badge.className = `badge ${active.length === 1 ? 'badge-ok' : active.length > 1 ? 'badge-danger' : 'badge-warn'}`;

  const container = $('activeTasksContainer');
  if (active.length === 0) {
    container.innerHTML = `<div class="muted">⚠️ No tenés ninguna tarea en estado <code>Active</code>. Activá una abajo o creá una desde Mi Trabajo / Backlog.</div>`;
  } else {
    container.innerHTML = active.map((t, idx) => `
      <div class="active-row ${active.length > 1 && idx === 0 ? 'warn' : ''}">
        <div>
          <div>
            <a href="${escapeHtml(t.webUrl)}" target="_blank"><b>#${t.id}</b></a>
            ${escapeHtml(t.title)}
            ${active.length > 1 && idx === 0 ? '<span class="badge badge-warn">⏳ Más vieja</span>' : ''}
          </div>
          <div class="muted mono">
            Tiempo activo: <b>${fmtHours(t.activeHours)}</b>
            ${t.parentId ? ` · Padre #${t.parentId}` : ''}
          </div>
        </div>
        <button class="btn btn-success btn-sm" data-close-task="${t.id}">✅ Cerrar</button>
      </div>
    `).join('');

    container.querySelectorAll('[data-close-task]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const id = Number(btn.dataset.closeTask);
        const task = active.find((x) => x.id === id);
        if (task) openCloseModal(task);
      });
    });
  }

  const newTasks = ov.newTasks || [];
  const strip = $('newTasksStrip');
  if (newTasks.length === 0) {
    strip.classList.add('hidden');
  } else {
    strip.classList.remove('hidden');
    strip.innerHTML = `<span class="muted">Pendientes (New):</span>` + newTasks.slice(0, 6).map((t) => `
      <button class="btn btn-chip" data-activate-task="${t.id}" title="Activar #${t.id} y su padre si está New">
        ▶️ #${t.id} ${escapeHtml(t.title.slice(0, 32))}${t.title.length > 32 ? '…' : ''}
      </button>
    `).join('');

    strip.querySelectorAll('[data-activate-task]').forEach((btn) => {
      btn.addEventListener('click', () => activateTask(Number(btn.dataset.activateTask)));
    });
  }

  const dp = ov.dailyProgress;
  if (dp) {
    const pct = dp.effectiveTargetHours > 0
      ? Math.min(100, Math.round((dp.completedHours / dp.effectiveTargetHours) * 100))
      : 100;
    $('dailyTargetLabel').textContent = `${fmtHours(dp.completedHours)} / ${fmtHours(dp.effectiveTargetHours)}`;
    $('dailyProgressFill').style.width = `${pct}%`;
    $('dailyProgressMeta').textContent = dp.remainingHours <= 0.01
      ? '🎉 ¡Objetivo diario completado!'
      : `Faltan ${fmtHours(dp.remainingHours)} para completar ${fmtHours(dp.effectiveTargetHours)} hoy.`;
  }
}

async function loadBoardItems() {
  state.boardItems = await api('/api/board-items');
  $('boardCount').textContent = state.boardItems.length;
  renderBoardItems();
}

function renderBoardItems() {
  const q = ($('boardSearch').value || '').trim().toLowerCase();
  const filtered = state.boardItems.filter((item) => {
    if (!q) return true;
    return `${item.id} ${item.title} ${item.iterationPath} ${item.boardColumn} ${(item.tags || []).join(' ')}`
      .toLowerCase()
      .includes(q);
  });

  const container = $('boardContainer');
  if (filtered.length === 0) {
    container.innerHTML = `<div class="muted">No se encontraron User Stories o Bugs asignados.</div>`;
    return;
  }

  const currentRel = (state.config?.currentRelease || '').trim();

  container.innerHTML = filtered.map((item) => {
    const isBug = (item.workItemType || '').toLowerCase() === 'bug';
    const releaseLeaf = (item.iterationPath || '').split('\\').pop() || '';
    const isFutureRelease = currentRel && releaseLeaf && !releaseLeaf.toLowerCase().includes(currentRel.toLowerCase());
    const col = item.boardColumn || item.state;

    const childrenHtml = (item.children || []).map((c) => `
      <div class="child-item">
        <div>
          <a href="${escapeHtml(c.webUrl)}" target="_blank">#${c.id}</a>
          <span>${escapeHtml(c.title)}</span>
          <span class="badge ${c.state === 'Active' ? 'badge-ok' : c.state === 'Closed' ? '' : 'badge-info'}">${escapeHtml(c.state)}</span>
        </div>
        <div>
          ${c.state === 'New' ? `<button class="btn btn-secondary btn-sm" data-activate-task="${c.id}">▶️</button>` : ''}
          ${c.state === 'Active' ? `<button class="btn btn-success btn-sm" data-close-child="${c.id}">✅</button>` : ''}
        </div>
      </div>
    `).join('');

    return `
      <article class="work-card">
        <div class="work-card-top">
          <div class="work-title">
            ${isBug ? '🐞' : '📘'}
            <a href="${escapeHtml(item.webUrl)}" target="_blank">#${item.id}</a>
            ${escapeHtml(item.title)}
          </div>
        </div>
        <div class="badges">
          <span class="badge badge-info">${escapeHtml(col)}</span>
          ${releaseLeaf ? `<span class="badge ${isFutureRelease ? 'badge-warn' : ''}">${escapeHtml(releaseLeaf)}</span>` : ''}
          ${(item.linkedPullRequestIds || []).map((pid) => `<span class="badge badge-ok">PR #${pid}</span>`).join('')}
          ${(item.tags || []).slice(0, 3).map((tag) => `<span class="badge">${escapeHtml(tag)}</span>`).join('')}
        </div>
        ${childrenHtml ? `<div class="child-list">${childrenHtml}</div>` : ''}
        <div class="card-actions">
          <button class="btn btn-primary btn-sm" data-new-child="${item.id}">➕ Task hija</button>
          ${col.toLowerCase() !== 'ready for qa'
            ? `<button class="btn btn-secondary btn-sm" data-move-qa="${item.id}" data-release="${escapeHtml(releaseLeaf)}">🚀 Ready for QA</button>`
            : ''}
        </div>
      </article>
    `;
  }).join('');

  container.querySelectorAll('[data-new-child]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const parent = state.boardItems.find((x) => x.id === Number(btn.dataset.newChild));
      if (parent) openCreateTaskModal(parent, false);
    });
  });

  container.querySelectorAll('[data-activate-task]').forEach((btn) => {
    btn.addEventListener('click', () => activateTask(Number(btn.dataset.activateTask)));
  });

  container.querySelectorAll('[data-close-child]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const id = Number(btn.dataset.closeChild);
      const activeMatch = (state.overview?.activeTasks || []).find((t) => t.id === id);
      openCloseModal(activeMatch || { id, title: `Task #${id}`, activeHours: 1 });
    });
  });

  container.querySelectorAll('[data-move-qa]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      const id = Number(btn.dataset.moveQa);
      const rel = btn.dataset.release || '';
      if (currentRel && rel && !rel.toLowerCase().includes(currentRel.toLowerCase())) {
        if (!confirm(`⚠️ Este ítem pertenece a '${rel}' (release actual configurado: '${currentRel}'). ¿Igual querés mover #${id} a Ready for QA?`)) {
          return;
        }
      }
      try {
        const res = await api('/api/board/move', {
          method: 'POST',
          body: JSON.stringify({ workItemId: id, targetColumn: 'Ready for QA' })
        });
        showToast(res.message || `Movido #${id} a Ready for QA`);
        await loadBoardItems();
      } catch (err) {
        showError(err.message);
      }
    });
  });
}

async function loadPrs() {
  state.prs = await api('/api/pull-requests?includeReviewing=true');
  $('prCount').textContent = state.prs.length;
  renderPrs();
}

function renderPrRow(pr) {
  const badges = [];
  if (pr.isDraft) badges.push('<span class="badge">📝 Draft</span>');
  if (pr.hasMergeConflicts) badges.push('<span class="badge badge-danger">⚠️ Conflicts</span>');
  if (pr.approvalStatus === 1) badges.push(`<span class="badge badge-ok">✅ Approved (${pr.approvedCount}/${Math.max(1, pr.reviewerCount)})</span>`);
  else if (pr.approvalStatus === 3) badges.push('<span class="badge badge-danger">❌ Rejected</span>');
  else if (pr.approvalStatus === 2) badges.push('<span class="badge badge-warn">🟠 Waiting for author</span>');
  else badges.push(`<span class="badge badge-warn">⏳ Pending (${pr.approvedCount}/${pr.reviewerCount})</span>`);

  if (pr.sonarCommentsCount > 0) badges.push(`<span class="badge badge-danger">🔍 Sonar: ${pr.sonarCommentsCount}</span>`);
  if (pr.copilotCommentsCount > 0) badges.push(`<span class="badge badge-warn">🤖 Copilot: ${pr.copilotCommentsCount}</span>`);
  if (pr.humanCommentsCount > 0) badges.push(`<span class="badge badge-info">💬 Comments: ${pr.humanCommentsCount}</span>`);

  return `
    <div class="pr-row">
      <div>
        <div>
          <a href="${escapeHtml(pr.webUrl)}" target="_blank"><b>PR #${pr.id}</b></a>
          ${escapeHtml(pr.title)}
        </div>
        <div class="muted mono">${escapeHtml(pr.project)}/${escapeHtml(pr.repository)}</div>
        <div class="badges" style="margin-top:0.35rem">${badges.join('')}</div>
      </div>
      <a class="btn btn-secondary btn-sm" href="${escapeHtml(pr.webUrl)}" target="_blank">Abrir ↗</a>
    </div>
  `;
}

function renderPrs() {
  const myPrs = state.prs.filter((p) => p.isCreatedByMe);
  const reviewPrs = state.prs.filter((p) => !p.isCreatedByMe && p.isAssignedToMeAsReviewer);

  const approved = myPrs.filter((p) => p.approvalStatus === 1);
  const pending = myPrs.filter((p) => p.approvalStatus !== 1);

  const parts = [];
  if (approved.length > 0) {
    parts.push(`<div class="pr-group"><h3>🟢 Aprobados sin mergear (${approved.length})</h3><div class="stack">${approved.map(renderPrRow).join('')}</div></div>`);
  }
  if (pending.length > 0) {
    parts.push(`<div class="pr-group"><h3>🟡 Pendientes de aprobación (${pending.length})</h3><div class="stack">${pending.map(renderPrRow).join('')}</div></div>`);
  }
  if (reviewPrs.length > 0) {
    parts.push(`<div class="pr-group"><h3>👀 Pendientes de mi review (${reviewPrs.length})</h3><div class="stack">${reviewPrs.map(renderPrRow).join('')}</div></div>`);
  }

  $('prsContainer').innerHTML = parts.length > 0
    ? parts.join('')
    : '<div class="muted">No hay Pull Requests activos.</div>';
}

async function loadBacklog() {
  try {
    state.backlogItems = await api('/api/backlog');
    $('backlogCount').textContent = state.backlogItems.length;
    renderBacklogTags();
    renderBacklog();
  } catch (err) {
    $('backlogContainer').innerHTML = `<div class="muted" style="padding:1rem">No se pudo cargar la Shared Query (${escapeHtml(err.message)}).</div>`;
  }
}

function renderBacklogTags() {
  const counts = new Map();
  for (const item of state.backlogItems) {
    for (const tag of item.tags || []) {
      counts.set(tag, (counts.get(tag) || 0) + 1);
    }
  }
  const topTags = [...counts.entries()].sort((a, b) => b[1] - a[1]).slice(0, 12);
  const bar = $('backlogTagChips');
  bar.innerHTML = `<button class="btn btn-chip ${!state.backlogTag ? 'active' : ''}" data-tag="">Todos los tags</button>` +
    topTags.map(([tag, count]) => `
      <button class="btn btn-chip ${state.backlogTag === tag ? 'active' : ''}" data-tag="${escapeHtml(tag)}">
        ${escapeHtml(tag)} (${count})
      </button>
    `).join('');

  bar.querySelectorAll('[data-tag]').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.backlogTag = btn.dataset.tag || null;
      renderBacklogTags();
      renderBacklog();
    });
  });
}

function renderBacklog() {
  const q = ($('backlogSearch').value || '').trim().toLowerCase();
  const me = (state.config?.userEmail || '').toLowerCase();

  const filtered = state.backlogItems.filter((item) => {
    const isUnassigned = !item.assignedTo && !item.assignedToEmail;
    const isMine = (item.assignedToEmail || '').toLowerCase() === me;

    if (state.backlogFilter === 'available' && !isUnassigned) return false;
    if (state.backlogFilter === 'mine' && !isMine) return false;
    if (state.backlogTag && !(item.tags || []).includes(state.backlogTag)) return false;

    if (q) {
      const hay = `${item.id} ${item.title} ${item.areaPath} ${item.iterationPath} ${(item.tags || []).join(' ')} ${item.assignedTo || ''}`.toLowerCase();
      if (!hay.includes(q)) return false;
    }
    return true;
  });

  if (filtered.length === 0) {
    $('backlogContainer').innerHTML = `<div class="muted" style="padding:1rem">No hay ítems que coincidan con el filtro actual.</div>`;
    return;
  }

  $('backlogContainer').innerHTML = `
    <table>
      <thead>
        <tr>
          <th>ID</th>
          <th>Tipo</th>
          <th>Título</th>
          <th>Tags / Área</th>
          <th>Asignado</th>
          <th>Acciones</th>
        </tr>
      </thead>
      <tbody>
        ${filtered.map((item) => {
          const isUnassigned = !item.assignedTo && !item.assignedToEmail;
          return `
            <tr>
              <td class="mono"><a href="${escapeHtml(item.webUrl)}" target="_blank">#${item.id}</a></td>
              <td>${item.workItemType === 'Bug' ? '🐞 Bug' : '📘 Story'}</td>
              <td>${escapeHtml(item.title)}</td>
              <td>
                <div class="badges">
                  ${extractAreaLeaf(item.areaPath) ? `<span class="badge badge-info">${escapeHtml(extractAreaLeaf(item.areaPath))}</span>` : ''}
                  ${(item.tags || []).map((t) => `<span class="badge">${escapeHtml(t)}</span>`).join('')}
                </div>
              </td>
              <td>${isUnassigned ? '<span class="badge badge-ok">Libre</span>' : escapeHtml(item.assignedTo || item.assignedToEmail)}</td>
              <td>
                <div style="display:flex;gap:0.35rem;flex-wrap:wrap">
                  ${isUnassigned
                    ? `<button class="btn btn-primary btn-sm" data-take-item="${item.id}">✋ Tomar + Task</button>`
                    : `<button class="btn btn-secondary btn-sm" data-add-task="${item.id}">➕ Task</button>`}
                </div>
              </td>
            </tr>
          `;
        }).join('')}
      </tbody>
    </table>
  `;

  $('backlogContainer').querySelectorAll('[data-take-item]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const item = state.backlogItems.find((x) => x.id === Number(btn.dataset.takeItem));
      if (item) openCreateTaskModal(item, true);
    });
  });

  $('backlogContainer').querySelectorAll('[data-add-task]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const item = state.backlogItems.find((x) => x.id === Number(btn.dataset.addTask));
      if (item) openCreateTaskModal(item, false);
    });
  });
}

function openCloseModal(task) {
  state.closingTask = task;
  const raw = Number(task.activeHours || 0);
  const down = Math.max(0.25, Math.floor(raw * 4) / 4);
  let up = Math.max(0.25, Math.ceil(raw * 4) / 4);
  if (Math.abs(up - down) < 0.001) up = down + 0.25;

  const dp = state.overview?.dailyProgress;
  const rem = dp && dp.remainingHours >= 0.25 ? Math.round(dp.remainingHours * 4) / 4 : null;

  $('closeTaskTitle').textContent = `#${task.id} — ${task.title}`;
  $('closeTaskStats').innerHTML = `
    Tiempo activo real: <b>${fmtHours(raw)}</b><br/>
    Completado hoy: <b>${fmtHours(dp?.completedHours || 0)}</b> / <b>${fmtHours(dp?.effectiveTargetHours || 8)}</b>
    (faltan <b>${fmtHours(dp?.remainingHours || 0)}</b>)
  `;

  const btns = [
    `<button type="button" class="btn btn-chip" data-pick-hours="${down}">⬇ ${fmtHours(down)}</button>`,
    `<button type="button" class="btn btn-chip" data-pick-hours="${up}">⬆ ${fmtHours(up)}</button>`
  ];
  if (rem && Math.abs(rem - down) > 0.01 && Math.abs(rem - up) > 0.01) {
    btns.push(`<button type="button" class="btn btn-primary btn-sm" data-pick-hours="${rem}">🎯 ${fmtHours(rem)} (completa ${fmtHours(dp.effectiveTargetHours)})</button>`);
  }

  $('closeQuickButtons').innerHTML = btns.join('');
  $('closeQuickButtons').querySelectorAll('[data-pick-hours]').forEach((b) => {
    b.addEventListener('click', () => { $('closeHoursInput').value = b.dataset.pickHours; });
  });

  $('closeHoursInput').value = Math.max(0.25, Math.round(raw * 4) / 4);
  $('closeDialog').showModal();
}

function openCreateTaskModal(parent, isUnassigned) {
  state.creatingForParent = parent;
  $('createParentLabel').textContent = `${parent.workItemType} #${parent.id} — ${parent.title}`;
  $('taskTitleInput').value = buildSuggestedTaskTitle(parent);
  $('taskEstimateInput').value = 2;
  $('assignParentCheckbox').checked = Boolean(isUnassigned);
  $('assignParentRow').classList.toggle('hidden', !isUnassigned);
  $('activateTaskCheckbox').checked = true;
  $('activateParentCheckbox').checked = true;
  $('createTaskDialog').showModal();
}

async function activateTask(workItemId) {
  try {
    await api('/api/tasks/activate', {
      method: 'POST',
      body: JSON.stringify({ workItemId, alsoActivateParent: true })
    });
    showToast(`▶️ Tarea #${workItemId} activada (+ padre verificado Active)`);
    await Promise.all([loadOverview(), loadBoardItems()]);
  } catch (err) {
    showError(err.message);
  }
}

function bindEvents() {
  document.querySelectorAll('.tab').forEach((tab) => {
    tab.addEventListener('click', () => {
      document.querySelectorAll('.tab').forEach((t) => t.classList.remove('active'));
      document.querySelectorAll('.tab-panel').forEach((p) => p.classList.remove('active'));
      tab.classList.add('active');
      $(`tab-${tab.dataset.tab}`).classList.add('active');
    });
  });

  $('backlogOwnerFilter').querySelectorAll('.seg-btn').forEach((btn) => {
    btn.addEventListener('click', () => {
      $('backlogOwnerFilter').querySelectorAll('.seg-btn').forEach((b) => b.classList.remove('active'));
      btn.classList.add('active');
      state.backlogFilter = btn.dataset.filter;
      renderBacklog();
    });
  });

  $('boardSearch').addEventListener('input', renderBoardItems);
  $('backlogSearch').addEventListener('input', renderBacklog);
  $('timeOffInput').addEventListener('change', loadOverview);
  $('refreshBtn').addEventListener('click', loadAll);
  $('reloadBoardBtn').addEventListener('click', loadBoardItems);
  $('reloadPrsBtn').addEventListener('click', loadPrs);
  $('reloadBacklogBtn').addEventListener('click', loadBacklog);

  $('copyApprovalBtn').addEventListener('click', async () => {
    const myPending = state.prs.filter((p) => p.isCreatedByMe && p.approvalStatus !== 1);
    const list = (myPending.length > 0 ? myPending : state.prs.filter((p) => p.isCreatedByMe))
      .map((p) => `for approval, please: Pull request ${p.id}: ${p.title} (${p.webUrl})`)
      .join('\n');
    if (!list) {
      showToast('No hay PRs para copiar.');
      return;
    }
    await navigator.clipboard.writeText(list);
    showToast('📋 Lista de PRs copiada al portapapeles.');
  });

  document.querySelectorAll('[data-close-modal]').forEach((btn) => {
    btn.addEventListener('click', () => btn.closest('dialog')?.close());
  });

  document.querySelectorAll('[data-est]').forEach((btn) => {
    btn.addEventListener('click', () => { $('taskEstimateInput').value = btn.dataset.est; });
  });

  $('closeForm').addEventListener('submit', async (e) => {
    e.preventDefault();
    if (!state.closingTask) return;
    const hours = Number($('closeHoursInput').value);
    if (!hours || hours <= 0) return;
    try {
      await api('/api/tasks/close', {
        method: 'POST',
        body: JSON.stringify({ workItemId: state.closingTask.id, completedWorkHours: hours })
      });
      $('closeDialog').close();
      showToast(`✅ Tarea #${state.closingTask.id} cerrada con ${fmtHours(hours)}`);
      await Promise.all([loadOverview(), loadBoardItems()]);
    } catch (err) {
      showError(err.message);
    }
  });

  $('createTaskForm').addEventListener('submit', async (e) => {
    e.preventDefault();
    if (!state.creatingForParent) return;
    try {
      const created = await api('/api/tasks/create-child', {
        method: 'POST',
        body: JSON.stringify({
          parentId: state.creatingForParent.id,
          title: $('taskTitleInput').value.trim(),
          originalEstimate: Number($('taskEstimateInput').value),
          activity: $('taskActivitySelect').value,
          activateTask: $('activateTaskCheckbox').checked,
          activateParent: $('activateParentCheckbox').checked,
          assignParentToMe: $('assignParentCheckbox').checked
        })
      });
      $('createTaskDialog').close();
      showToast(`✅ Task #${created.id} creada (${created.state})`);
      await Promise.all([loadOverview(), loadBoardItems(), loadBacklog()]);
    } catch (err) {
      showError(err.message);
    }
  });
}

bindEvents();
loadAll();
