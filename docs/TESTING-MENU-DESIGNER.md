# Testing the Factorio Menu Designer integration

Use this checklist to verify the built-in Menu Designer module, zero-Node UI kit endpoints, and the shared `.fui.lua` example mod on branch `feat/menu-designer`. For general Factorio Mod Studio test commands, see [TESTING.md](TESTING.md).

## 1. Automated test suites

Run the JavaScript and .NET test suites from the repository root (requires .NET 10 SDK and Node.js 22+):

```sh
node --test tests/js/*.test.mjs
dotnet test -c Release
```

Key new suites to confirm pass:
- `tests/js/menus-logic.test.mjs` (blueprint/preview path rules, format detection, `TextEditSpan` edits, starter templates)
- `tests/js/i18n.test.mjs` (8-language key, placeholder, and script parity for `tabs.menus` and `menus.*`)
- `tests/FactorioModStudio.Tests/MenuDesignerTests.cs` (`MenuBlueprints`, `ModInspector`, `ModPackager`, isolated iframe CSP, `/api/mods/{id}/ui-kit/*` mipmap cropping, and `examples/trade-offer-menu`)
- `tests/FactorioModStudio.Tests/I18nApiTests.cs` (strict CSP on `/` preserved alongside `frame-src 'self'`)

## 2. Launch the studio with the shared example mod

Start the browser UI pointed at `examples/` (or launch the desktop app):

```sh
# Browser UI
dotnet run --project src/FactorioModStudio.Cli -c Release -- ui --mods examples

# Desktop window (optional)
dotnet run --project src/FactorioModStudio.Desktop -c Release
```

If you want to test editing `examples/trade-offer-menu` as a writable workspace mod, copy `examples/trade-offer-menu` into your workspace `mods/` folder first (or pass `--workspace examples` to `fmstudio ui`).

## 3. Manual verification checklist

### Shared example mod (`trade-offer-menu`)
1. Select **trade-offer-menu** in the sidebar.
2. Open the **Problems** tab and confirm zero errors.
3. Open the **Files** tab and confirm:
   - `menus/trade-offer.fui.lua` shows the role `Menu Designer blueprint` and is **not** marked `unused`.
   - `menus/trade-offer.preview.lua` shows the role `Menu Designer preview script` and is **not** marked `unused`.
4. Run **Pack** (or `fmstudio pack` from `examples/trade-offer-menu`) and inspect the generated `trade-offer-menu_0.1.0.zip`:
   - `scripts/menus/trade-offer.lua` and `prototypes/menus/trade-offer-styles.lua` are included.
   - `menus/trade-offer.fui.lua` and `menus/trade-offer.preview.lua` are excluded.

### Menus tab and live editor sync
1. Open the **Menus** tab (`#/{id}/menus`) on `trade-offer-menu`.
2. Confirm the Orbital Trade Offer window renders in **Live Preview**:
   - With a Factorio installation configured (or detected), the kit pill shows `Factorio <version>` and renders real icons (`item/electronic-circuit`, `item/copper-plate`) and `TitilliumWeb` fonts.
   - Without Factorio configured, the kit pill falls back cleanly to `Wireframe`.
3. Click **Open in editor** to open `menus/trade-offer.fui.lua` in the right pane beside the **Menus** tab.
4. Edit a caption (for example `"Orbital Trade Offer"` -> `"Nauvis Trade Offer"`) and confirm the Live Preview updates immediately without reloading the iframe.
5. Click **Inspect** in Live Preview and click the `Accept` button; confirm the editor scrolls and moves focus to the matching line in `menus/trade-offer.fui.lua`.
6. Place the cursor on `style = "confirm_button"` in the editor and click **Style** in the Menus toolbar; hover styles for live transient preview, pick a style, confirm the `<textarea>` updates, and press `Ctrl+Z` / `Cmd+Z` to verify native undo works.
7. Place the cursor on `sprite = "item/electronic-circuit"` and click **Sprite** to test the Sprite picker.
8. Switch to the **control.lua** and **data.lua** tabs inside Menu Designer:
   - Toggle **View: Diff** while you have unsaved edits to confirm it diffs against the last saved file on disk.
   - On an editable mod, click **Write to mod** and confirm it writes `scripts/menus/trade-offer.lua` or `prototypes/menus/trade-offer-styles.lua`.

### Interactive Lua 5.4 sandbox (`wasmoon`)
1. Expand the **Test Lua** bar at the bottom of **Live Preview** and click **Run**.
2. Click **Accept** and **Decline** inside the previewed Orbital Trade Offer window and confirm `stock_bar` updates and log messages appear in the console.
3. Click **Edit .preview.lua** to open `menus/trade-offer.preview.lua` in the editor and confirm edits re-sync to the sandbox.

### New menu creation and navigation
1. Open an editable mod without any `.fui.lua` files and switch to **Menus**; confirm the empty state offers **Add Trade Offer example** and **New menu…**.
2. Create a menu via **New menu…**, confirm `menus/<name>.fui.lua` is created, opens in the editor, and previews live.
3. Switch to the **Files** tab, click any `*.fui.lua` file, and click **Design menu** in the viewer header bar to jump back to the **Menus** tab on that blueprint.
4. Switch languages in the sidebar footer and confirm `tabs.menus` and all Menus toolbar and dialog labels retranslate without reloading the iframe.

### Optional: in-game check (Factorio 2.0)
1. On `trade-offer-menu`, run **Smoke test** from the action bar (or `fmstudio smoke`) and confirm zero script/prototype errors.
2. Click **Quick try** (or **Run in Factorio**), click the **Orbital Trade Offer** shortcut on the shortcut bar (or press `ALT + O`), and confirm the window opens and responds to **Accept** and **Decline**.
