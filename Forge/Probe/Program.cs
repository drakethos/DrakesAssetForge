using System.Diagnostics;
using DrakesForge.Valheim;

var install = ValheimInstall.Find(Environment.CurrentDirectory) ?? throw new InvalidOperationException("Valheim not found.");
var sw = Stopwatch.StartNew();
var catalog = VanillaCatalog.Load(install);
Console.WriteLine($"Catalog: {catalog.Entries.Count} prefabs ({catalog.Entries.Count(e => e.Kind == VanillaKind.Item)} items, {catalog.Entries.Count(e => e.Kind == VanillaKind.Piece)} pieces) in {sw.ElapsedMilliseconds} ms");
foreach (var g in catalog.Entries.GroupBy(e => (e.Kind, e.Category)).OrderBy(g => g.Key.Kind).ThenByDescending(g => g.Count()).Take(14))
    Console.WriteLine($"  {g.Key.Kind,-5} {(g.Key.Category.Length == 0 ? "(top)" : g.Key.Category),-16} {g.Count()}");

if (args.Length > 1 && args[0] == "diag")
{
    Diag.Run(catalog, args[1]);
    return;
}

using var session = new AssetSession(catalog);
if (args.Length > 1 && args[0] == "animsurvey")
{
    foreach (var name in args.Skip(1))
    {
        if (!catalog.ByName.TryGetValue(name, out var e)) { Console.WriteLine($"{name}: not found"); continue; }
        try
        {
            var info = PrefabReader.Inspect(session, e);
            var decoded = info.Animations.Select(a => PreviewLoader.LoadAnimation(session, info, a)).ToList();
            var withTracks = decoded.Count(d => d.Tracks.Count > 0);
            Console.WriteLine($"{name,-16} animator '{info.AnimatorPath}': {info.Animations.Count} clips, {withTracks} with bone tracks, max tracks {(decoded.Count > 0 ? decoded.Max(d => d.Tracks.Count) : 0)}, unknown {(decoded.Count > 0 ? decoded.Max(d => d.UnknownBones) : 0)}");
        }
        catch (Exception ex) { Console.WriteLine($"{name}: {ex.GetType().Name} {ex.Message}"); }
    }
    return;
}
if (args.Length > 3 && args[0] == "pose")
{
    Render.Pose(session, catalog.ByName[args[1]], args[2], args[3]);
    return;
}
if (args.Length > 1 && args[0] == "anim")
{
    AnimProbe.Run(session, catalog.ByName[args[1]], args.Length > 2 ? args[2] : null);
    return;
}
if (args.Length > 1 && args[0] == "skin")
{
    var m = PreviewLoader.Load(session, catalog.ByName[args[1]], maxTextureSize: 16).Model!;
    foreach (var p in m.Parts)
    {
        var sums = Enumerable.Range(0, p.Weights.Length / 4).Select(v => p.Weights.Skip(v * 4).Take(4).Sum()).ToList();
        Console.WriteLine($"part {p.Name}: verts {p.Positions.Length / 3}, skin {p.Skin}, weights {(sums.Count > 0 ? $"sum {sums.Min():0.###}..{sums.Max():0.###}, max joint {p.Joints.Max()}" : "none")}");
    }
    foreach (var k in m.Skins)
    {
        Console.WriteLine($"skin {k.RendererPath}: {k.Bones.Count} bones, root {k.RootBone}");
        // Bind check: the bone's root-space transform times its bind pose should be ~identity when the prefab is in bind pose.
        var worst = 0f;
        for (var i = 0; i < k.Bones.Count; i++)
        {
            var t = m.Transforms.First(x => x.Path == k.Bones[i]);
            var e = k.BindPoses[i] * t.ToRoot;
            var d = Math.Abs(e.M11 - 1) + Math.Abs(e.M22 - 1) + Math.Abs(e.M33 - 1) + Math.Abs(e.M41) + Math.Abs(e.M42) + Math.Abs(e.M43);
            worst = Math.Max(worst, d);
        }
        Console.WriteLine($"  bind vs prefab pose, worst error {worst:0.####}; bones: {string.Join(", ", k.Bones.Take(6))}...");
    }
    foreach (var pr in m.Problems) Console.WriteLine("problem: " + pr);
    return;
}
if (args.Length > 1 && args[0] == "addable")
{
    var scripts = ComponentCatalog.ValheimScripts(session);
    Console.WriteLine($"{scripts.Count} Valheim scripts, e.g. {string.Join(", ", scripts.Where(s => s is "Piece" or "ItemDrop" or "Vagon" or "Fireplace" or "PrivateArea"))}");
    foreach (var f in ComponentCatalog.Defaults(session, args[1]))
        Console.WriteLine($"  {f.Label} [{f.Kind}:{f.TypeName}] {(f.Value is float[] a ? string.Join(",", a) : f.Value)}{(f.Kind == FieldKind.Group ? $" ({f.Children.Count})" : "")}");
    return;
}

foreach (var name in args.Length > 0 ? args : new[] { "iron_grate", "SwordBronze" })
{
    if (!catalog.ByName.TryGetValue(name, out var entry))
    {
        Console.WriteLine($"\n{name}: not in catalog");
        continue;
    }

    sw.Restart();
    var info = PrefabReader.Inspect(session, entry);
    if (args.Contains("--fields"))
    {
        void Dump(IEnumerable<FieldNode> nodes, string indent)
        {
            foreach (var n in nodes)
            {
                var v = n.Value switch { float[] f => "[" + string.Join(", ", f.Select(x => x.ToString("0.##"))) + "]", null => "", var o => o.ToString() };
                var extra = n.Kind == FieldKind.Enum ? $" ({string.Join("/", n.EnumOptions!.Take(6).Select(o => o.Name))}{(n.IsFlags ? ", flags" : "")})" : n.Kind == FieldKind.List ? $" x{n.Count}" : "";
                Console.WriteLine($"{indent}{n.Label} [{n.Kind}:{n.TypeName}] = {v}{extra}");
                if (n.Kind == FieldKind.Group && indent.Length < 8)
                    Dump(n.Children, indent + "  ");
            }
        }

        foreach (var c in info.Components)
        {
            Console.WriteLine($"  == {c.Name} ({c.Fields.Count} fields)");
            Dump(c.Fields, "    ");
        }
    }

    if (args.Contains("--icon"))
    {
        sw.Restart();
        var icon = PreviewLoader.LoadIcon(session, entry);
        Console.WriteLine($"  fast icon: {(icon == null ? "NONE" : $"{icon.Width}x{icon.Height}")} in {sw.ElapsedMilliseconds} ms");
    }

    if (args.Contains("--render"))
        Render.Save(session, entry);
    Console.WriteLine($"\n{info.Name} [{entry.Kind}/{entry.Category}] bundle {entry.BundleId} (+{catalog.DependenciesOf(entry.BundleId).Count} deps) read in {sw.ElapsedMilliseconds} ms");
    Console.WriteLine($"  scripts: {string.Join(", ", info.Scripts)}");
    Console.WriteLine($"  icon: {(info.HasIcon ? "yes" : "no")}");
    if (info.ArmorMaterial is { } am)
    {
        Console.WriteLine($"  ARMOR MATERIAL {am.Name} shader={am.Shader} textures: {string.Join(", ", am.Textures.Select(t => $"{t.Key}={t.Value}"))}");
        Console.WriteLine($"    floats: {string.Join(" ", am.Floats.Select(f => $"{f.Key}={f.Value:0.##}"))}");
    }
    foreach (var l in info.Lights)
        Console.WriteLine($"  light {l.Path} color={string.Join(",", l.Color.Select(c => c.ToString("0.##")))} intensity={l.Intensity:0.##} range={l.Range:0.#}");
    if (info.Particles.Count > 0)
        Console.WriteLine($"  particles: {info.Particles.Count} ({string.Join(", ", info.Particles.Take(4).Select(p => p.Path))}…)");
    foreach (var m in info.MaterialSlots.Where(m => m.Colors.ContainsKey("_EmissionColor")).DistinctBy(m => m.Name))
        Console.WriteLine($"  emission on {m.Name}: {string.Join(",", m.Colors["_EmissionColor"].Select(c => c.ToString("0.##")))}");
    if (info.PieceCost is { } cost)
        Console.WriteLine($"  cost: {cost.Category} @ {cost.Station ?? "no station"}: {string.Join(", ", cost.Resources.Select(r => $"{r.Item} x{r.Amount}{(r.Recover ? "" : " (no refund)")}"))}");
    if (info.SnapPoints.Count > 0)
        Console.WriteLine($"  snap points: {string.Join(" ", info.SnapPoints.Select(p => $"({p.X:0.##},{p.Y:0.##},{p.Z:0.##})"))}");
    var slot = 0;
    foreach (var r in info.Renderers)
    {
        Console.WriteLine($"  {(r.Visible ? "show" : "hide")} {(r.Skinned ? "skinned " : "")}{(r.Path.Length == 0 ? "(root)" : r.Path)}  mesh={r.MeshName}");
        foreach (var m in r.Materials)
        {
            Console.WriteLine($"     slot {slot++}: {m.Name}  shader={m.Shader}  tex={m.MainTextureName ?? "-"}  color={string.Join(",", m.Color.Select(c => c.ToString("0.##")))}");
            if (args.Contains("--props"))
                Console.WriteLine($"        textures: {string.Join(" ", m.TextureSlots)}\n        floats: {string.Join(" ", m.Floats.Select(f => $"{f.Key}={f.Value:0.##}"))}");
        }
    }
}
