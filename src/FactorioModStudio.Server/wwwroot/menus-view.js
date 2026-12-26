// "Menus" tab of the mod page: embeds Factorio Menu Designer in a persistent same-origin iframe (/menu-designer.html)
// and bridges live *.fui.{lua,html,yaml,yml} and *.preview.lua buffers with editor-tabs.js over postMessage.
// Mod content (paths, file names, messages) is only ever rendered through textContent and attributes.

import { t } from '/i18n.js';
import {
  TRADE_OFFER_EXAMPLE_LUA,
  TRADE_OFFER_PREVIEW_LUA,
  blueprintFormat,
  buildMinimalMenuLua,
  buildMinimalPreviewLua,
  findBlueprintForPreviewScript,
  generatedModPathFor,
  isBlueprintPath,
  isPreviewScriptPath,
  listBlueprintFiles,
  normalizeNewMenuPath,
  previewScriptPathFor,
} from '/menus-logic.js';

const PICKER_KINDS = [
  { id: 'style', key: 'menus.pickStyle' },
  { id: 'sprite', key: 'menus.pickSprite' },
  { id: 'font', key: 'menus.pickFont' },
  { id: 'color', key: 'menus.pickColor' },
];

/**
 * @param {{ api: Function, el: Function, getModId: () => string|null, isEditable: () => boolean,
 *           fileUrl: (path: string) => string, openFile: (path: string, line?: number) => Promise<boolean>,
 *           refresh: () => Promise<void>, installation: (modId: string) => string|null,
 *           editorTabs: {
 *             activePath: () => string|null,
 *             getTabSnapshot: (path: string) => { text: string, original: string, caret: number, dirty: boolean }|null,
 *             applySpanEdit: (modId: string, path: string, edit: object) => boolean,
 *             setExternalDiagnostics: (modId: string, path: string, diags: Array<object>) => void,
 *             onFileChanged: (modId: string, path: string) => void
 *           } }} host
 */
export function createMenusView({ api, el, getModId, isEditable, fileUrl, openFile, refresh, installation, editorTabs }) {
  const s = {
    overview: null,
    activeTab: false,
    selectedByMod: new Map(), // modId -> selected *.fui.* relative path
    frameReady: false,
    kitSeq: 0,
    docSeq: 0,
    previewSeq: 0,
    kitLabel: '',
    kitMode: 'wireframe',
    lastInstallation: null,
    toastTimer: 0,
    lastDiagnosticsByKey: new Map(), // `${modId}:${path}` -> array of diagnostics
  };

  const mainCol = document.querySelector('.main-col');

  // Toolbar rendered inside #content when the Menus tab is active.
  const panel = el('div', { class: 'menus-panel', 'data-testid': 'menus-panel' });
  const selectEl = el('select', { class: 'menus-select', 'data-testid': 'menus-select' });
  const singlePathEl = el('strong', { class: 'menus-single mono', 'data-testid': 'menus-single' });
  const kitBadgeEl = el('span', { class: 'chip menus-kit-chip', 'data-testid': 'menus-kit-chip' });

  const openEditorBtn = el('button', {
    type: 'button',
    'data-testid': 'menus-open-editor',
    onclick: () => { const p = currentMenuPath(); if (p) void openFile(p); },
  });

  const pickerButtons = PICKER_KINDS.map((pk) => {
    const btn = el('button', {
      type: 'button',
      class: 'menus-picker-btn',
      'data-testid': `menus-pick-${pk.id}`,
      onclick: () => void requestCursorPicker(pk.id),
    });
    return { ...pk, btn };
  });
  const pickerGroup = el('div', { class: 'menus-pickers', role: 'group' }, ...pickerButtons.map((p) => p.btn));

  const newMenuLabel = el('span');
  const newMenuBtn = el('button', {
    type: 'button',
    class: 'files-btn',
    'data-testid': 'menus-new',
    onclick: () => openNewMenuDialog('minimal'),
  }, el('span', { class: 'files-btn-icon', 'aria-hidden': 'true', text: '+' }), newMenuLabel);

  const toolbarLeft = el('div', { class: 'menus-toolbar-left' }, selectEl, singlePathEl, kitBadgeEl);
  const toolbarRight = el('div', { class: 'menus-toolbar-right' }, openEditorBtn, pickerGroup, newMenuBtn);
  const toolbar = el('div', { class: 'menus-toolbar' }, toolbarLeft, toolbarRight);
  const statusToast = el('div', { class: 'menus-status small', role: 'status', 'aria-live': 'polite', hidden: true });

  // Empty state shown when the open mod has no *.fui.* files yet.
  const emptyHeading = el('h3');
  const emptyBody = el('p', { class: 'muted' });
  const addExampleBtn = el('button', {
    type: 'button',
    class: 'primary',
    'data-testid': 'menus-add-example',
    onclick: () => void createExampleMenu(),
  });
  const emptyNewBtn = el('button', {
    type: 'button',
    'data-testid': 'menus-empty-new',
    onclick: () => openNewMenuDialog('minimal'),
  });
  const emptyActions = el('div', { class: 'menus-empty-actions' }, addExampleBtn, emptyNewBtn);
  const emptyBox = el('div', { class: 'card menus-empty', 'data-testid': 'menus-empty' }, emptyHeading, emptyBody, emptyActions);

  panel.append(toolbar, statusToast, emptyBox);

  // Persistent iframe dock inside .main-col so tab switches and live redraws never detach or reload the iframe.
  const dock = el('div', { class: 'menus-dock', 'data-testid': 'menus-dock', hidden: true });
  let frame = null;
  if (mainCol) mainCol.append(dock);

  // New Menu modal dialog.
  const dlgHeading = el('h2', { id: 'menus-new-heading' });
  const dlgNameLabel = el('label', { for: 'menus-new-name' });
  const dlgNameInput = el('input', {
    id: 'menus-new-name',
    type: 'text',
    maxlength: '80',
    spellcheck: 'false',
    autocomplete: 'off',
    autocapitalize: 'off',
  });
  const dlgPresetLegend = el('legend');
  const radioMinimal = el('input', { type: 'radio', name: 'menus-preset', value: 'minimal', checked: true });
  const radioMinimalText = el('span');
  const radioExample = el('input', { type: 'radio', name: 'menus-preset', value: 'example' });
  const radioExampleText = el('span');
  const dlgPresets = el('fieldset', { class: 'nm-templates' },
    dlgPresetLegend,
    el('label', { class: 'menus-preset-opt' }, radioMinimal, radioMinimalText),
    el('label', { class: 'menus-preset-opt' }, radioExample, radioExampleText));
  const dlgError = el('p', { class: 'small menus-dlg-err', role: 'alert', hidden: true });
  const dlgCancel = el('button', { type: 'button', onclick: () => dialog.close() });
  const dlgCreate = el('button', { type: 'submit', class: 'primary' });
  const dlgForm = el('form', { novalidate: true, autocomplete: 'off' },
    dlgHeading,
    el('div', { class: 'nm-field' }, dlgNameLabel, dlgNameInput),
    dlgPresets,
    dlgError,
    el('div', { class: 'nm-actions' }, dlgCancel, dlgCreate));
  const dialog = el('dialog', { class: 'menus-dialog', 'aria-labelledby': 'menus-new-heading' }, dlgForm);
  document.body.append(dialog);

  function showNotice(text, isError = false) {
    clearTimeout(s.toastTimer);
    statusToast.textContent = text;
    statusToast.dataset.error = isError ? 'true' : 'false';
    statusToast.hidden = !text;
    if (text) {
      s.toastTimer = setTimeout(() => { statusToast.hidden = true; }, 6000);
    }
  }

  function menuFiles() {
    return listBlueprintFiles(s.overview);
  }

  function currentMenuPath() {
    const modId = getModId();
    const list = menuFiles();
    if (!modId || !list.length) return null;
    const saved = s.selectedByMod.get(modId);
    if (saved && list.includes(saved)) return saved;
    const chosen = list[0];
    s.selectedByMod.set(modId, chosen);
    return chosen;
  }

  function ensureFrame() {
    if (frame) return frame;
    frame = el('iframe', {
      class: 'menus-frame',
      src: '/menu-designer.html',
      title: t('menus.frameTitle'),
      'data-testid': 'menus-frame',
    });
    dock.append(frame);
    return frame;
  }

  function postToFrame(message) {
    if (!frame?.contentWindow || !s.frameReady) return false;
    frame.contentWindow.postMessage(message, window.location.origin);
    return true;
  }

  function syncHostConfig() {
    postToFrame({
      type: 'config/sync',
      canSelectKitFolder: false,
      canExtractKit: true,
      extractKitLabel: t('menus.reloadArt'),
      canDiffInEditor: false,
      canWriteModLua: isEditable(),
      writeModLuaLabel: t('menus.writeMod'),
    });
  }

  async function syncKitForCurrentMod() {
    const modId = getModId();
    if (!modId || !s.frameReady) return;
    const seq = ++s.kitSeq;
    const manual = installation(modId);
    const query = manual ? `?installation=${encodeURIComponent(manual)}` : '';
    try {
      const status = await api(`/api/mods/${encodeURIComponent(modId)}/ui-kit/status${query}`);
      if (seq !== s.kitSeq || modId !== getModId()) return;
      s.kitMode = status?.mode || 'wireframe';
      s.kitLabel = status?.label || t('menus.wireframe');
      kitBadgeEl.textContent = s.kitLabel;
      kitBadgeEl.classList.toggle('accent', Boolean(status?.available));
      postToFrame({
        type: 'kit/loaded',
        baseUri: status?.available ? status.baseUri : null,
        label: s.kitLabel,
        wasmUri: '/menu-designer-glue.wasm',
      });
    } catch {
      if (seq !== s.kitSeq) return;
      s.kitMode = 'wireframe';
      s.kitLabel = t('menus.wireframe');
      kitBadgeEl.textContent = s.kitLabel;
      kitBadgeEl.classList.remove('accent');
      postToFrame({
        type: 'kit/loaded',
        baseUri: null,
        label: s.kitLabel,
        wasmUri: '/menu-designer-glue.wasm',
      });
    }
  }

  async function syncSelectedDocument() {
    const modId = getModId();
    const path = currentMenuPath();
    if (!modId || !path || !s.frameReady) return;

    const openSnap = editorTabs.getTabSnapshot(path);
    if (openSnap) {
      const format = blueprintFormat(path, openSnap.text);
      postToFrame({
        type: 'checkpoint/sync',
        source: openSnap.original,
        format,
        baselineMode: 'checkpoint',
        baselineLabel: t('menus.savedBaseline'),
      });
      postToFrame({
        type: 'doc/sync',
        uri: path,
        label: path,
        source: openSnap.text,
        format,
        cursorOffset: openSnap.caret,
      });
      void syncPreviewScript(path);
      return;
    }

    const seq = ++s.docSeq;
    try {
      const res = await fetch(fileUrl(path));
      if (!res.ok || seq !== s.docSeq || modId !== getModId() || path !== currentMenuPath()) return;
      const text = await res.text();
      if (seq !== s.docSeq || modId !== getModId() || path !== currentMenuPath()) return;
      const format = blueprintFormat(path, text);
      postToFrame({
        type: 'checkpoint/sync',
        source: text,
        format,
        baselineMode: 'checkpoint',
        baselineLabel: t('menus.savedBaseline'),
      });
      postToFrame({
        type: 'doc/sync',
        uri: path,
        label: path,
        source: text,
        format,
        cursorOffset: 0,
      });
      void syncPreviewScript(path);
    } catch { /* transient read failure */ }
  }

  async function syncPreviewScript(blueprintPath) {
    const modId = getModId();
    const previewPath = previewScriptPathFor(blueprintPath);
    if (!modId || !previewPath || !s.frameReady) return;

    const openSnap = editorTabs.getTabSnapshot(previewPath);
    if (openSnap) {
      postToFrame({ type: 'test-lua/sync', code: openSnap.text });
      return;
    }

    const exists = (s.overview?.files ?? []).some((f) => f.path === previewPath);
    if (!exists) {
      postToFrame({ type: 'test-lua/sync', code: '' });
      return;
    }

    const seq = ++s.previewSeq;
    try {
      const res = await fetch(fileUrl(previewPath));
      if (!res.ok || seq !== s.previewSeq || modId !== getModId()) return;
      const code = await res.text();
      if (seq !== s.previewSeq || modId !== getModId()) return;
      postToFrame({ type: 'test-lua/sync', code });
    } catch { /* ignore */ }
  }

  async function requestCursorPicker(kind) {
    const path = currentMenuPath();
    if (!path) return;
    if (editorTabs.activePath() !== path) {
      await openFile(path);
    }
    const snap = editorTabs.getTabSnapshot(path);
    if (snap) {
      postToFrame({
        type: 'doc/sync',
        uri: path,
        label: path,
        source: snap.text,
        format: blueprintFormat(path, snap.text),
        cursorOffset: snap.caret,
      });
    }
    postToFrame({ type: 'picker/openAtCursor', preferred: kind });
  }

  async function writeTextFile(modId, relativePath, content) {
    const check = await fetch(`/api/mods/${encodeURIComponent(modId)}/file?path=${encodeURIComponent(relativePath)}`);
    const exists = check.ok;
    const etag = exists ? check.headers.get('ETag') : null;
    await api(`/api/mods/${encodeURIComponent(modId)}/file?path=${encodeURIComponent(relativePath)}`, {
      method: 'PUT',
      headers: {
        'Content-Type': 'text/plain; charset=utf-8',
        ...(exists && etag ? { 'If-Match': etag } : { 'If-None-Match': '*' }),
      },
      body: content,
    });
    editorTabs.onFileChanged(modId, relativePath);
  }

  async function createMenuFiles(menuPath, blueprintSource, previewSource = null) {
    const modId = getModId();
    if (!modId || !isEditable()) return;
    try {
      await api(`/api/mods/${encodeURIComponent(modId)}/file?path=${encodeURIComponent(menuPath)}`, {
        method: 'PUT',
        headers: { 'Content-Type': 'text/plain; charset=utf-8', 'If-None-Match': '*' },
        body: blueprintSource,
      });
      if (previewSource) {
        const previewPath = previewScriptPathFor(menuPath);
        if (previewPath) {
          await api(`/api/mods/${encodeURIComponent(modId)}/file?path=${encodeURIComponent(previewPath)}`, {
            method: 'PUT',
            headers: { 'Content-Type': 'text/plain; charset=utf-8', 'If-None-Match': '*' },
            body: previewSource,
          }).catch(() => {});
        }
      }
      s.selectedByMod.set(modId, menuPath);
      await refresh();
      await openFile(menuPath);
      showNotice(t('menus.created', { path: menuPath }));
    } catch (err) {
      showNotice(err.status === 409 ? t('files.exists') : t('files.createFailed', { message: err.message }), true);
    }
  }

  async function createExampleMenu() {
    const existing = new Set((s.overview?.files ?? []).map((f) => f.path));
    let candidate = 'menus/trade-offer.fui.lua';
    let index = 2;
    while (existing.has(candidate)) {
      candidate = `menus/trade-offer-${index}.fui.lua`;
      index++;
    }
    await createMenuFiles(candidate, TRADE_OFFER_EXAMPLE_LUA, TRADE_OFFER_PREVIEW_LUA);
  }

  function openNewMenuDialog(defaultPreset = 'minimal') {
    if (!isEditable()) return;
    dlgError.hidden = true;
    dlgNameInput.value = defaultPreset === 'example' ? 'trade-offer' : 'main-menu';
    radioMinimal.checked = defaultPreset !== 'example';
    radioExample.checked = defaultPreset === 'example';
    translateDialog();
    dialog.showModal();
    dlgNameInput.focus();
    dlgNameInput.select();
  }

  dlgForm.addEventListener('submit', async (e) => {
    e.preventDefault();
    const check = normalizeNewMenuPath(dlgNameInput.value, 'menus');
    if (!check.ok) {
      dlgError.textContent = t(check.errorKey);
      dlgError.hidden = false;
      dlgNameInput.focus();
      return;
    }
    if ((s.overview?.files ?? []).some((f) => f.path.toLowerCase() === check.path.toLowerCase())) {
      dlgError.textContent = t('files.exists');
      dlgError.hidden = false;
      dlgNameInput.focus();
      return;
    }
    dialog.close();
    if (radioExample.checked) {
      await createMenuFiles(check.path, TRADE_OFFER_EXAMPLE_LUA, TRADE_OFFER_PREVIEW_LUA);
    } else {
      await createMenuFiles(check.path, buildMinimalMenuLua(check.stem));
    }
  });

  selectEl.addEventListener('change', () => {
    const modId = getModId();
    if (!modId || !selectEl.value) return;
    s.selectedByMod.set(modId, selectEl.value);
    renderToolbar();
    void syncSelectedDocument();
  });

  function translateDialog() {
    dlgHeading.textContent = t('menus.dialogHeading');
    dlgNameLabel.textContent = t('menus.dialogName');
    dlgNameInput.setAttribute('placeholder', 'trade-offer');
    dlgPresetLegend.textContent = t('dialog.template');
    radioMinimalText.textContent = t('menus.presetMinimal');
    radioExampleText.textContent = t('menus.presetExample');
    dlgCancel.textContent = t('dialog.cancel');
    dlgCreate.textContent = t('dialog.create');
  }

  function syncDockVisibility() {
    const visible = s.activeTab && menuFiles().length > 0 && Boolean(getModId());
    if (visible) ensureFrame();
    dock.hidden = !visible;
    mainCol?.classList.toggle('with-menus-dock', visible);
  }

  function renderToolbar() {
    const list = menuFiles();
    const editable = isEditable();
    const activeMenu = currentMenuPath();

    toolbar.hidden = list.length === 0;
    emptyBox.hidden = list.length > 0;

    if (list.length === 0) {
      emptyHeading.textContent = t('menus.emptyTitle');
      emptyBody.textContent = editable ? t('menus.empty') : t('menus.emptyReadOnly');
      emptyActions.hidden = !editable;
      addExampleBtn.textContent = t('menus.addExample');
      emptyNewBtn.textContent = t('menus.new');
      syncDockVisibility();
      return;
    }

    selectEl.hidden = list.length <= 1;
    singlePathEl.hidden = list.length > 1;
    if (list.length > 1) {
      selectEl.replaceChildren(...list.map((p) => el('option', { value: p, selected: p === activeMenu, text: p })));
      selectEl.setAttribute('aria-label', t('menus.selectAria'));
    } else {
      singlePathEl.textContent = activeMenu || '';
    }

    kitBadgeEl.textContent = s.kitLabel || t('menus.wireframe');
    openEditorBtn.textContent = t('menus.openEditor');
    const alreadyActiveInEditor = editorTabs.activePath() === activeMenu;
    openEditorBtn.hidden = alreadyActiveInEditor;

    pickerGroup.hidden = !editable || !activeMenu;
    pickerGroup.setAttribute('aria-label', t('menus.pickersAria'));
    for (const p of pickerButtons) p.btn.textContent = t(p.key);

    newMenuBtn.hidden = !editable;
    newMenuLabel.textContent = t('menus.new');

    if (frame) frame.setAttribute('title', t('menus.frameTitle'));
    syncDockVisibility();
  }

  // Listen to messages from the embedded Menu Designer iframe.
  window.addEventListener('message', async (event) => {
    if (!frame?.contentWindow || event.source !== frame.contentWindow) return;
    if (event.origin !== window.location.origin) return;
    const msg = event.data;
    if (!msg || typeof msg !== 'object' || typeof msg.type !== 'string') return;

    const modId = getModId();
    const menuPath = currentMenuPath();

    if (msg.type === 'workbench/ready') {
      s.frameReady = true;
      syncHostConfig();
      await syncKitForCurrentMod();
      await syncSelectedDocument();
      return;
    }

    if (msg.type === 'doc/diagnostics') {
      const targetPath = typeof msg.uri === 'string' && msg.uri ? msg.uri : menuPath;
      if (!modId || !targetPath || !Array.isArray(msg.diagnostics)) return;
      const mapped = msg.diagnostics.map((d) => ({
        line: Number(d.line) || 1,
        column: 1,
        severity: d.severity === 'error' ? 'error' : 'warning',
        code: 'FUI',
        message: String(d.message ?? ''),
      }));
      s.lastDiagnosticsByKey.set(`${modId}:${targetPath}`, mapped);
      editorTabs.setExternalDiagnostics(modId, targetPath, mapped);
      return;
    }

    if (msg.type === 'editor/applyEdit') {
      if (!modId || !menuPath || !isEditable() || !msg.edit) return;
      if (!editorTabs.getTabSnapshot(menuPath)) {
        await openFile(menuPath);
      }
      editorTabs.applySpanEdit(modId, menuPath, msg.edit);
      return;
    }

    if (msg.type === 'editor/revealLine') {
      if (!menuPath || !msg.line) return;
      await openFile(menuPath, Number(msg.line));
      return;
    }

    if (msg.type === 'kit/requestExtract') {
      await syncKitForCurrentMod();
      return;
    }

    if (msg.type === 'test-lua/requestOpen') {
      if (!modId || !menuPath) return;
      const previewPath = previewScriptPathFor(menuPath);
      if (!previewPath) return;
      const exists = (s.overview?.files ?? []).some((f) => f.path === previewPath);
      if (!exists && isEditable()) {
        const stem = menuPath.split('/').pop()?.replace(/\.fui\.(lua|html|yaml|yml)$/i, '') || 'menu';
        const starter = stem.startsWith('trade-offer') ? TRADE_OFFER_PREVIEW_LUA : buildMinimalPreviewLua(stem);
        try {
          await api(`/api/mods/${encodeURIComponent(modId)}/file?path=${encodeURIComponent(previewPath)}`, {
            method: 'PUT',
            headers: { 'Content-Type': 'text/plain; charset=utf-8', 'If-None-Match': '*' },
            body: starter,
          });
          await refresh();
        } catch { /* ignore if already created */ }
      }
      await openFile(previewPath);
      return;
    }

    if (msg.type === 'lua/requestWriteToMod') {
      if (!modId || !menuPath || !isEditable() || typeof msg.code !== 'string') return;
      const kind = msg.kind === 'data' ? 'data' : 'control';
      const targetPath = generatedModPathFor(menuPath, kind);
      try {
        await writeTextFile(modId, targetPath, msg.code);
        await refresh();
        showNotice(t('menus.wroteLua', { path: targetPath }));
      } catch (err) {
        showNotice(t('editor.saveFailed', { message: err.message }), true);
      }
      return;
    }

    if (msg.type === 'clipboard/copy' && typeof msg.text === 'string') {
      try { await navigator.clipboard?.writeText(msg.text); } catch { /* handled inside iframe toast */ }
    }
  });

  return {
    element: panel,

    /** Called by app.js when rendering the Menus tab. */
    render(overview) {
      const prevMod = s.modId;
      const prevInstallation = s.lastInstallation;
      s.modId = getModId();
      s.lastInstallation = s.modId ? installation(s.modId) : null;
      s.overview = overview;
      s.activeTab = true;
      renderToolbar();
      if (s.frameReady) {
        syncHostConfig();
        if (prevMod !== s.modId || prevInstallation !== s.lastInstallation) void syncKitForCurrentMod();
        void syncSelectedDocument();
      }
      return panel;
    },

    /** Called by app.js whenever any other tab is rendered so the persistent iframe dock hides cleanly. */
    deactivate() {
      if (!s.activeTab && dock.hidden) return;
      s.activeTab = false;
      syncDockVisibility();
    },

    reset() {
      s.overview = null;
      s.activeTab = false;
      s.kitLabel = '';
      statusToast.hidden = true;
      syncDockVisibility();
    },

    /** Selects `blueprintPath` (or the blueprint paired with a `*.preview.lua` file) for the current mod. */
    selectPath(path) {
      const modId = getModId();
      if (!modId || !path) return;
      const target = isPreviewScriptPath(path)
        ? findBlueprintForPreviewScript(path, menuFiles())
        : isBlueprintPath(path)
          ? path
          : null;
      if (!target) return;
      s.selectedByMod.set(modId, target);
      if (s.activeTab) renderToolbar();
      if (s.frameReady) void syncSelectedDocument();
    },

    /** Live stream from editor-tabs.js whenever an open tab's buffer, caret, or active tab changes. */
    onBufferSync(snapshot) {
      if (!snapshot || snapshot.modId !== getModId()) {
        if (s.activeTab) renderToolbar();
        return;
      }
      if (isBlueprintPath(snapshot.path)) {
        const current = currentMenuPath();
        if (!current || current === snapshot.path || !s.activeTab) {
          s.selectedByMod.set(snapshot.modId, snapshot.path);
        }
        if (currentMenuPath() === snapshot.path && s.frameReady) {
          const format = blueprintFormat(snapshot.path, snapshot.text);
          postToFrame({
            type: 'checkpoint/sync',
            source: snapshot.original,
            format,
            baselineMode: 'checkpoint',
            baselineLabel: t('menus.savedBaseline'),
          });
          postToFrame({
            type: 'doc/sync',
            uri: snapshot.path,
            label: snapshot.path,
            source: snapshot.text,
            format,
            cursorOffset: snapshot.caret,
          });
        }
        const cachedDiags = s.lastDiagnosticsByKey.get(`${snapshot.modId}:${snapshot.path}`);
        if (cachedDiags) editorTabs.setExternalDiagnostics(snapshot.modId, snapshot.path, cachedDiags);
      } else if (isPreviewScriptPath(snapshot.path)) {
        const activeBlueprint = currentMenuPath();
        if (activeBlueprint && previewScriptPathFor(activeBlueprint) === snapshot.path && s.frameReady) {
          postToFrame({ type: 'test-lua/sync', code: snapshot.text });
        }
      }
      if (s.activeTab) renderToolbar();
    },

    onOverviewUpdated(overview) {
      s.overview = overview;
      if (s.activeTab) {
        renderToolbar();
        if (s.frameReady) {
          void syncKitForCurrentMod();
          void syncSelectedDocument();
        }
      }
    },

    retranslate() {
      translateDialog();
      if (s.activeTab) renderToolbar();
      if (s.frameReady) syncHostConfig();
    },
  };
}
