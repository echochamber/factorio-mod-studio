// Pure helpers for Factorio Menu Designer files (*.fui.lua, *.fui.html, *.fui.yaml, *.fui.yml) and preview scripts (*.preview.lua).
// Plain ES module with zero DOM access at import time (imported by node --test).

export const BLUEPRINT_SUFFIXES = ['.fui.lua', '.fui.html', '.fui.yaml', '.fui.yml'];
export const PREVIEW_SCRIPT_SUFFIX = '.preview.lua';

const MENU_NAME_RE = /^[A-Za-z0-9][A-Za-z0-9_-]{0,79}$/;

export function isBlueprintPath(path) {
  if (typeof path !== 'string' || !path) return false;
  const lower = path.toLowerCase();
  for (const suffix of BLUEPRINT_SUFFIXES) {
    if (lower.endsWith(suffix) && path.length > suffix.length) {
      const before = path[path.length - suffix.length - 1];
      if (before !== '/' && before !== '\\') return true;
    }
  }
  return false;
}

export function isPreviewScriptPath(path) {
  if (typeof path !== 'string' || !path) return false;
  const lower = path.toLowerCase();
  if (!lower.endsWith(PREVIEW_SCRIPT_SUFFIX) || path.length <= PREVIEW_SCRIPT_SUFFIX.length) return false;
  const before = path[path.length - PREVIEW_SCRIPT_SUFFIX.length - 1];
  return before !== '/' && before !== '\\';
}

export function isMenuSourcePath(path) {
  return isBlueprintPath(path) || isPreviewScriptPath(path);
}

export function blueprintFormat(path, source = '') {
  if (typeof path === 'string') {
    const lower = path.toLowerCase();
    if (lower.endsWith('.fui.html')) return 'html';
    if (lower.endsWith('.fui.yaml') || lower.endsWith('.fui.yml')) return 'yaml';
    if (lower.endsWith('.fui.lua')) return 'lua';
  }
  const trimmed = String(source ?? '').trimStart();
  if (trimmed.startsWith('<')) return 'html';
  if (/^(?:---\s*\r?\n|styles\s*:|root\s*:|type\s*:)/m.test(trimmed) && !trimmed.startsWith('return')) return 'yaml';
  return 'lua';
}

export function stripBlueprintSuffix(path) {
  const value = String(path ?? '');
  const lower = value.toLowerCase();
  for (const suffix of BLUEPRINT_SUFFIXES) {
    if (lower.endsWith(suffix)) return value.slice(0, -suffix.length);
  }
  if (lower.endsWith(PREVIEW_SCRIPT_SUFFIX)) return value.slice(0, -PREVIEW_SCRIPT_SUFFIX.length);
  return value.replace(/\.[^./\\]+$/, '');
}

export function blueprintStem(path) {
  const withoutSuffix = stripBlueprintSuffix(path);
  const slash = Math.max(withoutSuffix.lastIndexOf('/'), withoutSuffix.lastIndexOf('\\'));
  return slash >= 0 ? withoutSuffix.slice(slash + 1) : withoutSuffix;
}

export function previewScriptPathFor(blueprintPath) {
  if (!isBlueprintPath(blueprintPath)) return null;
  return `${stripBlueprintSuffix(blueprintPath)}${PREVIEW_SCRIPT_SUFFIX}`;
}

export function findBlueprintForPreviewScript(previewPath, candidatePaths = []) {
  if (!isPreviewScriptPath(previewPath)) return null;
  const prefix = stripBlueprintSuffix(previewPath).toLowerCase();
  for (const suffix of BLUEPRINT_SUFFIXES) {
    const match = candidatePaths.find((p) => typeof p === 'string' && p.toLowerCase() === `${prefix}${suffix}`);
    if (match) return match;
  }
  return `${stripBlueprintSuffix(previewPath)}.fui.lua`;
}

export function generatedModPathFor(blueprintPath, kind) {
  const stem = blueprintStem(blueprintPath) || 'menu';
  return kind === 'data'
    ? `prototypes/menus/${stem}-styles.lua`
    : `scripts/menus/${stem}.lua`;
}

export function listBlueprintFiles(overview) {
  const files = Array.isArray(overview?.files) ? overview.files : [];
  return files
    .map((f) => (typeof f === 'string' ? f : f?.path))
    .filter((p) => isBlueprintPath(p))
    .sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));
}

export function normalizeNewMenuPath(rawName, folder = 'menus') {
  let clean = String(rawName ?? '').trim();
  if (!clean) return { ok: false, errorKey: 'files.name.empty' };
  if (clean.includes('/') || clean.includes('\\')) return { ok: false, errorKey: 'files.name.separator' };

  const lower = clean.toLowerCase();
  for (const suffix of BLUEPRINT_SUFFIXES) {
    if (lower.endsWith(suffix)) {
      clean = clean.slice(0, -suffix.length);
      break;
    }
  }
  if (clean.toLowerCase().endsWith('.lua')) clean = clean.slice(0, -4);

  if (!clean) return { ok: false, errorKey: 'files.name.empty' };
  if (clean.startsWith('.')) return { ok: false, errorKey: 'files.name.leadingDot' };
  if (!MENU_NAME_RE.test(clean)) return { ok: false, errorKey: 'menus.badName' };

  const dir = String(folder ?? '').replace(/^\/+|\/+$/g, '');
  const path = dir ? `${dir}/${clean}.fui.lua` : `${clean}.fui.lua`;
  return { ok: true, stem: clean, path };
}

export function applyTextEditSpan(source, edit) {
  const text = String(source ?? '');
  const from = Math.max(0, Math.min(text.length, Number(edit?.from ?? 0)));
  const to = Math.max(from, Math.min(text.length, Number(edit?.to ?? from)));
  const insert = String(edit?.insert ?? '');
  const next = text.slice(0, from) + insert + text.slice(to);
  const caret = edit?.nextCursor !== undefined
    ? Math.max(0, Math.min(next.length, Number(edit.nextCursor)))
    : from + insert.length;
  return { text: next, from, to, insert, caret };
}

export function buildMinimalMenuLua(stem = 'main-menu') {
  const safeId = String(stem || 'main_menu').replace(/[^A-Za-z0-9_]/g, '_');
  const title = safeId
    .split('_')
    .filter(Boolean)
    .map((w) => w[0].toUpperCase() + w.slice(1))
    .join(' ') || 'Mod Menu';

  return `return {
  styles = {
    {
      name = "${safeId}_card",
      type = "frame_style",
      parent = "inside_shallow_frame",
      padding = 10,
    },
  },
  root = {
    type = "frame",
    name = "${safeId}_window",
    direction = "vertical",
    caption = "${title}",
    children = {
      {
        type = "frame",
        style = "${safeId}_card",
        direction = "vertical",
        children = {
          {
            type = "flow",
            direction = "horizontal",
            children = {
              {
                type = "sprite-button",
                name = "${safeId}_slot",
                sprite = "item/iron-plate",
                number = 50,
              },
              {
                type = "label",
                caption = "Iron plate batch",
              },
              {
                type = "button",
                name = "${safeId}_confirm",
                style = "confirm_button",
                caption = "Confirm",
              },
            },
          },
        },
      },
    },
  },
}
`;
}

export function buildMinimalPreviewLua(stem = 'main-menu') {
  const safeId = String(stem || 'main_menu').replace(/[^a-zA-Z0-9_]+/g, '_').replace(/^_+|_+$/g, '') || 'main_menu';
  return `-- Interactive preview script for ${stem}.fui.lua
-- Runs in the embedded Lua 5.4 sandbox when you click Run in Test Lua.

on("on_gui_click", function(event)
  local el = event.element
  if not el or not el.valid then return end
  if el.name == "${safeId}_confirm" then
    log("Confirmed ${safeId}")
  end
end)
`;
}

export const TRADE_OFFER_EXAMPLE_LUA = `return {
  styles = {
    {
      name = "offer_card",
      type = "frame_style",
      parent = "inside_shallow_frame",
      padding = 10,
    },
    {
      name = "offer_row",
      type = "horizontal_flow_style",
      parent = "horizontal_flow",
      horizontal_spacing = 10,
      vertical_align = "center",
    },
  },
  root = {
    type = "frame",
    name = "market_window",
    direction = "vertical",
    caption = "Orbital Trade Offer",
    children = {
      {
        type = "frame",
        style = "offer_card",
        direction = "vertical",
        children = {
          {
            type = "flow",
            style = "offer_row",
            direction = "horizontal",
            children = {
              {
                type = "sprite-button",
                name = "offer_icon",
                tooltip = "Electronic circuits",
                sprite = "item/electronic-circuit",
                number = 200,
              },
              {
                type = "flow",
                direction = "vertical",
                children = {
                  {
                    type = "label",
                    caption = "Circuit Shipment",
                  },
                  {
                    type = "progressbar",
                    name = "stock_bar",
                    value = 0.72,
                  },
                },
              },
              {
                type = "button",
                name = "accept_btn",
                style = "confirm_button",
                caption = "Accept",
                tags = { action = "accept" },
              },
            },
          },
          {
            type = "line",
            direction = "horizontal",
          },
          {
            type = "table",
            name = "cost_grid",
            column_count = 3,
            children = {
              {
                type = "label",
                caption = "Reward:",
              },
              {
                type = "sprite-button",
                sprite = "item/copper-plate",
                number = 400,
              },
              {
                type = "button",
                name = "decline_btn",
                style = "red_button",
                caption = "Decline",
              },
            },
          },
        },
      },
    },
  },
}
`;

export const TRADE_OFFER_PREVIEW_LUA = `-- Interactive preview handlers executed inside Menu Designer's Lua 5.4 sandbox.
local shipments = 0

on("on_gui_click", function(event)
  local el = event.element
  if not el then return end

  if el.name == "accept_btn" then
    shipments = shipments + 1
    local bar = find("stock_bar")
    if bar then
      bar.value = math.max(0, bar.value - 0.18)
    end
    print("Accepted orbital shipment #" .. tostring(shipments))
  elseif el.name == "decline_btn" then
    local bar = find("stock_bar")
    if bar then
      bar.value = 1.0
    end
    print("Declined offer and restocked orbital depot")
  end
end)
`;
