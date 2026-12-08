using System.Globalization;
using System.Numerics;
using DrakesForge.App.Services;
using DrakesForge.Format;
using DrakesForge.Format.Json;
using DrakesForge.Valheim;

namespace DrakesForge.App;

/// <summary>
/// Headless commands, so packs can be made and checked without the UI (scripts, remote sessions):
/// inspect, validate, render, new-pack, export-code. Each reads Valheim from the usual install/settings.
/// </summary>
internal static class Cli
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public const string Usage = """
        DrakesAssetForge <command>
          inspect <prefab> [--json]                     scripts, materials, snap points, size, lights of a Valheim prefab
          validate <pack folder>                        recipe problems, missing files, bases not in this Valheim
          export-glb <prefab> <out.glb> [--worn] [--texture-size px]
                                                        a Valheim prefab's model as .glb (static meshes, colours, albedo textures)
          render <pack folder> <recipe id> <out.png> [--yaw deg] [--pitch deg] [--size px] [--worn]
                                                        preview image (approximate shading; sprites, hidden mesh, borrowed mesh)
          new-pack <folder> <id> <name> <author>        an empty pack
          export-code <pack folder> <out folder> [--plain] [--libs] [--embed] [--look-only] [--into]
                                                        [--namespace N] [--folder sub/dir]
                                                        C# export (see Forge/README.md)
          screenshot <folder>                           walk the UI headlessly, PNG per screen
        """;

    public static int? Run(string[] args)
    {
        if (args.Length == 0)
            return null;
        try
        {
            return args[0] switch
            {
                "inspect" when args.Length > 1 => Inspect(args[1], args.Contains("--json")),
                "validate" when args.Length > 1 => Validate(args[1]),
                "export-glb" when args.Length > 2 => ExportGlb(args[1], args[2], args.Contains("--worn"), (int)Opt(args, "--texture-size", GlbExport.TextureSize)),
                "render" when args.Length > 3 => Render(args[1], args[2], args[3], Opt(args, "--yaw", 40), Opt(args, "--pitch", 17), (int)Opt(args, "--size", 512), args.Contains("--worn"),
                    Array.IndexOf(args, "--anim") is var ai and >= 0 && ai + 1 < args.Length ? args[ai + 1] : null, Opt(args, "--time", 0)),
                "new-pack" when args.Length > 4 => NewPack(args[1], args[2], args[3], args[4]),
                "export-code" when args.Length > 2 => ExportCode(args),
                "help" or "--help" or "-h" => Print(Usage),
                _ => null
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or FormatException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Error: " + ex.Message);
            return 1;
        }
    }

    private static int Print(string text)
    {
        Console.WriteLine(text);
        return 0;
    }

    private static double Opt(string[] args, string name, double fallback)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length && double.TryParse(args[i + 1], NumberStyles.Float, Inv, out var v) ? v : fallback;
    }

    private static string? Str(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static VanillaService OpenVanilla()
    {
        AppSettings.Load();
        var install = ValheimInstall.Find(AppSettings.ValheimPath);
        return VanillaService.TryOpen(install?.Root, out var error) ?? throw new InvalidOperationException(error);
    }

    // ---- inspect ----

    private static int Inspect(string prefab, bool json)
    {
        using var vanilla = OpenVanilla();
        if (!vanilla.Catalog.ByName.TryGetValue(prefab, out var entry))
            throw new InvalidOperationException($"'{prefab}' isn't in this Valheim install.");
        var preview = vanilla.LoadPreviewAsync(entry).GetAwaiter().GetResult();
        var info = preview.Info;
        var box = SnapGeometry.Bounds(preview.Model?.Parts ?? new List<ModelPart>());
        if (json)
        {
            var o = JsonValue.NewObject()
                .Set("name", info.Name)
                .Set("kind", entry.Kind.ToString().ToLowerInvariant())
                .Set("scripts", JsonArray(info.Scripts.Select(s => (JsonValue)s)))
                .Set("materials", JsonArray(info.MaterialSlots.DistinctBy(m => m.Name).Select(m => JsonValue.NewObject()
                    .Set("name", m.Name).Set("shader", m.Shader).Set("texture", m.MainTextureName))))
                .Set("snapPoints", JsonArray(info.SnapPoints.Select(p => Vec(p))))
                .Set("meshes", JsonArray(info.Renderers.Where(r => r.MeshName != "(none)").Select(r => JsonValue.NewObject()
                    .Set("path", r.Path).Set("mesh", r.MeshName))))
                .Set("lights", info.Lights.Count)
                .Set("particles", info.Particles.Count);
            if (!box.IsEmpty)
                o.Set("bounds", JsonValue.NewObject().Set("min", Vec(box.Min)).Set("max", Vec(box.Max)).Set("size", Vec(box.Size)));
            Console.WriteLine(o.ToJson());
            return 0;
        }

        Console.WriteLine($"{info.Name} [{entry.Kind}{(entry.Category.Length > 0 ? "/" + entry.Category : "")}]");
        Console.WriteLine($"  scripts:   {string.Join(", ", info.Scripts)}");
        if (!box.IsEmpty)
            Console.WriteLine($"  size:      {box.Size.X:0.###} wide x {box.Size.Y:0.###} tall x {box.Size.Z:0.###} deep (m), min ({F(box.Min)}) max ({F(box.Max)})");
        foreach (var m in info.MaterialSlots.DistinctBy(m => m.Name))
            Console.WriteLine($"  material:  {m.Name}  shader={m.Shader}  texture={m.MainTextureName ?? "-"}");
        foreach (var r in info.Renderers.Where(r => r.MeshName != "(none)"))
            Console.WriteLine($"  mesh:      {(r.Path.Length == 0 ? "(root)" : r.Path)}  ({r.MeshName})  hideMeshes: \"{r.Path}\"");
        if (info.SnapPoints.Count > 0)
            Console.WriteLine($"  snap:      {string.Join("  ", info.SnapPoints.Select(p => "(" + F(p) + ")"))}");
        if (info.Lights.Count + info.Particles.Count > 0)
            Console.WriteLine($"  effects:   {info.Lights.Count} light(s), {info.Particles.Count} particle effect(s)");
        foreach (var c in info.Colliders)
            Console.WriteLine($"  collider:  {(c.Path.Length == 0 ? "(root)" : c.Path)}  {c.Shape}{(c.IsTrigger ? " trigger" : "")}{(c.Enabled ? "" : " off")}  " +
                              $"centre ({F(c.Center)}) {(c.Shape is ColliderShape.Box or ColliderShape.Mesh ? $"size ({F(c.Size)})" : $"radius {c.Radius:0.###}")}  at ({F(c.ToRoot.Translation)})");
        return 0;
    }

    private static JsonValue JsonArray(IEnumerable<JsonValue> items)
    {
        var a = JsonValue.NewArray();
        foreach (var i in items)
            a.Add(i);
        return a;
    }

    private static JsonValue Vec(Vector3 v) => JsonValue.NewArray().Add(Math.Round(v.X, 3)).Add(Math.Round(v.Y, 3)).Add(Math.Round(v.Z, 3));
    private static string F(Vector3 v) => $"{v.X.ToString("0.###", Inv)}, {v.Y.ToString("0.###", Inv)}, {v.Z.ToString("0.###", Inv)}";

    // ---- validate ----

    private static int Validate(string packFolder)
    {
        var pack = PackReader.Load(packFolder);
        var problems = pack.Problems.Select(p => $"{Path.GetFileName(p.File)}: {p.Message}").ToList();
        using var vanilla = OpenVanilla();
        foreach (var r in pack.Recipes)
        {
            if (!vanilla.Catalog.ByName.ContainsKey(r.Base))
                problems.Add($"{r.Id}: base '{r.Base}' isn't in this Valheim install.");
            var files = new List<string?> { r.Look.Icon };
            files.AddRange(r.Look.Materials.SelectMany(m => m.Textures.Values));
            files.AddRange(r.Look.Sprites.Select(s => s.File));
            files.Add(r.Look.Mesh?.File);
            files.AddRange(r.Look.Parts.SelectMany(p => p.Materials).SelectMany(m => m.Textures.Values));
            var vanillaItems = new HashSet<string>(vanilla.ItemNames, StringComparer.Ordinal);
            foreach (var q in r.Craft?.Requirements ?? new List<Requirement>())
            {
                CostItems.Resolve(q.Item, pack.Recipes, vanillaItems, out var note);
                if (note != null)
                    problems.Add($"{r.Id}: craft: {note}");
            }
            foreach (var part in r.Look.Parts.Where(p => !vanilla.Catalog.ByName.ContainsKey(p.Prefab)))
                problems.Add($"{r.Id}: part prefab '{part.Prefab}' isn't in this Valheim install.");
            foreach (var f in files.Where(f => !string.IsNullOrEmpty(f)).Distinct())
                if (pack.Resolve(f!) is not { } full || !File.Exists(full))
                    problems.Add($"{r.Id}: file '{f}' is missing from the pack.");
            if (r.Look.Mesh?.File is { } modelFile && pack.Resolve(modelFile) is { } modelPath && File.Exists(modelPath)
                && GlbPreview.Load(modelPath, out var modelError) == null)
                problems.Add($"{r.Id}: model '{modelFile}': {modelError}");
            if (r.Look.IconPrefab is { } iconFrom && !vanilla.Catalog.ByName.ContainsKey(iconFrom))
                problems.Add($"{r.Id}: icon prefab '{iconFrom}' isn't in this Valheim install.");
            if (r.Look.Mesh?.Prefab is { } mesh && !vanilla.Catalog.ByName.ContainsKey(mesh))
                problems.Add($"{r.Id}: mesh prefab '{mesh}' isn't in this Valheim install.");
            foreach (var m in r.Look.Materials.Where(m => m.FromPrefab != null && !vanilla.Catalog.ByName.ContainsKey(m.FromPrefab!)))
                problems.Add($"{r.Id}: material source '{m.FromPrefab}' isn't in this Valheim install.");
        }

        Console.WriteLine($"{pack.Manifest.Id}: {pack.Recipes.Count} recipe(s), {problems.Count} problem(s)");
        foreach (var p in problems)
            Console.WriteLine("  - " + p);
        return problems.Count == 0 ? 0 : 2;
    }

    // ---- export-glb ----

    private static int ExportGlb(string prefab, string output, bool worn, int textureSize)
    {
        using var vanilla = OpenVanilla();
        if (!vanilla.Catalog.ByName.TryGetValue(prefab, out var entry))
            throw new InvalidOperationException($"'{prefab}' isn't in this Valheim install.");
        var model = vanilla.LoadModelForExportAsync(entry, textureSize).GetAwaiter().GetResult()
                    ?? throw new InvalidOperationException($"'{prefab}' has no model.");
        var path = Path.GetFullPath(output);
        var result = GlbExport.Write(model, path, worn);
        Console.WriteLine($"Wrote {path}: {result.Parts} part(s), {result.Triangles:N0} triangles, {result.Materials} material(s), {result.Textures} texture(s){(result.Bones > 0 ? $", rigged with {result.Bones} bones" : "")}.");
        foreach (var problem in result.Problems)
            Console.WriteLine("  note: " + problem);
        return 0;
    }

    // ---- render ----

    private static int Render(string packFolder, string id, string output, double yaw, double pitch, int size, bool worn, string? animation = null, double time = 0)
    {
        var project = PackProject.Open(packFolder);
        var recipe = project.Recipes.FirstOrDefault(r => r.Id == id) ?? throw new InvalidOperationException($"No recipe '{id}' in {packFolder}.");
        using var vanilla = OpenVanilla();
        var basePreview = vanilla.TryLoadPreviewAsync(recipe.Base)?.GetAwaiter().GetResult() ?? throw new InvalidOperationException($"Base '{recipe.Base}' not found.");
        // A model file (look.mesh.file) replaces the base mesh, as in game.
        var fileModel = recipe.Look.Mesh?.File is { } modelFile
            ? GlbPreview.Load(project.FullPath(modelFile) ?? throw new InvalidOperationException($"'{modelFile}' is outside the pack."), out var modelError)
                ?? throw new InvalidOperationException($"'{modelFile}': {modelError}")
            : null;
        if (fileModel != null && recipe.Look.Mesh?.File is { } noted)
            Console.WriteLine($"note: '{noted}' loaded with {fileModel.Parts.Count} part(s).");
        var model = fileModel
                    ?? (recipe.Look.Mesh?.Prefab is { } mesh ? vanilla.TryLoadPreviewAsync(mesh)?.GetAwaiter().GetResult()?.Model : null) ?? basePreview.Model
                    ?? throw new InvalidOperationException($"'{recipe.Base}' has no model.");

        var parts = new List<ModelPart>();
        if (worn && model.WornParts.Count > 0)
            parts.AddRange(model.WornParts);
        else
        {
            if (!recipe.Look.HideMesh)
            {
                // Hidden meshes are renderer paths on the base model ("rock_a/mesh#0": the part name minus its submesh).
                var hidden = recipe.Look.HideMeshes.ToHashSet(StringComparer.Ordinal);
                // --anim: the base creature's animation on the model's rig (a model file's bones by name), as the editor plays it.
                var shown = model.Parts;
                if (animation != null)
                {
                    var info = basePreview.Info.Animations.FirstOrDefault(a => a.Name == animation)
                               ?? throw new InvalidOperationException($"'{recipe.Base}' has no animation '{animation}' (has: {string.Join(", ", basePreview.Info.Animations.Select(a => a.Name))}).");
                    var clip = vanilla.LoadAnimationAsync(basePreview.Info, info).GetAwaiter().GetResult();
                    shown = Poser.Pose(model.Parts, model.Skins, basePreview.Info.Transforms, clip, (float)time);
                    Console.WriteLine($"note: posed with {animation} at {time:0.##}s ({clip.Tracks.Count} bone tracks, {model.Skins.Count} skin(s)).");
                }
                parts.AddRange(shown.Where(p => !hidden.Contains(p.Name[..Math.Max(0, p.Name.LastIndexOf('#'))])
                    || recipe.Look.Mesh?.Prefab != null));
            }
            // Kitbash parts (vanilla looks; per-part material overrides aren't drawn here).
            var partModels = new List<VanillaModel?>();
            for (var i = 0; i < recipe.Look.Parts.Count; i++)
            {
                var pr = recipe.Look.Parts[i];
                var partModel = vanilla.TryLoadPreviewAsync(pr.Prefab)?.GetAwaiter().GetResult()?.Model;
                partModels.Add(partModel);
                var row = ViewModels.PartRow.From(pr);
                row.Model = partModel;
                parts.AddRange(row.ViewParts(i));
            }

            var scale = new Vector3(recipe.Look.Scale.X, recipe.Look.Scale.Y, recipe.Look.Scale.Z);
            if (scale != Vector3.One)
                parts = parts.Select(p => ViewModels.PartRow.Transform(p, Matrix4x4.CreateScale(scale), Matrix4x4.Identity, p.MaterialSlot)).ToList();
            var images = new List<RgbaImage?>();
            foreach (var s in recipe.Look.Sprites)
            {
                images.Add(Images.LoadFile(project.FullPath(s.File)));
                parts.Add(SpriteGeometry.Part(s.File, s.Width, s.Height, new Vector3(s.Position.X, s.Position.Y, s.Position.Z),
                    new Vector3(s.Rotation.X, s.Rotation.Y, s.Rotation.Z), ViewModels.SpriteRow.SlotBase + images.Count - 1));
            }

            if (parts.Count == 0)
                throw new InvalidOperationException("Nothing to draw (mesh hidden and no sprites).");
            var camera = new OrbitCamera { Yaw = (float)(yaw * Math.PI / 180), Pitch = (float)(pitch * Math.PI / 180) };
            var image = SoftwareRenderer.Render(parts, slot => slot >= ViewModels.PartRow.SlotBase
                ? partModels.ElementAtOrDefault((slot - ViewModels.PartRow.SlotBase) / ViewModels.PartRow.SlotStride) is { } pm
                    ? SoftwareRenderer.DefaultLook(pm, (slot - ViewModels.PartRow.SlotBase) % ViewModels.PartRow.SlotStride)
                    : new SlotLook(null, new Vector4(0.8f, 0.8f, 0.8f, 1f))
                : slot >= ViewModels.SpriteRow.SlotBase
                ? new SlotLook(images[slot - ViewModels.SpriteRow.SlotBase], Vector4.One)
                : SoftwareRenderer.DefaultLook(model, slot), camera, size, size);
            Images.SavePng(image, Path.GetFullPath(output));
            Console.WriteLine($"Rendered {id} ({parts.Count} part(s)) to {Path.GetFullPath(output)}");
            return 0;
        }

        var wornImage = SoftwareRenderer.Render(parts, slot => SoftwareRenderer.DefaultLook(model, slot),
            new OrbitCamera { Yaw = (float)(yaw * Math.PI / 180), Pitch = (float)(pitch * Math.PI / 180) }, size, size);
        Images.SavePng(wornImage, Path.GetFullPath(output));
        Console.WriteLine($"Rendered {id} (worn) to {Path.GetFullPath(output)}");
        return 0;
    }

    // ---- new-pack ----

    private static int NewPack(string folder, string id, string name, string author)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new InvalidOperationException($"{folder} isn't empty.");
        var pack = PackProject.Create(Path.GetFullPath(folder), id, name, author);
        Console.WriteLine($"Created pack {pack.Manifest.Id} in {pack.Root}. Add recipes as items/<id>.json.");
        return 0;
    }

    // ---- export-code ----

    private static int ExportCode(string[] args)
    {
        AppSettings.Load();
        var pack = PackProject.Open(args[1]);
        var output = args[2];
        var install = ValheimInstall.Find(AppSettings.ValheimPath);
        var target = AppSettings.PushChosen && AppSettings.PushFolder is { } f ? PushTargets.Custom(f)
            : PushTargets.InstalledIn() != null ? PushTargets.Default()
            : PushTargets.Detect(install?.Root).FirstOrDefault(t => t.HasRuntime && !t.IsDevFolder);
        var into = args.Contains("--into");
        CodeExportResult result;
        if (args.Contains("--plain") || args.Contains("--libs") || args.Contains("--look-only"))
        {
            using var vanilla = OpenVanilla();
            var types = LiteTypeInfo.LoadAsync(pack.Recipes, vanilla.InspectAsync, vanilla.ComponentDefaultsAsync).GetAwaiter().GetResult();
            types.VanillaItems.UnionWith(vanilla.ItemNames);
            var options = new LiteOptions
            {
                UseLibs = args.Contains("--libs"),
                Embed = args.Contains("--embed"),
                LookOnly = args.Contains("--look-only"),
                Namespace = Str(args, "--namespace"),
                Subfolder = Str(args, "--folder")
            };
            result = LiteCodeWriter.Write(pack, output, into, types, target, install?.Root, options);
        }
        else
        {
            result = CodeProjectWriter.Write(pack, output, into, target, install?.Root);
        }

        Console.WriteLine($"Wrote {result.Written.Count} file(s), kept {result.Kept.Count} of yours in {result.Folder}");
        if (result.ProjectFile != null)
            Console.WriteLine(result.ProjectFile);
        return 0;
    }
}
