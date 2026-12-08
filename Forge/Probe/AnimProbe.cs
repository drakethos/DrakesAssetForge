using AssetsTools.NET;
using AssetsTools.NET.Extra;
using DrakesForge.Valheim;

/// <summary>Dev probe: a creature's Animator, controller, clips, and one clip's field tree.</summary>
internal static class AnimProbe
{
    public static void Run(AssetSession session, VanillaEntry entry, string? clipName)
    {
        var (file, info) = session.OpenPrefab(entry);
        var am = session.Manager;
        void Walk(AssetsFileInstance f, AssetTypeValueField go, string path)
        {
            AssetExternal? t = null;
            foreach (var c in go["m_Component.Array"].Children)
            {
                var ext = session.Ext(f, c["component"]);
                if (ext.info == null) continue;
                var type = (AssetClassID)ext.info.TypeId;
                if (type == AssetClassID.Transform) t = ext;
                if (type == AssetClassID.Animator)
                {
                    var bf = ext.baseField;
                    Console.WriteLine($"Animator at '{path}': fields {string.Join(",", bf.Children.Select(x => x.FieldName))}");
                    var avatar = session.Ext(ext.file, bf["m_Avatar"]);
                    Console.WriteLine($"  avatar: {avatar.baseField?["m_Name"].AsString} tos={(avatar.baseField == null ? -1 : avatar.baseField["m_TOS.Array"].Children.Count)}");
                    var ctrl = session.Ext(ext.file, bf["m_Controller"]);
                    Console.WriteLine($"  controller type {(AssetClassID?)ctrl.info?.TypeId} name {ctrl.baseField?["m_Name"].AsString}; fields {string.Join(",", ctrl.baseField?.Children.Select(x => x.FieldName) ?? new string[0])}");
                    var clips = ctrl.baseField?["m_AnimationClips.Array"];
                    if (clips != null && !clips.IsDummy)
                        foreach (var cp in clips.Children)
                        {
                            var clip = session.Ext(ctrl.file, cp);
                            var bfc = clip.baseField;
                            if (bfc == null) { Console.WriteLine("   clip ?"); continue; }
                            var mc = bfc["m_MuscleClip"];
                            Console.WriteLine($"   clip {bfc["m_Name"].AsString}: legacy={bfc["m_Legacy"].AsBool} start={mc["m_StartTime"].AsFloat} stop={mc["m_StopTime"].AsFloat} loop={mc["m_LoopTime"].AsBool} bindings={bfc["m_ClipBindingConstant.genericBindings.Array"].Children.Count} streamed={mc["m_Clip.data.m_StreamedClip.data.Array"].Children.Count} dense={mc["m_Clip.data.m_DenseClip.m_SampleArray.Array"].Children.Count} const={mc["m_Clip.data.m_ConstantClip.data.Array"].Children.Count}");
                            if (clipName != null && bfc["m_Name"].AsString == clipName)
                            {
                                var groups = bfc["m_ClipBindingConstant.genericBindings.Array"].Children
                                    .GroupBy(b => (b["typeID"].AsInt, b["customType"].AsByte, b["typeID"].AsInt == 4 ? b["attribute"].AsUInt : 0u))
                                    .Select(g => $"type {g.Key.Item1} custom {g.Key.Item2} attr {g.Key.Item3}: {g.Count()}");
                                Console.WriteLine("    bindings: " + string.Join("; ", groups));
                                var av = session.Ext(ext.file, bf["m_Avatar"]).baseField;
                                Console.WriteLine($"    avatar human bones: {av?["m_Avatar.m_Human.data.m_HumanBoneIndex.Array"].Children.Count(c => c.AsInt >= 0)}, skeleton nodes {av?["m_Avatar.m_Human.data.m_Skeleton.data.m_Node.Array"].Children.Count}");
                            }
                        }
                }
            }
            if (t == null) return;
            foreach (var cp in t.Value.baseField["m_Children.Array"].Children)
            {
                var child = session.Ext(t.Value.file, cp);
                var cg = session.Ext(child.file, child.baseField["m_GameObject"]);
                Walk(cg.file, cg.baseField, path.Length == 0 ? cg.baseField["m_Name"].AsString : path + "/" + cg.baseField["m_Name"].AsString);
            }
        }
        Walk(file, am.GetBaseField(file, info), "");
    }

    private static void Dump(AssetTypeValueField f, string indent, int depth)
    {
        foreach (var c in f.Children)
        {
            var isArray = c.FieldName == "Array";
            var v = c.Value != null && !isArray ? " = " + c.Value.AsString : "";
            Console.WriteLine($"{indent}{c.FieldName} ({c.TypeName}){v}{(isArray ? $" [{c.Children.Count}]" : "")}");
            if (depth < 7 && (!isArray))
                Dump(c, indent + "  ", depth + 1);
            else if (isArray && c.Children.Count > 0 && depth < 7)
                Dump(c.Children[0], indent + "  [0] ", depth + 1);
        }
    }
}
