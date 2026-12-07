using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DrakesForge.Format;
using UnityEngine;

namespace DrakesForge.Runtime;

/// <summary>
/// Removes and adds components on the prefab ("a ward without warding" = remove PrivateArea).
/// Done once when the item is built: removed components can't be restored by a hot reload, so changing
/// these lists needs a game restart.
/// </summary>
internal static class ComponentChanges
{
    private static readonly Dictionary<string, Type?> TypeCache = new(StringComparer.Ordinal);

    public static void Apply(GameObject prefab, ItemRecipe recipe, List<string> warnings)
    {
        foreach (var swap in recipe.ReplaceComponents)
            Replace(prefab, swap.Key, swap.Value, warnings);

        foreach (var name in recipe.RemoveComponents)
        {
            var type = Resolve(name);
            if (type == null)
            {
                warnings.Add($"components.remove: no component type '{name}'");
                continue;
            }

            var found = prefab.GetComponents(type);
            if (found.Length == 0)
            {
                warnings.Add($"components.remove: the prefab has no {name}");
                continue;
            }

            foreach (var component in found)
                UnityEngine.Object.DestroyImmediate(component);
            if (prefab.GetComponent(type) != null)
                warnings.Add($"components.remove: Unity kept {name} (another component requires it); remove that one too");
        }

        foreach (var add in recipe.AddComponents)
        {
            var type = Resolve(add.Type);
            if (type == null)
            {
                warnings.Add($"components.add: no component type '{add.Type}'");
                continue;
            }

            if (prefab.GetComponent(type) == null)
                prefab.AddComponent(type);
        }
    }

    private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <summary>
    /// Swaps the root's <paramref name="fromName"/> component for a <paramref name="toName"/> that shares a base class with it
    /// (Player → a Humanoid subclass from a mod). The shared base classes' fields are copied, so the new component starts with
    /// the old one's setup (speeds, eye, effects, unarmed weapon…). Every reference to the old component elsewhere in the
    /// prefab is pointed at the new one, then the old one is destroyed. The prefab must be inactive (a Forge clone is), so
    /// no Awake runs on either component.
    /// </summary>
    private static void Replace(GameObject prefab, string fromName, string toName, List<string> warnings)
    {
        var from = Resolve(fromName);
        var to = Resolve(toName);
        if (from == null || to == null)
        {
            warnings.Add($"components.replace: no component type '{(from == null ? fromName : toName)}'");
            return;
        }

        var old = prefab.GetComponent(from);
        if (old == null)
        {
            warnings.Add($"components.replace: the prefab has no {fromName}");
            return;
        }

        var shared = to.BaseType;
        while (shared != null && !shared.IsAssignableFrom(from))
            shared = shared.BaseType;
        if (shared == null || shared.Assembly == typeof(MonoBehaviour).Assembly)
        {
            warnings.Add($"components.replace: {toName} shares no game base class with {fromName}; use remove + add");
            return;
        }

        var neu = prefab.AddComponent(to);
        var copied = 0;
        for (var t = shared; t != null && t.Assembly != typeof(MonoBehaviour).Assembly; t = t.BaseType)
            foreach (var f in t.GetFields(InstanceFields))
            {
                if (f.IsNotSerialized || f.IsInitOnly || f.IsLiteral)
                    continue;
                try
                {
                    f.SetValue(neu, f.GetValue(old));
                    copied++;
                }
                catch (Exception ex)
                {
                    warnings.Add($"components.replace: {t.Name}.{f.Name} not copied ({ex.Message})");
                }
            }

        var repointed = 0;
        foreach (var c in prefab.GetComponentsInChildren<Component>(true))
        {
            if (c == null || c == old || c == neu)
                continue;
            for (var t = c.GetType(); t != null && t.Assembly != typeof(MonoBehaviour).Assembly; t = t.BaseType)
                foreach (var f in t.GetFields(InstanceFields))
                    if (!f.IsInitOnly && f.FieldType.IsAssignableFrom(from) && f.FieldType.IsAssignableFrom(to) && ReferenceEquals(f.GetValue(c), old))
                    {
                        f.SetValue(c, neu);
                        repointed++;
                    }
        }

        UnityEngine.Object.DestroyImmediate(old);
        if (prefab.GetComponent(from) == old)
            warnings.Add($"components.replace: Unity kept {fromName} (another component requires it)");
        ForgeLog.Source.LogDebug($"{prefab.name}: {fromName} → {toName} ({copied} {shared.Name}-level fields copied, {repointed} references re-pointed)");
    }

    /// <summary>"Rigidbody", "BoxCollider", "Container", "Vagon"… across Unity and every loaded mod/game assembly.</summary>
    public static Type? Resolve(string name)
    {
        if (TypeCache.TryGetValue(name, out var cached))
            return cached;

        Type? found = null;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (System.Reflection.ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t != null).ToArray()!;
            }

            var match = types.FirstOrDefault(t => t != null && (t.Name == name || t.FullName == name) && typeof(Component).IsAssignableFrom(t) && !t.IsAbstract);
            if (match == null)
                continue;
            // Prefer the game's own and Unity's types over a mod's same-named one; otherwise keep the first mod type found
            // (assigning every assembly's answer lost a mod's type to the null of the assemblies scanned after it).
            if (assembly.GetName().Name is "assembly_valheim" || assembly.GetName().Name.StartsWith("UnityEngine", StringComparison.Ordinal))
            {
                found = match;
                break;
            }

            found ??= match;
        }

        TypeCache[name] = found;
        return found;
    }
}
