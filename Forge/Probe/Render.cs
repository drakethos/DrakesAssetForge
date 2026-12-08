using System.Diagnostics;
using AssetsTools.NET.Texture;
using DrakesForge.Valheim;

/// <summary>Writes icon + model render PNGs to %TEMP%/forge-probe for eyeballing the decoders.</summary>
internal static class Render
{
    public static void Save(AssetSession session, VanillaEntry entry)
    {
        var dir = Path.Combine(Path.GetTempPath(), "forge-probe");
        Directory.CreateDirectory(dir);
        var sw = Stopwatch.StartNew();
        var preview = PreviewLoader.Load(session, entry);
        Console.WriteLine($"  preview decoded in {sw.ElapsedMilliseconds} ms: {preview.Model?.Parts.Count} parts, {preview.Model?.TriangleCount} tris, icon {(preview.Icon == null ? "none" : $"{preview.Icon.Width}x{preview.Icon.Height}")}");
        foreach (var p in preview.Model?.Problems ?? Array.Empty<string>())
            Console.WriteLine($"  problem: {p}");

        if (preview.Icon != null)
            Write(preview.Icon, Path.Combine(dir, entry.Name + "_icon.png"));
        if (preview.Model != null)
        {
            sw.Restart();
            var image = SoftwareRenderer.Render(preview.Model.Parts, slot => SoftwareRenderer.DefaultLook(preview.Model, slot), new OrbitCamera(), 640, 480);
            Console.WriteLine($"  rendered in {sw.ElapsedMilliseconds} ms");
            Write(image, Path.Combine(dir, entry.Name + "_model.png"));
            if (preview.Model.WornParts.Count > 0)
            {
                var worn = SoftwareRenderer.Render(preview.Model.WornParts, slot => SoftwareRenderer.DefaultLook(preview.Model, slot), new OrbitCamera { Yaw = 0.4f, Pitch = 0.1f }, 480, 640);
                Write(worn, Path.Combine(dir, entry.Name + "_worn.png"));
                Console.WriteLine($"  worn: {preview.Model.WornParts.Count} parts");
            }
        }

        if (preview.Info.ArmorMaterial is { } armor)
            foreach (var t in PreviewLoader.LoadTextures(session, armor, 512))
                Write(t.Value, Path.Combine(dir, $"{entry.Name}_armor{t.Key}.png"));

        Console.WriteLine($"  wrote {dir}");
    }

    /// <summary>Four frames of one animation side by side (probe pose Boar BWalk out.png).</summary>
    public static void Pose(AssetSession session, VanillaEntry entry, string clipName, string output)
    {
        var preview = PreviewLoader.Load(session, entry, maxTextureSize: 256);
        var info = preview.Info;
        var model = preview.Model!;
        Console.WriteLine($"animator at '{info.AnimatorPath}', {info.Animations.Count} animations: {string.Join(", ", info.Animations.Select(a => $"{a.Name} ({a.Length:0.##}s{(a.Loop ? ", loops" : "")})"))}");
        var anim = info.Animations.First(a => a.Name == clipName);
        var sw = Stopwatch.StartNew();
        var clip = PreviewLoader.LoadAnimation(session, info, anim);
        Console.WriteLine($"decoded {clip.Name} in {sw.ElapsedMilliseconds} ms: {clip.Tracks.Count} bone tracks, {clip.UnknownBones} unknown bone hashes");
        const int w = 360, h = 300;
        var sheet = new byte[w * 4 * h * 4];
        for (var f = 0; f < 4; f++)
        {
            sw.Restart();
            var posed = Poser.Pose(model.Parts, model.Skins, model.Transforms, clip, clip.Length * f / 4f);
            var poseMs = sw.ElapsedMilliseconds;
            var image = SoftwareRenderer.Render(posed, slot => SoftwareRenderer.DefaultLook(model, slot), new OrbitCamera { Yaw = 1.4f, Pitch = 0.15f }, w, h);
            if (f == 0) Console.WriteLine($"pose {poseMs} ms, render {sw.ElapsedMilliseconds - poseMs} ms");
            for (var y = 0; y < h; y++)
                Array.Copy(image.Bgra, y * w * 4, sheet, (y * w * 4 + f * w) * 4, w * 4);
        }
        Write(new RgbaImage { Width = w * 4, Height = h, Bgra = sheet }, output);
        Console.WriteLine("wrote " + output);
    }

    private static void Write(RgbaImage image, string path)
    {
        // WriteRawImage takes RGBA; Forge images are BGRA.
        var rgba = (byte[])image.Bgra.Clone();
        for (var i = 0; i < rgba.Length; i += 4)
            (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
        using var file = File.Create(path);
        TextureOperations.WriteRawImage(rgba, image.Width, image.Height, file, ImageExportType.Png, 100);
    }
}
