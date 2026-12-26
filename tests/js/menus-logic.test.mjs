// Tests for wwwroot/menus-logic.js: blueprint path classification, format resolution, text span edits and starter templates.
import test from 'node:test';
import assert from 'node:assert/strict';

const {
  TRADE_OFFER_EXAMPLE_LUA,
  applyTextEditSpan,
  blueprintFormat,
  blueprintStem,
  buildMinimalMenuLua,
  buildMinimalPreviewLua,
  findBlueprintForPreviewScript,
  generatedModPathFor,
  isBlueprintPath,
  isMenuSourcePath,
  isPreviewScriptPath,
  listBlueprintFiles,
  normalizeNewMenuPath,
  previewScriptPathFor,
} = await import('../../src/FactorioModStudio.Server/wwwroot/menus-logic.js');

test('classifies blueprint and preview script paths without DOM access', () => {
  assert.equal(typeof globalThis.document, 'undefined');
  assert.equal(isBlueprintPath('menus/trade-offer.fui.lua'), true);
  assert.equal(isBlueprintPath('menus/panel.FUI.HTML'), true);
  assert.equal(isBlueprintPath('menus/panel.fui.yaml'), true);
  assert.equal(isBlueprintPath('menus/panel.fui.yml'), true);
  assert.equal(isBlueprintPath('.fui.lua'), false);
  assert.equal(isBlueprintPath('menus/.fui.lua'), false);
  assert.equal(isBlueprintPath('control.lua'), false);

  assert.equal(isPreviewScriptPath('menus/trade-offer.preview.lua'), true);
  assert.equal(isPreviewScriptPath('menus/.preview.lua'), false);
  assert.equal(isMenuSourcePath('menus/trade-offer.preview.lua'), true);
  assert.equal(isMenuSourcePath('menus/trade-offer.fui.lua'), true);
});

test('detects formats, stems, sibling preview paths and generated mod paths', () => {
  assert.equal(blueprintFormat('menus/trade-offer.fui.lua'), 'lua');
  assert.equal(blueprintFormat('menus/trade-offer.fui.html'), 'html');
  assert.equal(blueprintFormat('menus/trade-offer.fui.yaml'), 'yaml');
  assert.equal(blueprintStem('menus/sub/trade-offer.fui.lua'), 'trade-offer');
  assert.equal(previewScriptPathFor('menus/trade-offer.fui.lua'), 'menus/trade-offer.preview.lua');
  assert.equal(
    findBlueprintForPreviewScript('menus/panel.preview.lua', ['menus/panel.fui.yaml']),
    'menus/panel.fui.yaml',
  );
  assert.equal(generatedModPathFor('menus/trade-offer.fui.lua', 'control'), 'scripts/menus/trade-offer.lua');
  assert.equal(generatedModPathFor('menus/trade-offer.fui.lua', 'data'), 'prototypes/menus/trade-offer-styles.lua');
});

test('normalizes new menu names and rejects unsafe paths', () => {
  assert.deepEqual(normalizeNewMenuPath('trade-offer'), {
    ok: true,
    stem: 'trade-offer',
    path: 'menus/trade-offer.fui.lua',
  });
  assert.deepEqual(normalizeNewMenuPath('  inventory.fui.lua '), {
    ok: true,
    stem: 'inventory',
    path: 'menus/inventory.fui.lua',
  });
  assert.equal(normalizeNewMenuPath('').ok, false);
  assert.equal(normalizeNewMenuPath('../escape').ok, false);
  assert.equal(normalizeNewMenuPath('.hidden').ok, false);
  assert.equal(normalizeNewMenuPath('bad space').ok, false);
});

test('filters sorted blueprint files and applies TextEditSpan cleanly', () => {
  const overview = {
    files: [
      { path: 'control.lua' },
      { path: 'menus/zeta.fui.lua' },
      { path: 'menus/alpha.fui.lua' },
      { path: 'menus/alpha.preview.lua' },
    ],
  };
  assert.deepEqual(listBlueprintFiles(overview), ['menus/alpha.fui.lua', 'menus/zeta.fui.lua']);

  const src = 'style = "button"';
  const edited = applyTextEditSpan(src, { from: 9, to: 15, insert: 'confirm_button' });
  assert.equal(edited.text, 'style = "confirm_button"');
  assert.equal(edited.caret, 23);

  assert.match(buildMinimalMenuLua('cargo-bay'), /cargo_bay_window/);
  assert.match(buildMinimalPreviewLua('cargo-bay'), /cargo_bay_confirm/);
  assert.match(TRADE_OFFER_EXAMPLE_LUA, /market_window/);
});
