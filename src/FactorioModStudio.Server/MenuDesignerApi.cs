using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FactorioModStudio.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace FactorioModStudio.Server;

/// <summary>
/// Serves Factorio UI kit assets (<c>pack.json</c>, <c>kit.css</c>, and cropped <c>image/png</c> icons) for the embedded
/// Factorio Menu Designer without requiring Node.js at runtime. Uses a pre-extracted <c>.factorio-ui-kit</c> folder when
/// present, or synthesizes a live manifest and stylesheet from the mod, its resolved dependencies, and the selected
/// Factorio installation.
/// </summary>
internal static class MenuDesignerApi
{
    private const int MaxIconCacheEntries = 1024;
    private const long MaxKitFileBytes = 25 * 1024 * 1024;

    private static readonly Regex IconClassInvalid = new(@"[^a-zA-Z0-9_-]+", RegexOptions.Compiled);

    private static readonly string[] BundledGameMods =
    {
        "base", "core", "space-age", "quality", "elevated-rails"
    };

    private static readonly HashSet<string> ItemPrototypeTypes = new(StringComparer.Ordinal)
    {
        "item", "ammo", "armor", "blueprint", "blueprint-book", "capsule", "copy-paste-tool",
        "deconstruction-item", "gun", "item-with-entity-data", "item-with-inventory", "item-with-label",
        "item-with-tags", "module", "rail-planner", "repair-tool", "selection-tool", "spidertron-remote",
        "tool", "upgrade-item", "space-platform-starter-pack"
    };

    private static readonly HashSet<string> EquipmentPrototypeTypes = new(StringComparer.Ordinal)
    {
        "active-defense-equipment", "battery-equipment", "belt-immunity-equipment", "energy-shield-equipment",
        "equipment-ghost", "generator-equipment", "inventory-bonus-equipment", "movement-bonus-equipment",
        "night-vision-equipment", "roboport-equipment", "solar-panel-equipment"
    };

    private static readonly (string Name, string Type)[] BuiltinStyles =
    {
        ("frame", "frame_style"),
        ("inside_shallow_frame", "frame_style"),
        ("inside_shallow_frame_with_padding", "frame_style"),
        ("inside_deep_frame", "frame_style"),
        ("subheader_frame", "frame_style"),
        ("bordered_frame", "frame_style"),
        ("horizontal_flow", "horizontal_flow_style"),
        ("vertical_flow", "vertical_flow_style"),
        ("flow", "flow_style"),
        ("table", "table_style"),
        ("bordered_table", "table_style"),
        ("scroll_pane", "scroll_pane_style"),
        ("naked_scroll_pane", "scroll_pane_style"),
        ("label", "label_style"),
        ("bold_label", "label_style"),
        ("heading_1_label", "label_style"),
        ("heading_2_label", "label_style"),
        ("heading_3_label", "label_style"),
        ("caption_label", "label_style"),
        ("frame_title", "label_style"),
        ("button", "button_style"),
        ("confirm_button", "button_style"),
        ("red_button", "button_style"),
        ("red_back_button", "button_style"),
        ("back_button", "button_style"),
        ("tool_button", "button_style"),
        ("tool_button_red", "button_style"),
        ("frame_action_button", "button_style"),
        ("close_button", "button_style"),
        ("mini_button", "button_style"),
        ("slot_button", "button_style"),
        ("slot_sized_button", "button_style"),
        ("yellow_slot_button", "button_style"),
        ("red_slot_button", "button_style"),
        ("green_slot_button", "button_style"),
        ("progressbar", "progressbar_style"),
        ("production_progressbar", "progressbar_style"),
        ("tabbed_pane", "tabbed_pane_style"),
        ("tab", "tab_style"),
        ("image", "image_style"),
        ("textbox", "textbox_style"),
        ("short_number_textfield", "textbox_style"),
        ("checkbox", "checkbox_style"),
        ("radiobutton", "radiobutton_style"),
        ("switch", "switch_style"),
        ("dropdown", "dropdown_style"),
        ("list_box", "list_box_style"),
        ("slider", "slider_style"),
        ("notched_slider", "slider_style"),
        ("line", "line_style"),
        ("empty_widget", "empty_widget_style"),
        ("draggable_space", "empty_widget_style"),
        ("draggable_space_header", "empty_widget_style")
    };

    private const string SynthesizedBaseCss = """
        .frame, .bordered_frame { background: #313031; border: 2px solid #121212; box-shadow: inset 1px 1px 0 #555455, inset -1px -1px 0 #1f1e1f, 0 8px 24px rgb(0 0 0 / 0.65); padding: 10px; display: flex; flex-direction: column; gap: 8px; }
        .inside_shallow_frame, .inside_shallow_frame_with_padding { background: #262526; border: 1px solid #161616; box-shadow: inset 0 1px 0 #3f3e3f, inset 0 -1px 0 #1b1a1b; padding: 8px; display: flex; flex-direction: column; gap: 6px; }
        .inside_shallow_frame_with_padding { padding: 12px; }
        .inside_deep_frame { background: #1c1b1c; border: 1px solid #101010; box-shadow: inset 0 2px 6px rgb(0 0 0 / 0.65); padding: 6px; display: flex; flex-direction: column; gap: 6px; }
        .subheader_frame { background: #292829; border-bottom: 1px solid #121212; box-shadow: inset 0 1px 0 #424142; padding: 4px 8px; display: flex; align-items: center; gap: 6px; }
        .flow, .horizontal_flow, .vertical_flow { display: flex; gap: 6px; align-items: center; }
        .flow[data-direction=vertical], .vertical_flow { flex-direction: column; align-items: stretch; }
        .table, .bordered_table { display: grid; grid-template-columns: repeat(var(--fui-columns, 1), auto); gap: 4px; align-items: center; }
        .scroll_pane, .naked_scroll_pane { display: flex; flex-direction: column; gap: 6px; overflow: auto; }
        .label, .caption_label, .bold_label, .frame_title, .heading_1_label, .heading_2_label, .heading_3_label { color: #ffe6c0; font-size: 14px; display: inline-flex; align-items: center; }
        .bold_label, .caption_label { font-family: "fui-default-bold", "Titillium Web", sans-serif; font-weight: 700; }
        .heading_1_label, .frame_title { font-family: "fui-default-bold", "Titillium Web", sans-serif; font-weight: 700; font-size: 18px; }
        .heading_2_label { font-family: "fui-default-bold", "Titillium Web", sans-serif; font-weight: 700; font-size: 15px; }
        .heading_3_label { font-family: "fui-default-bold", "Titillium Web", sans-serif; font-weight: 700; font-size: 14px; }
        .button, .confirm_button, .red_button, .red_back_button, .back_button, .tool_button, .tool_button_red, .frame_action_button, .close_button, .mini_button { font: inherit; font-family: "fui-default-bold", "Titillium Web", sans-serif; font-weight: 700; font-size: 14px; padding: 4px 12px; border: 1px solid #141414; border-radius: 1px; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; text-shadow: none; }
        .frame_action_button, .close_button, .mini_button { padding: 2px 6px; min-width: 24px; min-height: 24px; }
        .button, .tool_button, .back_button, .frame_action_button, .close_button, .mini_button { background: linear-gradient(#9b9a9b, #7d7c7d); color: #161616; box-shadow: inset 0 1px 0 #c7c7c7, inset 0 -1px 0 #5b5a5b; }
        .button:hover, .button.hovered, .tool_button:hover, .tool_button.hovered, .back_button:hover, .frame_action_button:hover, .close_button:hover, .mini_button:hover { background: linear-gradient(#f0b04e, #d48924); color: #161616; box-shadow: inset 0 1px 0 #ffda8b, 0 0 6px rgb(232 155 45 / 0.45); }
        .button:active, .tool_button:active, .back_button:active { background: linear-gradient(#ca801e, #e3982d); transform: translateY(1px); }
        .confirm_button { background: linear-gradient(#64b84f, #468f34); color: #111b0e; box-shadow: inset 0 1px 0 #94db81, inset 0 -1px 0 #316923; }
        .confirm_button:hover, .confirm_button.hovered { background: linear-gradient(#79cb64, #57a143); box-shadow: inset 0 1px 0 #aee99f, 0 0 6px rgb(116 196 92 / 0.45); }
        .red_button, .red_back_button, .tool_button_red { background: linear-gradient(#d8524b, #a83732); color: #1e0a09; box-shadow: inset 0 1px 0 #ee817b, inset 0 -1px 0 #7a231f; }
        .red_button:hover, .red_button.hovered, .red_back_button:hover, .red_back_button.hovered, .tool_button_red:hover { background: linear-gradient(#eb6861, #bf423c); }
        .slot_button, .slot_sized_button, .yellow_slot_button, .red_slot_button, .green_slot_button { width: 40px; height: 40px; padding: 4px; background: #414041; border: 1px solid #171717; box-shadow: inset 1px 1px 2px rgb(0 0 0 / 0.65), inset -1px -1px 0 #585758; display: inline-flex; align-items: center; justify-content: center; cursor: pointer; }
        .yellow_slot_button, .slot_button:hover, .slot_button.hovered { background: #645136; border-color: #e89b2d; box-shadow: inset 0 0 0 1px #e89b2d, 0 0 5px rgb(232 155 45 / 0.45); }
        .red_slot_button { background: #5b2d2b; border-color: #d8524b; }
        .green_slot_button { background: #2e5229; border-color: #64b84f; }
        .progressbar, .production_progressbar { width: 100%; height: 14px; min-width: 120px; background: #151515; border: 1px solid #0d0d0d; box-shadow: inset 0 1px 2px rgb(0 0 0 / 0.8); position: relative; }
        .progressbar::after, .production_progressbar::after { content: ''; position: absolute; left: 1px; top: 1px; bottom: 1px; width: calc(var(--fui-value, 0) * (100% - 2px)); background: linear-gradient(#78c960, #468f32); box-shadow: inset 0 1px 0 #9ee38a; }
        .tabbed_pane { display: flex; flex-direction: column; }
        .fui-tabs { display: flex; gap: 3px; padding: 0 4px; }
        .tab { background: linear-gradient(#6e6d6e, #535253); color: #ece9e2; border: 1px solid #161616; border-bottom: 0; padding: 6px 14px; font-weight: 700; cursor: pointer; box-shadow: inset 0 1px 0 #8a898a; }
        .tab:hover { background: linear-gradient(#f0b04e, #d48924); color: #161616; }
        .tab.selected { background: #262526; color: #ff9f1c; box-shadow: inset 0 1px 0 #454445; position: relative; z-index: 2; margin-bottom: -1px; padding-bottom: 7px; }
        .fui-tab-content { background: #262526; border: 1px solid #161616; box-shadow: inset 0 1px 0 #3e3d3e; padding: 8px; position: relative; z-index: 1; }
        .textbox, .short_number_textfield { background: #7f7868; color: #161616; border: 1px solid #161616; border-radius: 1px; box-shadow: inset 0 1px 3px rgb(0 0 0 / 0.55); padding: 4px 6px; font: inherit; font-weight: 600; font-size: 14px; min-width: 140px; }
        .short_number_textfield { min-width: 64px; }
        .textbox:focus, .short_number_textfield:focus { background: #e3d6bc; color: #111; box-shadow: inset 0 1px 2px rgb(0 0 0 / 0.45), 0 0 0 1px #e89b2d; outline: none; }
        .checkbox, .radiobutton { display: inline-flex; align-items: center; gap: 8px; font-size: 14px; color: #ffe6c0; cursor: pointer; user-select: none; }
        .checkbox > .fui-check-box { width: 15px; height: 15px; background: #2d2c2d; border: 1px solid #121212; box-shadow: inset 0 1px 2px rgb(0 0 0 / 0.75); border-radius: 1px; }
        .checkbox:hover > .fui-check-box { border-color: #e89b2d; box-shadow: 0 0 4px rgb(232 155 45 / 0.45); }
        .checkbox.selected > .fui-check-box { background: linear-gradient(#f2ae46, #d4841c); border-color: #161616; box-shadow: inset 0 1px 0 #ffd893; }
        .checkbox.selected > .fui-check-box::after { content: ''; position: absolute; left: 4px; top: 1px; width: 4px; height: 8px; border: solid #17120a; border-width: 0 2px 2px 0; transform: rotate(42deg); }
        .radiobutton > .fui-check-box { width: 15px; height: 15px; background: #2d2c2d; border: 1px solid #121212; box-shadow: inset 0 1px 2px rgb(0 0 0 / 0.75); border-radius: 50%; }
        .radiobutton.selected > .fui-check-box { background: linear-gradient(#f2ae46, #d4841c); }
        .radiobutton.selected > .fui-check-box::after { content: ''; position: absolute; inset: 4px; border-radius: 50%; background: #17120a; }
        .dropdown, .list_box { position: relative; display: inline-flex; flex-direction: column; min-width: 140px; }
        .dropdown > .fui-dropdown-btn { background: linear-gradient(#8a898a, #6c6b6c); color: #161616; font-weight: 700; font-size: 14px; padding: 4px 8px; border: 1px solid #141414; border-radius: 1px; box-shadow: inset 0 1px 0 #b7b6b7, inset 0 -1px 0 #4d4c4d; display: flex; align-items: center; justify-content: space-between; gap: 10px; cursor: pointer; }
        .dropdown > .fui-dropdown-btn:hover { background: linear-gradient(#f0b04e, #d48924); box-shadow: inset 0 1px 0 #ffda8b, 0 0 5px rgb(232 155 45 / 0.4); }
        .dropdown > .fui-dropdown-btn > .fui-dropdown-arrow { width: 0; height: 0; border-left: 5px solid transparent; border-right: 5px solid transparent; border-top: 6px solid #161616; flex-shrink: 0; }
        .dropdown > .fui-dropdown-popup { background: #242324; border: 2px solid #111; box-shadow: 0 6px 18px rgb(0 0 0 / 0.75); border-radius: 0; display: flex; flex-direction: column; padding: 0; }
        .dropdown > .fui-dropdown-popup > .fui-dropdown-opt { background: #2d2c2d; color: #ece9e2; border: 0; border-bottom: 1px solid #1b1a1b; padding: 5px 10px; text-align: left; font: inherit; font-weight: 600; font-size: 13px; cursor: pointer; border-radius: 0; }
        .dropdown > .fui-dropdown-popup > .fui-dropdown-opt:last-child { border-bottom: 0; }
        .dropdown > .fui-dropdown-popup > .fui-dropdown-opt:hover, .dropdown > .fui-dropdown-popup > .fui-dropdown-opt.selected { background: linear-gradient(#f0b04e, #d48924); color: #161616; font-weight: 700; }
        .slider, .notched_slider { position: relative; display: inline-flex; align-items: center; min-width: 160px; height: 18px; }
        .slider > .fui-slider-track, .notched_slider > .fui-slider-track { position: relative; flex: 1 1 auto; height: 8px; background: #141414; border: 1px solid #0b0b0b; box-shadow: inset 0 1px 3px rgb(0 0 0 / 0.85); cursor: pointer; touch-action: none; }
        .slider > .fui-slider-track > .fui-slider-fill, .notched_slider > .fui-slider-track > .fui-slider-fill { position: absolute; left: 0; top: 0; bottom: 0; width: calc(10px + var(--fui-value, 0) * (100% - 20px)); background: linear-gradient(#f0b04e, #c87d1a); }
        .slider > .fui-slider-track > .fui-slider-thumb, .notched_slider > .fui-slider-track > .fui-slider-thumb { position: absolute; top: 50%; left: calc(10px + var(--fui-value, 0) * (100% - 20px)); transform: translate(-50%, -50%); width: 20px; height: 12px; background: linear-gradient(#a09f9f, #7a797a); border: 1px solid #141414; box-shadow: inset 0 1px 0 #cfcecf, 0 1px 3px rgb(0 0 0 / 0.65); pointer-events: auto; cursor: grab; touch-action: none; }
        .slider:hover > .fui-slider-track > .fui-slider-thumb, .slider.clicked > .fui-slider-track > .fui-slider-thumb { background: linear-gradient(#f0b04e, #d48924); box-shadow: inset 0 1px 0 #ffda8b, 0 0 5px rgb(232 155 45 / 0.5); }
        .draggable_space, .draggable_space_header { align-self: stretch; min-width: 24px; min-height: 24px; background: repeating-linear-gradient(90deg, #1b1b1b 0 4px, #353535 4px 8px); opacity: 0.65; border-radius: 1px; }
        .fui-line-h { width: 100%; height: 2px; background: #141414; box-shadow: 0 1px 0 #484748; margin: 4px 0; }
        .fui-line-v { width: 2px; align-self: stretch; background: #141414; box-shadow: 1px 0 0 #484748; margin: 0 4px; }
        .fui-icon { width: 28px; height: 28px; display: inline-block; background-repeat: no-repeat; background-position: center; background-size: contain; }
        .fui-count { position: absolute; right: 3px; bottom: 2px; font-size: 11px; line-height: 1; font-weight: 700; color: #fff; text-shadow: -1px 0 #000, 1px 0 #000, 0 -1px #000, 0 1px #000, 1px 1px 1px #000; }
        """;

    private static readonly ConcurrentDictionary<string, (long Ticks, long Size, byte[] Png)> IconCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (long Ticks, long Size, string Css)> ChromeCssCache = new(StringComparer.Ordinal);

    private sealed record ResolvedModSource(string SourceKey, string ModName, string RootPath, CatalogEntry? Entry);

    private sealed record KitContext(
        string ModId,
        string ModRoot,
        string? ExtractedKitDir,
        string? GameDataDir,
        string? GameVersion,
        IReadOnlyList<ResolvedModSource> Sources);

    private sealed record CachedKitContext(DateTime UtcExpiry, KitContext Context);

    private static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

    private static string IconClass(string spritePath) => "fui-icon-" + IconClassInvalid.Replace(spritePath, "-");

    public static void Map(WebApplication app, ModCatalog catalog, BuildJobs jobs, ProjectContext project)
    {
        var contextCache = new ConcurrentDictionary<string, CachedKitContext>(StringComparer.Ordinal);

        KitContext GetContext(CatalogEntry entry, string? manualInstallation, bool bypassCache = false)
        {
            var key = $"{entry.Id}\0{manualInstallation ?? ""}";
            var now = DateTime.UtcNow;
            if (!bypassCache && contextCache.TryGetValue(key, out var cached) && cached.UtcExpiry > now)
                return cached.Context;

            var built = BuildContext(catalog, jobs, project, entry, manualInstallation);
            if (contextCache.Count >= 32) contextCache.Clear();
            contextCache[key] = new CachedKitContext(now.AddSeconds(5), built);
            return built;
        }

        IResult HandleStatus(string id, string? installation)
        {
            var entry = catalog.Find(id);
            if (entry is null) return Error(StatusCodes.Status404NotFound, "Unknown mod.");

            KitContext kit;
            try { kit = GetContext(entry, installation, bypassCache: true); }
            catch (FmsException ex) { return Error(StatusCodes.Status422UnprocessableEntity, ex.Message); }

            var manifest = BuildManifest(catalog, kit);
            var icons = manifest["icons"] as JsonObject;
            var iconCount = icons?.Count ?? 0;
            var hasAssets = kit.ExtractedKitDir is not null || kit.GameDataDir is not null || iconCount > 0;
            var mode = kit.ExtractedKitDir is not null ? "extracted" : hasAssets ? "factorio" : "wireframe";
            var label = kit.ExtractedKitDir is not null
                ? $"UI Kit ({Path.GetFileName(kit.ExtractedKitDir)})"
                : kit.GameVersion is not null
                    ? $"Factorio {kit.GameVersion}"
                    : hasAssets
                        ? $"{entry.Name} assets"
                        : "Wireframe";

            var baseUri = !hasAssets
                ? null
                : string.IsNullOrWhiteSpace(installation)
                    ? $"/api/mods/{Uri.EscapeDataString(id)}/ui-kit"
                    : $"/api/mods/{Uri.EscapeDataString(id)}/ui-kit/inst/{Uri.EscapeDataString(installation)}";

            return Results.Ok(new
            {
                available = hasAssets,
                mode,
                label,
                gameVersion = kit.GameVersion,
                iconCount,
                baseUri
            });
        }

        IResult HandlePack(HttpContext http, string id, string? installation)
        {
            var entry = catalog.Find(id);
            if (entry is null) return Error(StatusCodes.Status404NotFound, "Unknown mod.");

            KitContext kit;
            try { kit = GetContext(entry, installation); }
            catch (FmsException ex) { return Error(StatusCodes.Status422UnprocessableEntity, ex.Message); }

            var manifest = BuildManifest(catalog, kit);
            http.Response.Headers.CacheControl = "no-store";
            return Results.Text(manifest.ToJsonString(), "application/json; charset=utf-8");
        }

        IResult HandleCss(HttpContext http, string id, string? installation)
        {
            var entry = catalog.Find(id);
            if (entry is null) return Error(StatusCodes.Status404NotFound, "Unknown mod.");

            KitContext kit;
            try { kit = GetContext(entry, installation); }
            catch (FmsException ex) { return Error(StatusCodes.Status422UnprocessableEntity, ex.Message); }

            http.Response.Headers.CacheControl = "no-store";
            return Results.Text(BuildKitCss(catalog, kit), "text/css; charset=utf-8");
        }

        IResult HandleIcon(HttpContext http, string id, string sourceKey, string? assetPath, string? installation)
        {
            if (string.IsNullOrWhiteSpace(assetPath)) return Error(StatusCodes.Status400BadRequest, "Invalid icon path.");
            var entry = catalog.Find(id);
            if (entry is null) return Error(StatusCodes.Status404NotFound, "Unknown mod.");

            KitContext kit;
            try { kit = GetContext(entry, installation); }
            catch (FmsException ex) { return Error(StatusCodes.Status422UnprocessableEntity, ex.Message); }

            if (string.Equals(sourceKey, "kit", StringComparison.Ordinal))
            {
                if (kit.ExtractedKitDir is null) return Error(StatusCodes.Status404NotFound, "No extracted UI kit.");
                var kitFile = SafePngFile(kit.ExtractedKitDir, assetPath);
                if (kitFile is null) return Error(StatusCodes.Status404NotFound, "Icon not found.");
                http.Response.Headers.CacheControl = "private, max-age=300";
                return Results.File(kitFile, "image/png");
            }

            var owner = kit.Sources.FirstOrDefault(s => string.Equals(s.SourceKey, sourceKey, StringComparison.Ordinal));
            if (owner is null) return Error(StatusCodes.Status404NotFound, "Unknown asset source.");

            var full = SafePngFile(owner.RootPath, assetPath);
            if (full is null) return Error(StatusCodes.Status404NotFound, "Icon not found.");

            var png = LoadSquareIconPng(full);
            if (png is null) return Error(StatusCodes.Status415UnsupportedMediaType, "Invalid PNG icon.");
            http.Response.Headers.CacheControl = "private, max-age=300";
            return Results.Bytes(png, "image/png");
        }

        app.MapGet("/api/mods/{id}/ui-kit/status", (string id, string? installation) => HandleStatus(id, installation));
        app.MapGet("/api/mods/{id}/ui-kit/pack.json", (HttpContext http, string id, string? installation) => HandlePack(http, id, installation));
        app.MapGet("/api/mods/{id}/ui-kit/kit.css", (HttpContext http, string id, string? installation) => HandleCss(http, id, installation));
        app.MapGet("/api/mods/{id}/ui-kit/icons/{sourceKey}/{*assetPath}", (HttpContext http, string id, string sourceKey, string? assetPath, string? installation) => HandleIcon(http, id, sourceKey, assetPath, installation));

        app.MapGet("/api/mods/{id}/ui-kit/inst/{installation}/pack.json", (HttpContext http, string id, string installation) => HandlePack(http, id, installation));
        app.MapGet("/api/mods/{id}/ui-kit/inst/{installation}/kit.css", (HttpContext http, string id, string installation) => HandleCss(http, id, installation));
        app.MapGet("/api/mods/{id}/ui-kit/inst/{installation}/icons/{sourceKey}/{*assetPath}", (HttpContext http, string id, string installation, string sourceKey, string? assetPath) => HandleIcon(http, id, sourceKey, assetPath, installation));
    }

    private static string? SafePngFile(string root, string relative)
    {
        if (!relative.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return null;
        var full = UiServer.ResolveInside(root, relative);
        if (full is null || !File.Exists(full)) return null;

        var check = root;
        foreach (var part in Path.GetRelativePath(root, full).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (part.Length == 0) continue;
            check = Path.Combine(check, part);
            if ((File.Exists(check) || Directory.Exists(check)) && (File.GetAttributes(check) & FileAttributes.ReparsePoint) != 0)
                return null;
        }

        return new FileInfo(full).Length <= MaxKitFileBytes ? full : null;
    }

    private static byte[]? LoadSquareIconPng(string fullPath)
    {
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists || info.Length > MaxKitFileBytes) return null;

            if (IconCache.TryGetValue(fullPath, out var cached) && cached.Ticks == info.LastWriteTimeUtc.Ticks && cached.Size == info.Length)
                return cached.Png;

            var raw = File.ReadAllBytes(fullPath);
            var output = raw;
            if (TryReadPngSize(raw, out var width, out var height) && width > height && height >= 8)
            {
                var target = Math.Clamp(height, 16, 64);
                if (IconRecolor.FitIcon(raw, target, out _, out _) is { } cropped)
                    output = cropped;
            }

            if (IconCache.Count >= MaxIconCacheEntries) IconCache.Clear();
            IconCache[fullPath] = (info.LastWriteTimeUtc.Ticks, info.Length, output);
            return output;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static ReadOnlySpan<byte> PngSignature => [137, 80, 78, 71, 13, 10, 26, 10];
    private static ReadOnlySpan<byte> IhdrTag => "IHDR"u8;

    private static bool TryReadPngSize(byte[] png, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (png.Length < 24 || !png.AsSpan(0, 8).SequenceEqual(PngSignature) || !png.AsSpan(12, 4).SequenceEqual(IhdrTag))
            return false;

        width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
        height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
        return width > 0 && height > 0;
    }

    private static KitContext BuildContext(ModCatalog catalog, BuildJobs jobs, ProjectContext project, CatalogEntry entry, string? manualInstallation)
    {
        var modRoot = Path.GetFullPath(catalog.Materialize(entry));
        var extracted = FindExtractedKitDirectory(modRoot, catalog.WorkspaceDirectory, project.Root);

        var (modVersion, baseRequirement) = jobs.ModGameRequirement(entry);
        var chosen = jobs.Pick(jobs.GetCandidates(), modVersion, manualInstallation, baseRequirement: baseRequirement).Chosen;
        var gameDataDir = GameDataDump.DataDirectoryFor(chosen?.Path) ?? catalog.GameDataDirectory;
        var gameVersion = chosen?.Version;

        var sources = new List<ResolvedModSource>();
        var byModName = new Dictionary<string, ResolvedModSource>(StringComparer.Ordinal);

        void AddSource(string key, string modName, string root, CatalogEntry? catEntry)
        {
            if (!Directory.Exists(root)) return;
            var src = new ResolvedModSource(key, modName, Path.GetFullPath(root), catEntry);
            if (byModName.TryAdd(modName, src)) sources.Add(src);
        }

        // 1. Active mod wins first.
        AddSource("mod-" + entry.Id, entry.Name, modRoot, entry);

        // 2. Resolved profile dependencies.
        try
        {
            var infoPath = Path.Combine(modRoot, "info.json");
            if (File.Exists(infoPath))
            {
                var info = ModInfo.Load(infoPath);
                var (depContext, _, profile) = jobs.ContextFor(entry, info.FactorioVersion);
                var folders = depContext.ModsSourceDirectory is { } configured
                    ? new[] { configured }
                    : new[] { catalog.WorkspaceDirectory }.OfType<string>().Concat(catalog.ModFolders).Distinct();
                var resolution = DependencyResolver.Resolve(info, folders.SelectMany(ModSource.Scan).ToList(), profile.Mods);
                var entries = catalog.List();
                var depIds = resolution.Mods.Select(m => ModCatalog.IdFor(m.Path)).ToHashSet(StringComparer.Ordinal);

                foreach (var depEntry in entries.Where(e => depIds.Contains(e.Id)))
                {
                    try { AddSource("mod-" + depEntry.Id, depEntry.Name, catalog.Materialize(depEntry), depEntry); }
                    catch (Exception ex) when (IsUnavailable(ex)) { }
                }
            }
        }
        catch (Exception ex) when (IsUnavailable(ex)) { }

        // 3. Game folders (base, core, and bundled expansions when present).
        if (gameDataDir is not null && Directory.Exists(gameDataDir))
        {
            var catalogEntries = catalog.List().Where(e => e.Source == "game").ToDictionary(e => e.Name, StringComparer.Ordinal);
            foreach (var bundled in BundledGameMods)
            {
                var folder = Path.Combine(gameDataDir, bundled);
                if (!Directory.Exists(folder)) continue;
                catalogEntries.TryGetValue(bundled, out var gameEntry);
                if (gameVersion is null && bundled == "base" && File.Exists(Path.Combine(folder, "info.json")))
                {
                    try { gameVersion = ModInfo.Load(Path.Combine(folder, "info.json")).Version; }
                    catch (Exception ex) when (IsUnavailable(ex)) { }
                }
                AddSource("game-" + bundled, bundled, folder, gameEntry);
            }
        }

        return new KitContext(entry.Id, modRoot, extracted, gameDataDir, gameVersion, sources);
    }

    private static string? FindExtractedKitDirectory(string modRoot, string? workspaceDir, string projectRoot)
    {
        var candidates = new List<string>
        {
            Path.Combine(modRoot, ".factorio-ui-kit"),
            Path.Combine(modRoot, "factorio-ui-kit")
        };
        if (workspaceDir is not null)
        {
            candidates.Add(Path.Combine(workspaceDir, ".factorio-ui-kit"));
            candidates.Add(Path.Combine(workspaceDir, "factorio-ui-kit"));
        }
        candidates.Add(Path.Combine(projectRoot, ".factorio-ui-kit"));
        candidates.Add(Path.Combine(projectRoot, "factorio-ui-kit"));

        foreach (var dir in candidates)
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
                var packPath = Path.Combine(dir, "pack.json");
                var cssPath = Path.Combine(dir, "kit.css");
                if (File.Exists(packPath) && File.Exists(cssPath) &&
                    new FileInfo(packPath).Length <= MaxKitFileBytes &&
                    new FileInfo(cssPath).Length <= MaxKitFileBytes)
                    return Path.GetFullPath(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private static JsonObject BuildManifest(ModCatalog catalog, KitContext kit)
    {
        var icons = new JsonObject();
        var styles = new JsonObject();
        string? gameVersion = kit.GameVersion;

        if (kit.ExtractedKitDir is not null)
        {
            try
            {
                var parsed = JsonNode.Parse(File.ReadAllText(Path.Combine(kit.ExtractedKitDir, "pack.json"))) as JsonObject;
                if (parsed?["icons"] is JsonObject extractedIcons)
                {
                    foreach (var kv in extractedIcons)
                    {
                        if (kv.Value is not JsonObject item) continue;
                        var clone = JsonNode.Parse(item.ToJsonString()) as JsonObject ?? new JsonObject();
                        if (clone["file"]?.GetValue<string>() is { Length: > 0 } rel && IsSafeRelPath(rel))
                            clone["file"] = "icons/kit/" + rel.TrimStart('/');
                        icons[kv.Key] = clone;
                    }
                }
                if (parsed?["styles"] is JsonObject extractedStyles)
                {
                    foreach (var kv in extractedStyles)
                        if (kv.Value is not null) styles[kv.Key] = JsonNode.Parse(kv.Value.ToJsonString());
                }
                if (gameVersion is null)
                    gameVersion = parsed?["made_from"]?["game_version"]?.GetValue<string>();
            }
            catch (Exception ex) when (IsUnavailable(ex)) { }
        }

        if (styles.Count == 0)
        {
            foreach (var (name, type) in BuiltinStyles)
                styles[name] = new JsonObject { ["type"] = type, ["status"] = "full" };
        }

        var sourcesByName = kit.Sources.ToDictionary(s => s.ModName, StringComparer.Ordinal);

        void RegisterIcon(string spritePath, ResolvedModSource owner, string relativePath, int size = 64)
        {
            if (icons.ContainsKey(spritePath)) return;
            var normalized = relativePath.Replace('\\', '/').TrimStart('/');
            if (!IsSafeRelPath(normalized) || SafePngFile(owner.RootPath, normalized) is null) return;
            icons[spritePath] = new JsonObject
            {
                ["class"] = IconClass(spritePath),
                ["file"] = $"icons/{owner.SourceKey}/{normalized}",
                ["w"] = size,
                ["h"] = size
            };
        }

        foreach (var source in kit.Sources)
        {
            IReadOnlyList<PrototypeInfo> prototypes;
            try
            {
                prototypes = source.Entry is not null
                    ? catalog.Overview(source.Entry).Prototypes
                    : ModInspector.Inspect(source.RootPath, validate: false).Prototypes;
            }
            catch (Exception ex) when (IsUnavailable(ex)) { prototypes = Array.Empty<PrototypeInfo>(); }

            foreach (var proto in prototypes)
            {
                var category = SpriteCategoryForPrototype(proto.Type);
                if (category is null) continue;

                var owner = source;
                var rel = proto.Icon;
                if (rel is null && proto.ExternalIcon is { } ext)
                {
                    var sep = ext.IndexOf("__/", 2, StringComparison.Ordinal);
                    if (sep <= 2 || !sourcesByName.TryGetValue(ext[2..sep], out var resolvedOwner)) continue;
                    owner = resolvedOwner;
                    rel = ext[(sep + 3)..];
                }
                if (rel is null) continue;

                var spriteKey = category == "sprite" ? proto.Name : $"{category}/{proto.Name}";
                RegisterIcon(spriteKey, owner, rel, category == "technology" ? 64 : 64);
            }

            // Scan standard graphics folders so prototypes defined dynamically via Lua helpers still appear in pickers.
            ScanIconFolder(source, "graphics/icons", "item", RegisterIcon, 64);
            ScanIconFolder(source, "graphics/icons/fluid", "fluid", RegisterIcon, 64);
            ScanIconFolder(source, "graphics/icons/signal", "virtual-signal", RegisterIcon, 64);
            ScanIconFolder(source, "graphics/icons/mip", "utility", RegisterIcon, 32);
            ScanIconFolder(source, "graphics/icons/tooltips", "utility", RegisterIcon, 32);
            ScanIconFolder(source, "graphics/technology", "technology", RegisterIcon, 64);
        }

        var modsArray = new JsonArray();
        foreach (var s in kit.Sources) modsArray.Add(s.ModName);

        return new JsonObject
        {
            ["made_from"] = new JsonObject
            {
                ["game_version"] = gameVersion ?? "2.0",
                ["mods"] = modsArray
            },
            ["icons"] = icons,
            ["styles"] = styles
        };
    }

    private static void ScanIconFolder(
        ResolvedModSource source,
        string subFolder,
        string spriteCategory,
        Action<string, ResolvedModSource, string, int> register,
        int size)
    {
        var dir = Path.Combine(source.RootPath, subFolder.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(dir)) return;

        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.png", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.Ordinal))
            {
                var stem = Path.GetFileNameWithoutExtension(file);
                if (string.IsNullOrEmpty(stem)) continue;
                register($"{spriteCategory}/{stem}", source, $"{subFolder}/{Path.GetFileName(file)}", size);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string? SpriteCategoryForPrototype(string type)
    {
        if (ItemPrototypeTypes.Contains(type)) return "item";
        if (EquipmentPrototypeTypes.Contains(type)) return "equipment";
        return type switch
        {
            "fluid" => "fluid",
            "recipe" => "recipe",
            "technology" => "technology",
            "virtual-signal" => "virtual-signal",
            "quality" => "quality",
            "space-location" or "planet" => "space-location",
            "achievement" => "achievement",
            "item-group" => "item-group",
            "tile" => "tile",
            "sprite" => "sprite",
            "decorative" or "optimized-decorative" => "decorative",
            "asteroid-chunk" => "asteroid-chunk",
            _ when type.EndsWith("-setting", StringComparison.Ordinal) => null,
            _ when type is "font" or "gui-style" or "custom-input" or "shortcut" or "ambient-sound" or "sound" => null,
            _ => "entity"
        };
    }

    private static string BuildKitCss(ModCatalog catalog, KitContext kit)
    {
        var sb = new StringBuilder();

        if (kit.ExtractedKitDir is not null)
        {
            try
            {
                sb.AppendLine(File.ReadAllText(Path.Combine(kit.ExtractedKitDir, "kit.css")));
                return sb.ToString();
            }
            catch (Exception ex) when (IsUnavailable(ex)) { }
        }

        // Embed TitilliumWeb from Factorio's core/fonts (falling back to core/graphics/fonts) when available locally.
        if (kit.GameDataDir is not null)
        {
            AppendFontFace(sb, "fui-default", 400, kit.GameDataDir, "TitilliumWeb-Regular.ttf");
            AppendFontFace(sb, "fui-default-bold", 700, kit.GameDataDir, "TitilliumWeb-SemiBold.ttf");
        }

        sb.AppendLine(SynthesizedBaseCss);

        // Slice real 9-slice UI chrome directly from Factorio's core/graphics/gui-new.png when available locally.
        if (kit.GameDataDir is not null)
            AppendFactorioChromeCss(sb, kit.GameDataDir);

        return sb.ToString();
    }

    private static void AppendFactorioChromeCss(StringBuilder sb, string gameDataDir)
    {
        var sheetPath = Path.Combine(gameDataDir, "core", "graphics", "gui-new.png");
        try
        {
            if (!File.Exists(sheetPath) || (File.GetAttributes(sheetPath) & FileAttributes.ReparsePoint) != 0) return;
            var info = new FileInfo(sheetPath);
            if (info.Length <= 0 || info.Length > 16 * 1024 * 1024) return;

            if (ChromeCssCache.TryGetValue(sheetPath, out var cached) &&
                cached.Ticks == info.LastWriteTimeUtc.Ticks && cached.Size == info.Length)
            {
                sb.AppendLine(cached.Css);
                return;
            }

            var sheet = IconRecolor.DecodeSheet(File.ReadAllBytes(sheetPath));
            if (sheet is null) return;

            var css = new StringBuilder();
            void NineSlice(string selector, int x, int y, int size, int slice, int borderPx, string extra = "", (int X, int Y)? center = null)
            {
                var png = IconRecolor.CropPng(sheet, x, y, size, size, center);
                if (png is null) return;
                var b64 = Convert.ToBase64String(png);
                css.Append(selector)
                   .Append(" { background: none; border: 0; border-image: url(\"data:image/png;base64,")
                   .Append(b64)
                   .Append("\") ")
                   .Append(slice)
                   .Append(" fill / ")
                   .Append(borderPx)
                   .Append("px stretch; ")
                   .Append(extra)
                   .AppendLine(" }");
            }

            // Core frames (gui-new.png 17x17 9-slices, scale 0.5 -> 4px screen border).
            NineSlice(".frame, .bordered_frame", 0, 0, 17, 8, 4, "box-shadow: 0 8px 24px rgb(0 0 0 / 0.65);");
            NineSlice(".inside_shallow_frame, .inside_shallow_frame_with_padding", 17, 0, 17, 8, 4, "box-shadow: none;", (76, 8));
            NineSlice(".inside_deep_frame", 17, 0, 17, 8, 4, "box-shadow: none;", (42, 8));

            // Standard grey buttons + dropdown trigger.
            NineSlice(".button, .tool_button, .back_button, .frame_action_button, .close_button, .mini_button, .dropdown > .fui-dropdown-btn", 0, 17, 17, 8, 4, "box-shadow: none;");
            NineSlice(".button:hover, .button.hovered, .tool_button:hover, .tool_button.hovered, .back_button:hover, .frame_action_button:hover, .close_button:hover, .mini_button:hover, .dropdown > .fui-dropdown-btn:hover", 34, 17, 17, 8, 4, "box-shadow: 0 0 6px rgb(225 177 106 / 0.55);");
            NineSlice(".button:active, .tool_button:active, .back_button:active, .frame_action_button:active, .close_button:active, .mini_button:active", 51, 17, 17, 8, 4, "box-shadow: none;");

            // Confirm (green) buttons.
            NineSlice(".confirm_button", 68, 17, 17, 8, 4, "box-shadow: none;");
            NineSlice(".confirm_button:hover, .confirm_button.hovered", 102, 17, 17, 8, 4, "box-shadow: 0 0 6px rgb(135 216 139 / 0.55);");
            NineSlice(".confirm_button:active", 119, 17, 17, 8, 4, "box-shadow: none;");

            // Red buttons.
            NineSlice(".red_button, .red_back_button, .tool_button_red", 136, 17, 17, 8, 4, "box-shadow: none;");
            NineSlice(".red_button:hover, .red_button.hovered, .red_back_button:hover, .red_back_button.hovered, .tool_button_red:hover", 170, 17, 17, 8, 4, "box-shadow: 0 0 6px rgb(254 90 90 / 0.55);");
            NineSlice(".red_button:active, .red_back_button:active, .tool_button_red:active", 187, 17, 17, 8, 4, "box-shadow: none;");

            // Tabs & textboxes.
            NineSlice(".tab", 102, 0, 17, 8, 4, "box-shadow: none;");
            NineSlice(".tab:hover", 153, 0, 17, 8, 4, "box-shadow: none;");
            NineSlice(".tab.selected", 136, 0, 17, 8, 4, "box-shadow: none;");
            NineSlice(".textbox, .short_number_textfield", 248, 0, 17, 8, 4, "box-shadow: none;");
            NineSlice(".textbox:focus, .short_number_textfield:focus", 265, 0, 17, 8, 4, "box-shadow: none;");

            // Slot buttons (80x80 with 4px border -> 2px screen border).
            NineSlice(".slot_button, .slot_sized_button", 0, 736, 80, 4, 2, "box-shadow: none;");
            NineSlice(".slot_button:hover, .slot_button.hovered, .slot_sized_button:hover", 80, 736, 80, 4, 2, "box-shadow: 0 0 5px rgb(255 174 0 / 0.5);");
            NineSlice(".slot_button:active, .slot_sized_button:active", 160, 736, 80, 4, 2, "box-shadow: none;");
            NineSlice(".yellow_slot_button", 0, 656, 80, 4, 2, "box-shadow: none;");
            NineSlice(".yellow_slot_button:hover, .yellow_slot_button.hovered", 80, 656, 80, 4, 2, "box-shadow: 0 0 5px rgb(255 174 0 / 0.55);");
            NineSlice(".yellow_slot_button:active", 160, 656, 80, 4, 2, "box-shadow: none;");
            NineSlice(".red_slot_button", 240, 656, 80, 4, 2, "box-shadow: none;");
            NineSlice(".red_slot_button:hover, .red_slot_button.hovered", 320, 656, 80, 4, 2, "box-shadow: 0 0 5px rgb(255 166 123 / 0.55);");
            NineSlice(".red_slot_button:active", 400, 656, 80, 4, 2, "box-shadow: none;");
            NineSlice(".green_slot_button", 504, 136, 80, 4, 2, "box-shadow: none;");
            NineSlice(".green_slot_button:hover, .green_slot_button.hovered", 504, 216, 80, 4, 2, "box-shadow: 0 0 5px rgb(34 255 75 / 0.5);");
            NineSlice(".green_slot_button:active", 504, 296, 80, 4, 2, "box-shadow: none;");

            // Draggable header grip (stacked top 8x7, center 8x8, bottom 8x8 tiled horizontally).
            if (IconRecolor.ComposeVerticalStrip(sheet, (192, 8, 8, 7), (200, 8, 8, 8), (208, 8, 8, 8)) is { } gripPng)
            {
                css.Append(".draggable_space, .draggable_space_header { background: none; border: 0; border-radius: 0; opacity: 1; border-image: url(\"data:image/png;base64,")
                   .Append(Convert.ToBase64String(gripPng))
                   .AppendLine("\") 7 0 8 0 fill / 3.5px 0 4px 0 repeat stretch; }");
            }

            // Subheader frame (center 1x1 + bottom bevel 1x8).
            if (IconRecolor.ComposeVerticalStrip(sheet, (256, 25, 1, 1), (256, 26, 1, 8)) is { } subheaderPng)
            {
                css.Append(".subheader_frame { background: none; border: 0; box-shadow: none; border-image: url(\"data:image/png;base64,")
                   .Append(Convert.ToBase64String(subheaderPng))
                   .AppendLine("\") 0 0 8 0 fill / 0 0 4px 0 stretch; }");
            }

            var result = css.ToString();
            ChromeCssCache[sheetPath] = (info.LastWriteTimeUtc.Ticks, info.Length, result);
            sb.AppendLine(result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void AppendFontFace(StringBuilder sb, string family, int weight, string gameDataDir, string fileName)
    {
        var fontPath = Path.Combine(gameDataDir, "core", "fonts", fileName);
        if (!File.Exists(fontPath))
            fontPath = Path.Combine(gameDataDir, "core", "graphics", "fonts", fileName);

        try
        {
            if (!File.Exists(fontPath) || (File.GetAttributes(fontPath) & FileAttributes.ReparsePoint) != 0) return;
            var info = new FileInfo(fontPath);
            if (info.Length <= 0 || info.Length > 4 * 1024 * 1024) return;
            var b64 = Convert.ToBase64String(File.ReadAllBytes(fontPath));
            sb.Append("@font-face { font-family: \"").Append(family).Append("\"; font-weight: ").Append(weight)
              .Append("; font-style: normal; src: url(\"data:font/ttf;base64,").Append(b64).AppendLine("\") format(\"truetype\"); }");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsSafeRelPath(string rel)
    {
        if (string.IsNullOrWhiteSpace(rel) || rel.StartsWith('/') || rel.Contains('\\') || rel.Contains('\0')) return false;
        return rel.Split('/').All(part => part.Length > 0 && part != "." && part != "..");
    }

    private static bool IsUnavailable(Exception ex) =>
        ex is FmsException or IOException or UnauthorizedAccessException or JsonException or ArgumentException;
}
