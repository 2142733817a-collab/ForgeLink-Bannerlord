using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ForgeLink.Protocol;
using TaleWorlds.DotNet;
using TaleWorlds.Engine;

namespace ForgeLink.Editor
{
    internal static class ManagedScriptCatalog
    {
        public static HashSet<string> Capture()
        {
            var property = typeof(Managed).GetProperty("ModuleTypes", BindingFlags.Static | BindingFlags.NonPublic);
            if (!(property?.GetValue(null, null) is IDictionary registered))
                throw new InvalidOperationException("编辑器脚本注册表尚未准备好。");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (DictionaryEntry item in registered)
            {
                if (!(item.Value is Type type) || type.IsAbstract || !typeof(ScriptComponentBehavior).IsAssignableFrom(type)) continue;
                string name = Name(type);
                if (!ManagedScriptCatalogWire.ValidName(name)) throw new InvalidOperationException("编辑器脚本名称无法安全检查。");
                names.Add(name);
            }
            ManagedScriptCatalogWire.Validate(names);
            return names;
        }
        public static string Encode() => ManagedScriptCatalogWire.Encode(Capture());
        public static string[] Requirements(GameEntity entity)
        {
            if (entity == null || entity.Pointer == UIntPtr.Zero) return Array.Empty<string>();
            var all = new List<GameEntity> { entity }; var children = new List<GameEntity>();
            entity.GetChildrenRecursive(ref children);
            if (children.Count > 512) throw new InvalidOperationException("预制体子物件过多，无法安全检查脚本。");
            all.AddRange(children);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in all.Where(value => value != null && value.Pointer != UIntPtr.Zero))
                foreach (var script in item.GetScriptComponents())
                {
                    if (script == null) continue;
                    string name = Name(script.GetType());
                    if (!ManagedScriptCatalogWire.ValidName(name)) throw new InvalidOperationException("预制体脚本名称无效。");
                    names.Add(name);
                    if (names.Count > 64) throw new InvalidOperationException("预制体脚本过多，无法安全同步。");
                }
            return names.OrderBy(value => value, StringComparer.Ordinal).ToArray();
        }
        private static string Name(Type type)
        {
            var attributes = type.GetCustomAttributes(typeof(ScriptComponentParams), true);
            if (attributes.Length != 0 && attributes[0] is ScriptComponentParams parameters && !string.IsNullOrEmpty(parameters.NameOverride))
                return parameters.NameOverride;
            return type.Name;
        }
    }
}
