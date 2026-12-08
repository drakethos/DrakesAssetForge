using Avalonia.Headless;
using Avalonia.Threading;
using DrakesForge.App.Services;
using DrakesForge.App.ViewModels;
using DrakesForge.App.Views;

namespace DrakesForge.App;

/// <summary>
/// Headless walk through the main flow on a scratch pack, saving a PNG per screen.
/// Used to check layouts without a desktop; never touches the user's own packs.
/// </summary>
internal static class Screenshots
{
    public static int Run(string outDir)
    {
        Directory.CreateDirectory(outDir);
        // Scratch run: read the user's settings for context, never write them.
        AppSettings.Load();
        AppSettings.ReadOnly = true;
        var scratch = Path.Combine(Path.GetTempPath(), "forge-screens-pack");
        if (Directory.Exists(scratch))
            Directory.Delete(scratch, true);

        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessEntry));
        return session.Dispatch(async () =>
        {
            var vm = new MainViewModel { LivePush = false };
            var window = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
            window.Show();

            vm.OpenValheim(null);
            vm.Pack = PackProject.Create(scratch, "ScreenshotPack", "Bronze Builds", "DrakeMods");
            vm.GoTo(Step.Browse);

            // Browse: shortlist three things (search falls back to everything), then preview the iron gate.
            vm.Browse.Search = "iron_grate";
            await Settle(window, 6000);
            foreach (var name in new[] { "iron_grate", "woodiron_pole", "SwordBronze" })
            {
                vm.Browse.Search = name;
                await Settle(window, 300);
                var tile = vm.Browse.Results.FirstOrDefault(t => t.Name == name);
                if (tile != null && !tile.InList)
                    vm.Browse.Toggle(tile);
            }

            vm.Browse.Search = "grate";
            await Settle(window, 300);
            vm.Browse.Selected = vm.Browse.Results.FirstOrDefault(t => t.Name == "iron_grate");
            await Settle(window, 5000);
            Save(window, outDir, "1-browse");

            vm.Browse.SetModeCommand.Execute("Materials");
            await Settle(window, 400);
            Save(window, outDir, "1b-browse-materials");
            vm.Browse.SetModeCommand.Execute("Model");

            // Import: pole becomes a source, sword a reskin.
            vm.GoTo(Step.Import);
            await Settle(window, 2000);
            var pole = vm.Import.Rows.FirstOrDefault(r => r.Entry.Name == "woodiron_pole");
            if (pole != null)
                pole.Mode = ImportMode.Source;
            var sword = vm.Import.Rows.FirstOrDefault(r => r.Entry.Name == "SwordBronze");
            if (sword != null)
                sword.Mode = ImportMode.Reskin;
            await Settle(window, 300);
            Save(window, outDir, "2-import");

            // Workspace: tint the gate's bars bronze.
            vm.Import.ImportAllCommand.Execute(null);
            await Settle(window, 2500);
            var editor = vm.Workspace.Editor;
            var bars = editor?.Materials.FirstOrDefault(m => m.Target == "metalwall");
            if (editor != null && bars != null)
            {
                editor.SelectedMaterial = bars;
                bars.SetTintCommand.Execute("#C48A48");
                bars.GlossOn = true;
                bars.Gloss = 0.65;
            }

            await Settle(window, 1200);
            Save(window, outDir, "3-workspace-look");

            if (editor != null)
            {
                editor.Tab = "Snap";
                editor.SnapMode = "add";
                editor.AddSnapPointCommand.Execute(null);
            }

            await Settle(window, 800);
            Save(window, outDir, "3b-workspace-snap");

            // Collision: the base's outlines, then a fitted box with its top face dragged down.
            if (editor != null)
                editor.Tab = "Collision";
            await Settle(window, 600);
            Save(window, outDir, "3g-collision-base");
            if (editor != null)
            {
                editor.CollisionMode = "box";
                var top = editor.Markers?.FirstOrDefault(m => m.Label == "top");
                if (top is { } handle)
                    editor.MoveMarker(handle.Id, handle.UnityPosition - new System.Numerics.Vector3(0, 0.5f, 0), "y");
                Console.WriteLine($"collision box: centre ({editor.BoxCenterX}, {editor.BoxCenterY}, {editor.BoxCenterZ}) size ({editor.BoxSizeX}, {editor.BoxSizeY}, {editor.BoxSizeZ})");
            }
            await Settle(window, 600);
            Save(window, outDir, "3h-collision-box");

            // Components: change WearNTear health and material type, then search.
            if (editor != null)
            {
                editor.Tab = "Components";
                await Settle(window, 600);
                Save(window, outDir, "3d-components");
                editor.Components.Search = "health";
                await Settle(window, 400);
                var health = editor.Components.Results.FirstOrDefault(e => e.Node.Path == "m_health" && e.Component == "WearNTear");
                if (health != null)
                    health.Text = "3500";
                await Settle(window, 400);
                Save(window, outDir, "3e-components-search");
                editor.Components.Search = "";
            }

            // Material picker over the workspace.
            if (editor != null && bars != null)
            {
                editor.Tab = "Look";
                editor.OpenMaterialPicker(bars);
                await Settle(window, 300);
                var picker = vm.Workspace.Picker;
                if (picker != null)
                {
                    picker.Scope = "All";
                    picker.Search = "wood_wall";
                    await Settle(window, 600);
                    picker.Selected = picker.Results.FirstOrDefault();
                    await Settle(window, 3000);
                    Save(window, outDir, "3f-material-picker");
                    picker.CancelCommand.Execute(null);
                }
            }

            if (editor != null)
                editor.Tab = "Recipe";
            await Settle(window, 400);
            Save(window, outDir, "3c-workspace-recipe");

            editor?.SaveNow();

            // Armour: worn view, body material textures, armour-look picker.
            var dress = new Format.ItemRecipe { Id = "screens_dress", Base = "ArmorDress7", Kind = Format.RecipeKind.Item, Name = "Wedding Dress" };
            vm.Pack!.SaveRecipe(dress);
            vm.Workspace.Reload(dress);
            await Settle(window, 4000);
            if (vm.Workspace.Editor is { } dressEditor && dressEditor.Materials.FirstOrDefault(m => m.IsArmor) is { } body)
            {
                Save(window, outDir, "5-dress-worn");
                dressEditor.SelectedMaterial = body;
                await Settle(window, 3000);
                Save(window, outDir, "5b-dress-body");
                dressEditor.OpenMaterialPicker(body);
                await Settle(window, 300);
                if (vm.Workspace.Picker is { } armorPicker)
                {
                    armorPicker.Search = "ArmorIronChest";
                    await Settle(window, 500);
                    armorPicker.Selected = armorPicker.Results.FirstOrDefault();
                    await Settle(window, 3500);
                    Save(window, outDir, "5c-armor-picker");
                    armorPicker.CancelCommand.Execute(null);
                }
            }

            // Ward clone: blue fire and runes, no warding, plus a Rigidbody.
            var ward = new Format.ItemRecipe { Id = "screens_ward", Base = "guard_stone", Kind = Format.RecipeKind.Piece, Name = "Blue Ward" };
            vm.Pack!.SaveRecipe(ward);
            vm.Workspace.Reload(ward);
            await Settle(window, 4000);
            if (vm.Workspace.Editor is { } wardEditor)
            {
                wardEditor.LightColorOn = true;
                wardEditor.LightColor = "#66AAFF";
                wardEditor.LightIntensity = 1.5;
                wardEditor.FlameTintOn = true;
                wardEditor.FlameTint = "#4C8CFF";
                if (wardEditor.Materials.FirstOrDefault(m => m.HasEmission && !m.IsAll) is { } runes)
                {
                    wardEditor.SelectedMaterial = runes;
                    runes.EmissionOn = true;
                    runes.EmissionColor = "#66AAFF";
                    runes.EmissionStrength = 2.5;
                }

                await Settle(window, 1500);
                Save(window, outDir, "7-ward-fire");

                wardEditor.Tab = "Components";
                await Settle(window, 1500);
                if (wardEditor.Components.Components.OfType<ComponentCard>().FirstOrDefault(c => c.Label == "PrivateArea") is { } privateArea)
                {
                    foreach (var card in wardEditor.Components.Components)
                        card.IsExpanded = false;
                    privateArea.AskRemoveCommand.Execute(null);
                    await Settle(window, 400);
                    Save(window, outDir, "7b-ward-remove-confirm");
                    privateArea.ConfirmRemoveCommand.Execute(null);
                }

                await wardEditor.Components.OpenAddCommand.ExecuteAsync(null);
                await Settle(window, 1500);
                Save(window, outDir, "7c-ward-add");
                wardEditor.Components.AddSearch = "Rigidbody";
                await Settle(window, 200);
                if (wardEditor.Components.AddResults.FirstOrDefault() is { } rigid)
                    await rigid.AddCommand.ExecuteAsync(null);
                await Settle(window, 1000);
                foreach (var card in wardEditor.Components.Components.OfType<ComponentCard>().Where(c => c.Label != "Rigidbody"))
                    card.IsExpanded = false;
                await Settle(window, 600);
                Save(window, outDir, "7d-ward-components");
                wardEditor.SaveNow();
            }

            // Sprites: a swallowtail banner (drawn here, alpha cut out) hung on the iron-wood pole.
            var bannerFile = "textures/screens_banner.png";
            var banner = Banner(96, 192);
            Images.SavePng(banner, vm.Pack!.FullPath(bannerFile)!);
            var bannerPole = new Format.ItemRecipe { Id = "screens_banner_pole", Base = "woodiron_pole", Kind = Format.RecipeKind.Piece, Name = "Banner Pole" };
            vm.Pack!.SaveRecipe(bannerPole);
            vm.Workspace.Reload(bannerPole);
            await Settle(window, 4000);
            if (vm.Workspace.Editor is { } poleEditor)
            {
                var row = poleEditor.AddSprite(bannerFile, banner);
                row.Height = 1.2;
                row.Y = 0.5;
                row.Z = -0.12;
                await Settle(window, 1200);
                Save(window, outDir, "8-sprite-banner");
                poleEditor.SaveNow();
            }

            // Kitbash: the swamp key, bigger, with a skull on its end (borrowed from the skeleton trophy).
            var skullKey = new Format.ItemRecipe { Id = "screens_skullkey", Base = "CryptKey", Kind = Format.RecipeKind.Item, Name = "Skull Key" };
            vm.Pack!.SaveRecipe(skullKey);
            vm.Workspace.Reload(skullKey);
            await Settle(window, 4000);
            if (vm.Workspace.Editor is { } keyEditor)
            {
                keyEditor.ModelScale = 1.5;
                keyEditor.AddPartCommand.Execute(null);
                if (vm.Workspace.Picker is { } partPicker)
                {
                    partPicker.CancelCommand.Execute(null);
                    vm.Workspace.Picker = null;
                }

                // Same as picking it in the dialog.
                var addPart = typeof(ItemEditorViewModel).GetMethod("AddPartRow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                var skull = (PartRow)addPart.Invoke(keyEditor, new object[] { new PartRow("TrophySkeleton"), new List<Format.MaterialOverride>() })!;
                await Settle(window, 3000);
                skull.Z = 0.5;
                skull.Y = 0.03;
                skull.RotY = 180;
                skull.Scale = 0.55;
                keyEditor.SelectedPart = skull;
                if (skull.Materials.FirstOrDefault(m => m.Target == "Skeleton") is { } bone)
                {
                    bone.TintOn = true;
                    bone.Tint = "#B8E0A0";
                }

                await Settle(window, 1500);
                Save(window, outDir, "10-kitbash-skullkey");
                keyEditor.SaveNow();
                Console.WriteLine("kitbash recipe: " + File.ReadAllText(vm.Pack!.RecipePath(skullKey)).Replace("\n", " ").Replace("  ", ""));
            }

            // Duplicate, then copy + paste (a second copy under the next free id).
            vm.Workspace.Selected = vm.Workspace.Items.FirstOrDefault(i => i.Recipe.Id == "screens_banner_pole");
            await Settle(window, 500);
            vm.Workspace.DuplicateCommand.Execute(null);
            await Settle(window, 800);
            await vm.Workspace.CopyCommand.ExecuteAsync(null);
            await vm.Workspace.PasteCommand.ExecuteAsync(null);
            await Settle(window, 800);
            Console.WriteLine("after duplicate/paste: " + string.Join(", ", vm.Pack!.Recipes.Where(r => r.Id.StartsWith("screens_banner_pole")).Select(r => $"{r.Id} '{r.Name}' sprites={r.Look.Sprites.Count}")));
            Save(window, outDir, "8b-duplicate");

            // Remove the open item while an edit is still waiting to autosave: it must stay gone.
            vm.Workspace.Selected = vm.Workspace.Items.FirstOrDefault(i => i.Recipe.Id == "screens_banner_pole_copy2");
            await Settle(window, 800);
            if (vm.Workspace.Editor is { } doomed)
            {
                doomed.Name = "Edited before removal";
                var doomedPath = vm.Pack!.RecipePath(doomed.Recipe);
                vm.Workspace.DeleteSelectedCommand.Execute(null);
                await Settle(window, 1500);
                Console.WriteLine($"remove check: in pack={vm.Pack.Recipes.Any(r => r.Id == "screens_banner_pole_copy2")}, " +
                                  $"in list={vm.Workspace.Items.Any(i => i.Recipe.Id == "screens_banner_pole_copy2")}, file exists={File.Exists(doomedPath)}");
            }

            // Hold pose: a key held a little forward and turned, with a rock beside it for scale.
            var holdKey = new Format.ItemRecipe { Id = "screens_holdkey", Base = "CryptKey", Kind = Format.RecipeKind.Item, Name = "Hold Key" };
            vm.Pack!.SaveRecipe(holdKey);
            vm.Workspace.Reload(holdKey);
            await Settle(window, 4000);
            if (vm.Workspace.Editor is { } hold)
            {
                hold.HoldX = 0.05m;
                hold.HoldY = -0.08m;
                hold.HoldZ = 0.1m;
                hold.HoldRotX = -30m;
                hold.HoldRotY = 90m;
                hold.HoldScaleX = 1.2m;
                hold.HoldScaleY = 1m;
                hold.HoldScaleZ = 0.8m;
                await Settle(window, 2000);
                Save(window, outDir, "11-hold-pose");
                hold.SaveNow();
                Console.WriteLine("hold recipe: " + File.ReadAllText(vm.Pack!.RecipePath(holdKey)).Replace("\n", " ").Replace("  ", ""));
            }

            // Snap tool on a "paper" piece: floor base hidden, a standing sprite, auto-detected points, one dragged up.
            var paper = new Format.ItemRecipe { Id = "screens_paper", Base = "wood_floor_1x1", Kind = Format.RecipeKind.Piece, Name = "Paper" };
            vm.Pack!.SaveRecipe(paper);
            vm.Workspace.Reload(paper);
            await Settle(window, 4000);
            if (vm.Workspace.Editor is { } paperEditor)
            {
                paperEditor.HideMesh = true;
                var sheet = paperEditor.AddSprite(bannerFile, banner);
                sheet.Height = 1.4;
                paperEditor.Tab = "Snap";
                paperEditor.AutoSnapCommand.Execute("Detect");
                await Settle(window, 600);
                paperEditor.SelectMarker(1);
                paperEditor.SnapConstraint = "y";
                var start = paperEditor.SnapPoints[1].Position;
                paperEditor.MoveMarker(1, start + new System.Numerics.Vector3(0, 0.66f, 0), "y"); // lands near the middle (0.7): sticks to it
                await Settle(window, 800);
                Save(window, outDir, "9-snap-tool");
                Console.WriteLine("snap points: " + string.Join(" | ", paperEditor.SnapPoints.Select(r => $"#{r.Number} {r.Label} ({r.X}, {r.Y}, {r.Z})")));

                // Screen <-> 3D round trip, as the viewport uses for dragging.
                if (paperEditor.Parts is { } shown)
                {
                    var projection = Valheim.SoftwareRenderer.Project(shown, new Valheim.OrbitCamera(), 800, 600);
                    var p = paperEditor.SnapPoints[0].Position;
                    var s = projection.ToScreen(p)!.Value;
                    var (o, d) = projection.Ray(s.X, s.Y);
                    var miss = System.Numerics.Vector3.Cross(p - o, d).Length();
                    Console.WriteLine($"ray round trip miss: {miss:0.#####} m");
                }

                paperEditor.SaveNow();
            }

            vm.GoTo(Step.Publish);
            await Settle(window, 600);
            vm.Publish.MakeIconCommand.Execute(null);
            vm.Publish.GenerateReadmeCommand.Execute(null);
            await Settle(window, 500);
            Save(window, outDir, "4-publish");

            vm.Publish.SetOutputCommand.Execute("code");
            vm.Publish.CodeFolder = Path.Combine(Path.GetTempPath(), "forge-screens-code");
            vm.Publish.GenerateCodeCommand.Execute(null);
            await Settle(window, 500);
            Save(window, outDir, "4b-publish-code");

            vm.Publish.SetOutputCommand.Execute("plain");
            vm.Publish.CodeFolder = Path.Combine(Path.GetTempPath(), "forge-screens-plain");
            await vm.Publish.GenerateCodeCommand.ExecuteAsync(null);
            await Settle(window, 500);
            Save(window, outDir, "4c-publish-plain");

            vm.OpenSettingsCommand.Execute(null);
            await Settle(window, 500);
            Save(window, outDir, "6-settings");
            vm.Settings = null;

            Console.WriteLine($"Screens in {outDir}; scratch pack in {scratch}");
            foreach (var file in Directory.GetFiles(Path.Combine(scratch, "items")))
                Console.WriteLine($"--- {Path.GetFileName(file)}\n{File.ReadAllText(file)}");
            vm.Dispose();
            return 0;
        }, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>Red banner with a swallowtail cut (transparent) and a gold disc, BGRA.</summary>
    private static Valheim.RgbaImage Banner(int w, int h)
    {
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var o = (y * w + x) * 4;
            // Image rows run top to bottom: the V notch is at the bottom.
            var notch = y > h * 0.8 && Math.Abs(x - w / 2.0) < (y - h * 0.8) * (w / 2.0) / (h * 0.2);
            if (notch)
                continue; // alpha 0: cut out
            var dx = x - w / 2.0;
            var dy = y - h * 0.38;
            var gold = dx * dx + dy * dy < (w * 0.28) * (w * 0.28);
            var border = x < 5 || x >= w - 5 || y < 5;
            px[o] = (byte)(gold ? 40 : border ? 30 : 36);
            px[o + 1] = (byte)(gold ? 180 : border ? 140 : 32);
            px[o + 2] = (byte)(gold ? 230 : border ? 200 : 160);
            px[o + 3] = 255;
        }

        return new Valheim.RgbaImage { Width = w, Height = h, Bgra = px };
    }

    /// <summary>Lets background loads finish and the UI catch up.</summary>
    /// <summary>
    /// Animation playback and pack-list exports: the Boar walking in Browse; then, on a scratch copy of
    /// <paramref name="packToCopy"/>, a creature with a rigged model file walking in the editor, and Export all.
    /// </summary>
    public static int RunAnimation(string outDir, string? packToCopy)
    {
        Directory.CreateDirectory(outDir);
        AppSettings.Load();
        AppSettings.ReadOnly = true;
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessEntry));
        return session.Dispatch(async () =>
        {
            var vm = new MainViewModel { LivePush = false };
            var window = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
            window.Show();
            vm.OpenValheim(null);
            vm.GoTo(Step.Browse);
            vm.Browse.Search = "Boar";
            await Settle(window, 6000);
            vm.Browse.Selected = vm.Browse.Results.FirstOrDefault(t => t.Name == "Boar");
            await Settle(window, 5000);
            var player = vm.Browse.Preview?.Player;
            Console.WriteLine($"browse: {player?.Animations.Count ?? 0} animations listed");
            if (player != null)
            {
                player.Selected = "BWalk";
                await Settle(window, 1500);
                Console.WriteLine($"browse: playing={player.IsPlaying} time={player.Time:0.00}/{player.Length:0.00} note={player.Note}");
                Save(window, outDir, "a1-browse-boar-walk");
                player.TogglePlayCommand.Execute(null);
                player.Time = 0.5;
                await Settle(window, 300);
                Save(window, outDir, "a2-browse-boar-paused");
            }

            // Fold PIECES and ITEMS (clicking a header), leaving CREATURES.
            foreach (var header in new[] { "PIECES", "ITEMS" })
            {
                vm.Browse.SelectedCategory = vm.Browse.Categories.FirstOrDefault(c => c.Label == header);
                await Settle(window, 200);
            }
            vm.Browse.SelectedCategory = vm.Browse.Categories.FirstOrDefault(c => c.Label == "All creatures");
            await Settle(window, 300);
            Console.WriteLine("categories shown: " + string.Join(", ", vm.Browse.Categories.Select(c => c.IsHeader ? c.Arrow + c.Label : c.Label)));
            vm.Browse.Search = "Troll";
            await Settle(window, 500);
            vm.Browse.Selected = vm.Browse.Results.FirstOrDefault(t => t.Name == "Troll");
            await Settle(window, 5000);
            if (vm.Browse.Preview?.Player is { } troll)
            {
                troll.Selected = troll.Animations.FirstOrDefault(a => a != AnimationPlayer.RestPose) ?? AnimationPlayer.RestPose;
                await Settle(window, 1500);
                Console.WriteLine($"troll: {troll.Selected} playing={troll.IsPlaying} note={troll.Note}");
                Save(window, outDir, "a3-browse-troll-humanoid");
                // Unfold them again (the harness never saves settings, but leave the screen as found).
                foreach (var header in new[] { "PIECES", "ITEMS" })
                {
                    vm.Browse.SelectedCategory = vm.Browse.Categories.FirstOrDefault(c => c.Label == header);
                    await Settle(window, 200);
                }
                Console.WriteLine("after unfolding: " + vm.Browse.Categories.Count + " rows, filter still creatures: " + (vm.Browse.Results.FirstOrDefault()?.Entry.Kind));
            }

            if (packToCopy != null)
            {
                var scratch = Path.Combine(Path.GetTempPath(), "forge-screens-anim-pack");
                if (Directory.Exists(scratch))
                    Directory.Delete(scratch, true);
                CopyDirectory(packToCopy, scratch);
                vm.Pack = PackProject.Open(scratch);
                vm.GoTo(Step.Workspace);
                await Settle(window, 1000);
                vm.Workspace.Selected = vm.Workspace.Items.FirstOrDefault(i => i.Recipe.Id == "forge_test_longboar");
                await Settle(window, 6000);
                var editor = vm.Workspace.Editor;
                Console.WriteLine($"editor: {editor?.Id} player={(editor?.Player == null ? "none" : $"{editor.Player.Animations.Count} animations")}");
                if (editor?.Player is { } ep)
                {
                    ep.Selected = "BRun";
                    await Settle(window, 1500);
                    Console.WriteLine($"editor: playing={ep.IsPlaying} time={ep.Time:0.00} note={ep.Note}");
                    Save(window, outDir, "a4-editor-longboar-run");
                    ep.Stop();
                }
                if (editor != null)
                {
                    vm.Workspace.ExportAllCommand.Execute(null);
                    await Settle(window, 6000);
                    Console.WriteLine($"export: {vm.Status}");
                    Console.WriteLine($"export folder: {editor.ExportFolder}");
                    if (Directory.Exists(editor.ExportFolder))
                        foreach (var f in Directory.GetFiles(editor.ExportFolder, "*", SearchOption.AllDirectories))
                            Console.WriteLine($"  {Path.GetRelativePath(editor.ExportFolder, f)} {new FileInfo(f).Length:N0} bytes");
                }
            }
            return 0;
        }, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), true);
    }

    private static async Task Settle(MainWindow window, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(50);
        }
    }

    private static void Save(MainWindow window, string dir, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        if (window.CaptureRenderedFrame() is { } frame)
            Images.SavePng(Images.FromBitmap(frame), Path.Combine(dir, name + ".png"));
    }
}
