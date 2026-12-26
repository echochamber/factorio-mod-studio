using System.IO.Compression;
using System.Net;
using System.Text.Json;
using FactorioModStudio.Core;
using FactorioModStudio.Server;
using Xunit;

namespace FactorioModStudio.Tests;

public class MenuDesignerTests
{
    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "examples", "hello-mod"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found above " + AppContext.BaseDirectory);
    }

    private static async Task<RunningUi> Start(TempDir project, string? factorioExecutable = null)
    {
        var context = new ProjectContext(project.Path, new ProjectConfig(), configFileExists: false);
        return await UiServer.StartAsync(context, new UiOptions(Port: 0, FactorioExecutable: factorioExecutable));
    }

    [Theory]
    [InlineData("menus/trade-offer.fui.lua", true, false, "lua")]
    [InlineData("menus/panel.fui.html", true, false, "html")]
    [InlineData("menus/panel.fui.yaml", true, false, "yaml")]
    [InlineData("menus/panel.fui.yml", true, false, "yaml")]
    [InlineData("menus/trade-offer.preview.lua", false, true, null)]
    [InlineData("control.lua", false, false, null)]
    [InlineData(".fui.lua", false, false, null)]
    [InlineData("menus/.fui.lua", false, false, null)]
    [InlineData("menus/.preview.lua", false, false, null)]
    public void MenuBlueprints_ClassifiesPathsAndFormats(string path, bool isBlueprint, bool isPreview, string? format)
    {
        Assert.Equal(isBlueprint, MenuBlueprints.IsBlueprintPath(path));
        Assert.Equal(isPreview, MenuBlueprints.IsPreviewScriptPath(path));
        Assert.Equal(isBlueprint || isPreview, MenuBlueprints.IsMenuSourcePath(path));
        Assert.Equal(format, MenuBlueprints.FormatOf(path));
    }

    [Fact]
    public void BlueprintAndPreviewFiles_AreNotReportedUnused_NotScannedAsPrototypes_AndExcludedFromPack()
    {
        using var mod = Fixtures.ValidMod();
        mod.Write("locale/en/my-mod.cfg", "[mod-name]\nmy-mod=My Mod\n\n[mod-description]\nmy-mod=Desc\n");
        mod.Write("menus/trade-offer.fui.lua", """
            return {
              root = {
                type = "frame",
                name = "market_window",
                caption = "Offer",
                children = {
                  { type = "button", name = "accept_btn", style = "confirm_button", caption = "Accept" }
                }
              }
            }
            """);
        mod.Write("menus/trade-offer.preview.lua", "on(\"on_gui_click\", function() end)\n");
        mod.Write("menus/alt.fui.yaml", "type: frame\nname: alt_win\n");
        mod.Write(".factorio-ui-kit/pack.json", "{\"icons\":{}}\n");
        mod.Write("scripts/menus/trade-offer.lua", "return { build = function() end }\n");
        mod.Write("control.lua", "local ui = require(\"scripts.menus.trade-offer\")\n");

        var overview = ModInspector.Inspect(mod.Path);
        Assert.DoesNotContain(overview.Files, f => f.Path.StartsWith(".factorio-ui-kit/", StringComparison.Ordinal));
        Assert.Empty(overview.Prototypes);
        Assert.Empty(overview.Issues.Where(i => i.Severity == Severity.Error));

        var fuiFile = overview.Files.Single(f => f.Path == "menus/trade-offer.fui.lua");
        Assert.Equal("Menu Designer blueprint", fuiFile.Role);
        Assert.False(fuiFile.Unused);

        var previewFile = overview.Files.Single(f => f.Path == "menus/trade-offer.preview.lua");
        Assert.Equal("Menu Designer preview script", previewFile.Role);
        Assert.False(previewFile.Unused);

        using var outDir = new TempDir();
        var packed = ModPackager.Pack(mod.Path, outDir.Path);
        Assert.True(packed.Success);

        using var zip = ZipFile.OpenRead(packed.ArchivePath!);
        var entryNames = zip.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("my-mod_1.2.3/scripts/menus/trade-offer.lua", entryNames);
        Assert.DoesNotContain(entryNames, n => n.EndsWith(".fui.lua", StringComparison.Ordinal));
        Assert.DoesNotContain(entryNames, n => n.EndsWith(".fui.yaml", StringComparison.Ordinal));
        Assert.DoesNotContain(entryNames, n => n.EndsWith(".preview.lua", StringComparison.Ordinal));
        Assert.DoesNotContain(entryNames, n => n.Contains(".factorio-ui-kit", StringComparison.Ordinal));
    }

    [Fact]
    public void SharedTradeOfferMenuExample_PassesValidationAndPackaging()
    {
        var exampleDir = Path.Combine(RepoRoot(), "examples", "trade-offer-menu");
        Assert.True(Directory.Exists(exampleDir), "examples/trade-offer-menu directory missing");

        var overview = ModInspector.Inspect(exampleDir);
        Assert.Empty(overview.Issues.Where(i => i.Severity == Severity.Error));
        Assert.Contains(overview.Files, f => f.Path == "menus/trade-offer.fui.lua" && f.Unused == false);
        Assert.Contains(overview.Files, f => f.Path == "menus/trade-offer.preview.lua" && f.Unused == false);

        using var outDir = new TempDir();
        var packed = ModPackager.Pack(exampleDir, outDir.Path);
        Assert.True(packed.Success);
    }

    [Fact]
    public async Task ServesMenuDesignerEmbedAssets_WithIsolatedIframeCsp()
    {
        using var mod = Fixtures.ValidMod();
        await using var ui = await Start(mod);
        using var http = new HttpClient { BaseAddress = new Uri(ui.Url) };

        using var index = await http.GetAsync("/");
        var rootCsp = string.Join(",", index.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("frame-src 'self'", rootCsp);
        Assert.DoesNotContain("unsafe-inline", rootCsp);

        using var frame = await http.GetAsync("/menu-designer.html");
        Assert.Equal(HttpStatusCode.OK, frame.StatusCode);
        var frameCsp = string.Join(",", frame.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("frame-ancestors 'self'", frameCsp);
        Assert.Contains("wasm-unsafe-eval", frameCsp);
        Assert.Contains("style-src 'self' 'unsafe-inline'", frameCsp);

        foreach (var asset in new[] { "/menus-logic.js", "/menus-view.js", "/menu-designer-embed.js", "/menu-designer-embed.css", "/menu-designer-glue.wasm" })
        {
            using var res = await http.GetAsync(asset);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }
    }

    [Fact]
    public async Task UiKitEndpoint_SynthesizesManifest_CropsMipmapIcons_AndBlocksTraversal()
    {
        using var mod = Fixtures.ValidMod();
        using var game = new TempDir();
        game.Write("data/base/info.json", """{"name":"base","version":"2.0.28","title":"Base","author":"Wube"}""");
        game.Write("data/base/data.lua", """
            data:extend({
              { type = "item", name = "electronic-circuit", icon = "__base__/graphics/icons/electronic-circuit.png", icon_size = 64 }
            })
            """);
        game.Write("data/core/fonts/TitilliumWeb-Regular.ttf", "fake-ttf-bytes");
        var guiSheetPath = game.Combine("data", "core", "graphics", "gui-new.png");
        Directory.CreateDirectory(Path.GetDirectoryName(guiSheetPath)!);
        File.WriteAllBytes(guiSheetPath, PngEncoder.Encode(256, 64, new byte[256 * 64 * 4]));

        // Write a 128x64 RGBA mipmap sheet so MenuDesignerApi crops it to a square 64x64 mip-0 PNG.
        var mipPixels = new byte[128 * 64 * 4];
        for (var i = 0; i < mipPixels.Length; i += 4)
        {
            mipPixels[i] = 40;
            mipPixels[i + 1] = 180;
            mipPixels[i + 2] = 90;
            mipPixels[i + 3] = 255;
        }
        var iconPath = game.Combine("data", "base", "graphics", "icons", "electronic-circuit.png");
        Directory.CreateDirectory(Path.GetDirectoryName(iconPath)!);
        File.WriteAllBytes(iconPath, PngEncoder.Encode(128, 64, mipPixels));

        await using var ui = await Start(mod, factorioExecutable: game.Combine("bin", "x64", "factorio"));
        using var http = new HttpClient { BaseAddress = new Uri(ui.Url) };

        using var statusRes = await http.GetAsync("/api/mods/project/ui-kit/status");
        statusRes.EnsureSuccessStatusCode();
        var status = JsonDocument.Parse(await statusRes.Content.ReadAsStringAsync()).RootElement;
        Assert.True(status.GetProperty("available").GetBoolean());
        Assert.Equal("/api/mods/project/ui-kit", status.GetProperty("baseUri").GetString());

        using var packRes = await http.GetAsync("/api/mods/project/ui-kit/pack.json");
        packRes.EnsureSuccessStatusCode();
        var pack = JsonDocument.Parse(await packRes.Content.ReadAsStringAsync()).RootElement;
        var iconEntry = pack.GetProperty("icons").GetProperty("item/electronic-circuit");
        var relFile = iconEntry.GetProperty("file").GetString()!;

        using var iconRes = await http.GetAsync("/api/mods/project/ui-kit/" + relFile);
        iconRes.EnsureSuccessStatusCode();
        Assert.Equal("image/png", iconRes.Content.Headers.ContentType?.MediaType);
        Assert.Contains("max-age=300", iconRes.Headers.CacheControl?.ToString() ?? "");
        var cropped = IconRecolor.Decode(await iconRes.Content.ReadAsByteArrayAsync());
        Assert.NotNull(cropped);
        Assert.Equal(64, cropped!.Width);
        Assert.Equal(64, cropped.Height);

        using var cssRes = await http.GetAsync("/api/mods/project/ui-kit/kit.css");
        cssRes.EnsureSuccessStatusCode();
        var css = await cssRes.Content.ReadAsStringAsync();
        Assert.Contains(".confirm_button", css);
        Assert.Contains("@font-face { font-family: \"fui-default\";", css);
        Assert.Contains("border-image: url(\"data:image/png;base64,", css);

        using var instStatusRes = await http.GetAsync("/api/mods/project/ui-kit/status?installation=custom-1");
        instStatusRes.EnsureSuccessStatusCode();
        var instStatus = JsonDocument.Parse(await instStatusRes.Content.ReadAsStringAsync()).RootElement;
        var instBase = instStatus.GetProperty("baseUri").GetString();
        Assert.Equal("/api/mods/project/ui-kit/inst/custom-1", instBase);
        using var instPackRes = await http.GetAsync(instBase + "/pack.json");
        instPackRes.EnsureSuccessStatusCode();

        using var traversal = await http.GetAsync("/api/mods/project/ui-kit/icons/game-base/../../secret.png");
        Assert.True(traversal.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound);
    }
}
