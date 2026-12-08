using System.Numerics;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace DrakesForge.Valheim;

/// <summary>An animation a prefab's Animator can play (from its controller), not decoded yet.</summary>
public sealed class AnimationInfo
{
    public required string Name { get; init; }
    public required float Length { get; init; }
    public required bool Loop { get; init; }

    internal AssetRef? Clip { get; init; }
}

/// <summary>One bone's animated channels. Missing channels keep the bone's rest value.</summary>
public sealed class BoneTrack
{
    /// <summary>Path from the prefab root ("Visual/CG/Pelvis").</summary>
    public required string Path { get; init; }
    internal Curve[]? Position { get; set; }
    internal Curve[]? Rotation { get; set; }
    internal Curve[]? Scale { get; set; }
    internal Curve[]? Euler { get; set; }
}

/// <summary>A decoded clip: sample it at a time to pose a skeleton (<see cref="Poser"/>).</summary>
public sealed class DecodedAnimation
{
    public required string Name { get; init; }
    public required float Length { get; init; }
    public required bool Loop { get; init; }
    public required IReadOnlyList<BoneTrack> Tracks { get; init; }
    /// <summary>Animated bones the prefab doesn't have (their path hash wasn't found).</summary>
    public int UnknownBones { get; init; }
    /// <summary>Curves for Unity's humanoid muscles: the body moves through those, which Forge can't turn into bones yet.</summary>
    public int MuscleCurves { get; init; }
    /// <summary>
    /// A humanoid clip (the avatar has human bones and the clip drives them through muscles): its bone tracks, if any,
    /// are only extras like hair. Generic clips have a few Animator curves too (root motion), which don't count.
    /// </summary>
    public bool IsHumanoid { get; init; }

    /// <summary>Overrides <paramref name="locals"/> (path → local TRS) with the clip's values at <paramref name="time"/> seconds.</summary>
    public void Sample(float time, Dictionary<string, (Vector3 Position, Quaternion Rotation, Vector3 Scale)> locals)
    {
        if (Length > 0)
            time = Loop ? ((time % Length) + Length) % Length : Math.Clamp(time, 0, Length);
        foreach (var track in Tracks)
        {
            if (!locals.TryGetValue(track.Path, out var local))
                continue;
            if (track.Position is { } p)
                local.Position = new Vector3(p[0].At(time), p[1].At(time), p[2].At(time));
            if (track.Rotation is { } r)
            {
                var q = new Quaternion(r[0].At(time), r[1].At(time), r[2].At(time), r[3].At(time));
                local.Rotation = q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;
            }
            else if (track.Euler is { } e)
                local.Rotation = UnityEuler(e[0].At(time), e[1].At(time), e[2].At(time));
            if (track.Scale is { } s)
                local.Scale = new Vector3(s[0].At(time), s[1].At(time), s[2].At(time));
            locals[track.Path] = local;
        }
    }

    /// <summary>Unity's Quaternion.Euler (degrees): Z, then X, then Y applied (q = qy * qx * qz).</summary>
    private static Quaternion UnityEuler(float x, float y, float z)
    {
        const float rad = MathF.PI / 180f;
        return Quaternion.CreateFromAxisAngle(Vector3.UnitY, y * rad)
               * Quaternion.CreateFromAxisAngle(Vector3.UnitX, x * rad)
               * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, z * rad);
    }
}

/// <summary>
/// One float curve: constant, sampled (dense, linear between frames), or Unity's streamed cubic segments (each key holds
/// the polynomial for the time from it to the next key).
/// </summary>
internal sealed class Curve
{
    private readonly float[] _times;
    private readonly float[] _coeffs; // 4 per key: a, b, c, d of ((a t + b) t + c) t + d, t = time since the key
    private readonly float _constant;
    private readonly float _sampleRate;
    private readonly float _beginTime;
    private readonly float[]? _samples;

    private Curve(float[] times, float[] coeffs, float constant, float sampleRate, float beginTime, float[]? samples)
    {
        _times = times;
        _coeffs = coeffs;
        _constant = constant;
        _sampleRate = sampleRate;
        _beginTime = beginTime;
        _samples = samples;
    }

    public static Curve Constant(float value) => new(Array.Empty<float>(), Array.Empty<float>(), value, 0, 0, null);
    public static Curve Streamed(List<(float Time, float A, float B, float C, float D)> keys) =>
        new(keys.Select(k => k.Time).ToArray(), keys.SelectMany(k => new[] { k.A, k.B, k.C, k.D }).ToArray(), 0, 0, 0, null);
    public static Curve Dense(float[] samples, float sampleRate, float beginTime) => new(Array.Empty<float>(), Array.Empty<float>(), 0, sampleRate, beginTime, samples);

    public float At(float time)
    {
        if (_samples != null)
        {
            if (_samples.Length == 0)
                return 0;
            var f = Math.Max(0, (time - _beginTime) * _sampleRate);
            var i = (int)f;
            if (i >= _samples.Length - 1)
                return _samples[^1];
            var t = f - i;
            return _samples[i] + (_samples[i + 1] - _samples[i]) * t;
        }

        if (_times.Length == 0)
            return _constant;
        var k = Array.BinarySearch(_times, time);
        if (k < 0)
            k = ~k - 1;
        if (k < 0)
            return _coeffs[3]; // before the first key: its value
        var dt = time - _times[k];
        var o = k * 4;
        return ((_coeffs[o] * dt + _coeffs[o + 1]) * dt + _coeffs[o + 2]) * dt + _coeffs[o + 3];
    }
}

internal static class AnimationReader
{
    private const int TransformType = 4;
    private const int AnimatorType = 95;

    /// <summary>The clips an Animator's controller uses (an override controller's replacements win), by name, first one kept.</summary>
    public static List<AnimationInfo> Clips(AssetSession s, AssetsFileInstance file, AssetTypeValueField animator)
    {
        var result = new List<AnimationInfo>();
        var controller = s.Ext(file, animator["m_Controller"]);
        if (controller.baseField == null || controller.info == null)
            return result;

        var clips = new List<(AssetsFileInstance File, AssetTypeValueField Ptr)>();
        if ((AssetClassID)controller.info.TypeId == AssetClassID.AnimatorOverrideController)
        {
            var overrides = new Dictionary<(string, long), (AssetsFileInstance, AssetTypeValueField)>();
            foreach (var pair in controller.baseField["m_Clips.Array"].Children)
            {
                var original = s.Ext(controller.file, pair["m_OriginalClip"], true);
                if (original.info != null && pair["m_OverrideClip"]["m_PathID"].AsLong != 0)
                    overrides[(original.file.name, original.info.PathId)] = (controller.file, pair["m_OverrideClip"]);
            }
            var baseController = s.Ext(controller.file, controller.baseField["m_Controller"]);
            if (baseController.baseField != null)
                foreach (var ptr in baseController.baseField["m_AnimationClips.Array"].Children)
                {
                    var info = s.Ext(baseController.file, ptr, true);
                    clips.Add(info.info != null && overrides.TryGetValue((info.file.name, info.info.PathId), out var o) ? o : (baseController.file, ptr));
                }
        }
        else
        {
            foreach (var ptr in controller.baseField["m_AnimationClips.Array"].Children)
                clips.Add((controller.file, ptr));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (f, ptr) in clips)
        {
            var clip = s.Ext(f, ptr);
            if (clip.baseField == null || clip.info == null)
                continue;
            var name = clip.baseField["m_Name"].AsString;
            if (!seen.Add(name))
                continue;
            var muscle = clip.baseField["m_MuscleClip"];
            result.Add(new AnimationInfo
            {
                Name = name,
                Length = Math.Max(0, muscle["m_StopTime"].AsFloat - muscle["m_StartTime"].AsFloat),
                Loop = muscle["m_LoopTime"].AsBool,
                Clip = new AssetRef(clip.file, clip.info.PathId)
            });
        }

        return result.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Decodes a clip's bone curves. Paths in the clip are hashes relative to the Animator's object
    /// (<paramref name="animatorPath"/>); <paramref name="paths"/> are every node path in the prefab.
    /// </summary>
    public static DecodedAnimation Decode(AssetSession s, AnimationInfo info, string animatorPath, IEnumerable<string> paths, AssetRef? avatar)
    {
        if (info.Clip == null)
            throw new InvalidDataException("no clip");
        var bf = s.Manager.GetBaseField(info.Clip.File, info.Clip.File.file.GetAssetInfo(info.Clip.PathId));
        if (bf["m_Legacy"].AsBool)
            throw new NotSupportedException("legacy clips aren't supported");

        // Hash of a path relative to the Animator → the full path from the prefab root.
        var humanAvatar = false;
        var byHash = new Dictionary<uint, string>();
        var prefix = animatorPath.Length == 0 ? "" : animatorPath + "/";
        foreach (var p in paths)
        {
            if (p == animatorPath)
                byHash[0] = p;
            else if (p.StartsWith(prefix, StringComparison.Ordinal) && (prefix.Length > 0 || p.Length > 0))
                byHash[Crc32(p[prefix.Length..])] = p;
        }
        if (avatar != null)
        {
            var av = s.Manager.GetBaseField(avatar.File, avatar.File.file.GetAssetInfo(avatar.PathId));
            var humanBones = av["m_Avatar"]["m_Human"]["data"]["m_HumanBoneIndex.Array"];
            humanAvatar = !humanBones.IsDummy && humanBones.Children.Any(c => c.AsInt >= 0);
            foreach (var pair in av["m_TOS.Array"].Children)
            {
                var full = pair["second"].AsString.Length == 0 ? animatorPath : prefix + pair["second"].AsString;
                byHash.TryAdd(pair["first"].AsUInt, full);
            }
        }

        var clip = bf["m_MuscleClip"]["m_Clip"]["data"];
        var start = bf["m_MuscleClip"]["m_StartTime"].AsFloat;
        var curves = new List<Curve>();

        // Streamed: frames of (time, key count, keys of (curve index, 4 coefficients)); the first and last frames are sentinels.
        var streamedCount = clip["m_StreamedClip"]["curveCount"].AsInt;
        var raw = clip["m_StreamedClip"]["data.Array"].Children.Select(c => c.AsUInt).ToArray();
        var bytes = new byte[raw.Length * 4];
        Buffer.BlockCopy(raw, 0, bytes, 0, bytes.Length);
        var keys = Enumerable.Range(0, streamedCount).Select(_ => new List<(float, float, float, float, float)>()).ToList();
        var frames = new List<(float Time, List<(int Index, float A, float B, float C, float D)> Keys)>();
        for (var at = 0; at + 8 <= bytes.Length;)
        {
            var time = BitConverter.ToSingle(bytes, at);
            var count = BitConverter.ToInt32(bytes, at + 4);
            at += 8;
            if (count < 0 || at + (long)count * 20 > bytes.Length)
                break;
            var list = new List<(int, float, float, float, float)>(count);
            for (var k = 0; k < count; k++, at += 20)
                list.Add((BitConverter.ToInt32(bytes, at), BitConverter.ToSingle(bytes, at + 4), BitConverter.ToSingle(bytes, at + 8),
                    BitConverter.ToSingle(bytes, at + 12), BitConverter.ToSingle(bytes, at + 16)));
            frames.Add((time, list));
        }
        for (var f = 0; f < frames.Count; f++)
        {
            var (time, list) = frames[f];
            var sentinel = float.IsInfinity(time) || Math.Abs(time) > 1e30f;
            foreach (var (index, a, b, c, d) in list)
                if (index >= 0 && index < streamedCount)
                {
                    // The opening sentinel's value is each curve's value before its first key.
                    if (sentinel && f == 0)
                        keys[index].Add((float.NegativeInfinity, 0, 0, 0, d));
                    else if (!sentinel)
                        keys[index].Add((time - start, a, b, c, d));
                }
        }
        foreach (var k in keys)
        {
            // A -inf key only matters until the first real key; keep it as a flat start.
            if (k.Count > 1 && float.IsNegativeInfinity(k[0].Item1))
                k[0] = (-1e9f, 0, 0, 0, k[0].Item5);
            curves.Add(k.Count == 0 ? Curve.Constant(0) : Curve.Streamed(k));
        }

        var dense = clip["m_DenseClip"];
        var denseCount = (int)dense["m_CurveCount"].AsUInt;
        if (denseCount > 0)
        {
            var samples = dense["m_SampleArray.Array"].Children.Select(c => c.AsFloat).ToArray();
            var frameCount = dense["m_FrameCount"].AsInt;
            for (var c = 0; c < denseCount; c++)
            {
                var values = new float[frameCount];
                for (var f = 0; f < frameCount && f * denseCount + c < samples.Length; f++)
                    values[f] = samples[f * denseCount + c];
                curves.Add(Curve.Dense(values, dense["m_SampleRate"].AsFloat, dense["m_BeginTime"].AsFloat - start));
            }
        }

        foreach (var v in clip["m_ConstantClip"]["data.Array"].Children)
            curves.Add(Curve.Constant(v.AsFloat));

        // Bindings take curves in order: a transform's position/scale/euler 3, rotation 4; anything else 1; object curves none.
        var tracks = new Dictionary<string, BoneTrack>(StringComparer.Ordinal);
        var unknown = new HashSet<uint>();
        var muscles = 0;
        var next = 0;
        foreach (var binding in bf["m_ClipBindingConstant"]["genericBindings.Array"].Children)
        {
            if (!binding["isPPtrCurve"].IsDummy && binding["isPPtrCurve"].AsByte != 0)
                continue;
            var attribute = binding["attribute"].AsUInt;
            var isTransform = binding["typeID"].AsInt == TransformType;
            var width = isTransform ? attribute == 2 ? 4 : 3 : 1;
            if (next + width > curves.Count)
                break;
            var channel = curves.GetRange(next, width).ToArray();
            next += width;
            if (!isTransform)
            {
                if (binding["typeID"].AsInt == AnimatorType)
                    muscles++;
                continue;
            }
            var hash = binding["path"].AsUInt;
            if (!byHash.TryGetValue(hash, out var path))
            {
                unknown.Add(hash);
                continue;
            }
            if (!tracks.TryGetValue(path, out var track))
                tracks[path] = track = new BoneTrack { Path = path };
            switch (attribute)
            {
                case 1: track.Position = channel; break;
                case 2: track.Rotation = channel; break;
                case 3: track.Scale = channel; break;
                case 4: track.Euler = channel; break;
            }
        }

        return new DecodedAnimation { Name = info.Name, Length = info.Length, Loop = info.Loop, Tracks = tracks.Values.ToList(), UnknownBones = unknown.Count, MuscleCurves = muscles, IsHumanoid = humanAvatar && muscles > 0 };
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++)
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    /// <summary>Unity's path hash: CRC-32 of the UTF-8 path.</summary>
    public static uint Crc32(string text)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in Encoding.UTF8.GetBytes(text))
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}

/// <summary>Poses a model's rigged parts with an animation: bones from the clip, skinning like Unity's.</summary>
public static class Poser
{
    /// <summary>
    /// <paramref name="parts"/> with every rigged part (Skin ≥ 0 into <paramref name="skins"/>) bent to the clip at
    /// <paramref name="time"/>; static parts come back as they are. <paramref name="transforms"/> is the skeleton (the base
    /// prefab's hierarchy). A skin bone that isn't a path in it is looked up by name (a model file's bones), and one that
    /// isn't found at all stays at its bind pose.
    /// </summary>
    public static List<ModelPart> Pose(IReadOnlyList<ModelPart> parts, IReadOnlyList<ModelSkin> skins, IReadOnlyList<TransformInfo> transforms,
        DecodedAnimation? clip, float time)
    {
        var locals = new Dictionary<string, (Vector3, Quaternion, Vector3)>(StringComparer.Ordinal);
        foreach (var t in transforms)
            locals[t.Path] = (t.LocalPosition, t.LocalRotation, t.LocalScale);
        clip?.Sample(time, locals);

        var toRoot = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        var byName = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var t in transforms) // parents first
        {
            if (t.Path.Length == 0)
            {
                toRoot[t.Path] = Matrix4x4.Identity;
                continue;
            }
            var (p, r, s) = locals[t.Path];
            var local = Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(p);
            toRoot[t.Path] = local * (toRoot.TryGetValue(t.ParentPath!, out var parent) ? parent : Matrix4x4.Identity);
            byName.TryAdd(t.Name, t.Path);
        }

        var matrices = skins.Select(skin => skin.Bones.Select((bone, j) =>
        {
            var path = toRoot.ContainsKey(bone) ? bone : byName.TryGetValue(bone, out var found) ? found : null;
            return path == null ? Matrix4x4.Identity : skin.BindPoses[j] * toRoot[path];
        }).ToArray()).ToList();

        var result = new List<ModelPart>(parts.Count);
        foreach (var part in parts)
        {
            if (part.Skin < 0 || part.Skin >= matrices.Count || part.Joints.Length != part.Positions.Length / 3 * 4)
            {
                result.Add(part);
                continue;
            }
            var m = matrices[part.Skin];
            var positions = new float[part.Positions.Length];
            var normals = new float[part.Normals.Length];
            for (var v = 0; v < part.Positions.Length / 3; v++)
            {
                // The viewer's space mirrors X; skin in Unity's, then mirror back.
                var pu = new Vector3(-part.Positions[v * 3], part.Positions[v * 3 + 1], part.Positions[v * 3 + 2]);
                var nu = normals.Length > v * 3 + 2 ? new Vector3(-part.Normals[v * 3], part.Normals[v * 3 + 1], part.Normals[v * 3 + 2]) : Vector3.Zero;
                Vector3 p = Vector3.Zero, n = Vector3.Zero;
                for (var k = 0; k < 4; k++)
                {
                    var w = part.Weights[v * 4 + k];
                    if (w <= 0)
                        continue;
                    var j = part.Joints[v * 4 + k];
                    var mj = j >= 0 && j < m.Length ? m[j] : Matrix4x4.Identity;
                    p += Vector3.Transform(pu, mj) * w;
                    n += Vector3.TransformNormal(nu, mj) * w;
                }
                positions[v * 3] = -p.X;
                positions[v * 3 + 1] = p.Y;
                positions[v * 3 + 2] = p.Z;
                if (normals.Length > v * 3 + 2)
                {
                    n = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : nu;
                    normals[v * 3] = -n.X;
                    normals[v * 3 + 1] = n.Y;
                    normals[v * 3 + 2] = n.Z;
                }
            }
            result.Add(new ModelPart
            {
                Name = part.Name, Positions = positions, Normals = normals, Uvs = part.Uvs, Indices = part.Indices, MaterialSlot = part.MaterialSlot,
                Joints = part.Joints, Weights = part.Weights, Skin = part.Skin
            });
        }
        return result;
    }
}
