using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace KeepOriginalTextures
{
    /// <summary>Somewhere textures come from: the base game, an expansion or a mod.</summary>
    public sealed class Source
    {
        public string Id;
        public string Label;
        public ModContentPack Mod; // null for the base game
        private StyleCategoryDef category;

        /// <summary>Only carries the label Worldbuilder prints under a style. Never added to the game's defs.</summary>
        public StyleCategoryDef Category => category ??= new StyleCategoryDef
        {
            defName = "KOT_" + Id,
            label = Label,
            thingDefStyles = new List<ThingDefStyle>()
        };
    }

    /// <summary>
    /// Finds which source ships which texture, including ones hidden behind a later mod's file with the
    /// same name, and makes a hidden one loadable by giving it a path of its own.
    /// </summary>
    public static class Textures
    {
        public const string AliasRoot = "KOT/";
        public const string CoreId = "vanilla";
        public static readonly string[] Dirs = { "_north", "_east", "_south", "_west" };

        public static readonly Source Core = new Source { Id = CoreId, Label = "Vanilla" };
        private static List<Source> sources;
        private static Dictionary<string, Source> byId;
        private static Dictionary<string, string> coreKeys; // any casing -> real path
        private static HashSet<string> coreFolders;
        private static readonly HashSet<string> aliased = new HashSet<string>();

        /// <summary>The base game first, then every mod in load order.</summary>
        public static List<Source> Sources
        {
            get
            {
                if (sources == null) Init();
                return sources;
            }
        }

        public static IEnumerable<string> CoreKeys
        {
            get
            {
                if (sources == null) Init();
                return coreKeys.Values;
            }
        }

        private static void Init()
        {
            Core.Label = "KOT_Vanilla".Translate();
            var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            const string root = "Textures/";
            foreach (var p in Waylith.Resources.EnumerateResourcePaths("Textures",
                         Waylith.Resources.LoadAllExtensionsFor(typeof(Waylith.Rendering.Texture2D))))
            {
                if (!p.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                var key = p.Substring(root.Length);
                keys[key] = key;
                int i = key.LastIndexOf('/');
                if (i > 0) folders.Add(key.Substring(0, i));
            }
            coreKeys = keys;
            coreFolders = folders;

            var list = new List<Source> { Core };
            foreach (var mod in LoadedModManager.RunningModsListForReading)
            {
                if (mod == KeepOriginalTexturesMod.Pack) continue;
                list.Add(new Source { Id = mod.PackageIdPlayerFacing.ToLowerInvariant(), Label = mod.Name, Mod = mod });
            }
            byId = new Dictionary<string, Source>();
            foreach (var s in list) byId[s.Id] = s;
            sources = list;
        }

        public static Source ById(string id)
        {
            if (sources == null) Init();
            return byId.TryGetValue(id, out var s) ? s : null;
        }

        public static Dictionary<string, Texture2D> Content(ModContentPack mod) =>
            mod.GetContentHolder<Texture2D>().contentList;

        public static bool Has(Source s, string key)
        {
            if (sources == null) Init();
            return s.Mod == null ? coreKeys.ContainsKey(key) : Content(s.Mod).ContainsKey(key);
        }

        public static bool HasFile(Source s, string path) => Has(s, path) || Dirs.Any(d => Has(s, path + d));

        public static bool CoreHasFolder(string path)
        {
            if (sources == null) Init();
            return coreFolders.Contains(path);
        }

        /// <summary>The source's own copy, whatever other mods put at the same path. Main thread only.</summary>
        public static Texture2D Load(Source s, string key)
        {
            if (!Has(s, key)) return null;
            return s.Mod == null
                ? Resources.Load<Texture2D>("Textures/" + key)
                : Content(s.Mod).TryGetValue(key, out var t) ? t : null;
        }

        private static string Strip(string key)
        {
            foreach (var d in Dirs)
            {
                if (key.EndsWith(d, StringComparison.Ordinal)) return key.Substring(0, key.Length - d.Length);
            }
            return key;
        }

        /// <summary>For each asked path, the sources that have it, in load order. Folders are listed with a "/" at the end.</summary>
        public static Dictionary<string, List<Source>> Providers(HashSet<string> files, HashSet<string> folders)
        {
            var result = new Dictionary<string, List<Source>>();
            void Add(string path, Source s)
            {
                if (!result.TryGetValue(path, out var list)) result[path] = list = new List<Source>();
                if (list.Count == 0 || list[list.Count - 1] != s) list.Add(s);
            }

            foreach (var s in Sources)
            {
                if (s.Mod == null)
                {
                    foreach (var f in files) if (HasFile(s, f)) Add(f, s);
                    foreach (var f in folders) if (coreFolders.Contains(f)) Add(f + "/", s);
                    continue;
                }
                foreach (var key in Content(s.Mod).Keys)
                {
                    if (files.Contains(key)) Add(key, s);
                    var bare = Strip(key);
                    if (bare.Length != key.Length && files.Contains(bare)) Add(bare, s);
                    int i = key.LastIndexOf('/');
                    if (i > 0)
                    {
                        var dir = key.Substring(0, i);
                        if (folders.Contains(dir)) Add(dir + "/", s);
                    }
                }
            }
            return result;
        }

        public static string AliasPath(Source s, string path) => AliasRoot + s.Id + "/" + path;

        /// <summary>Gives a source's copy of a texture its own path in this mod's texture list. Main thread only.</summary>
        public static void Alias(Source s, string path, bool folder)
        {
            if (!aliased.Add(s.Id + "|" + path + "|" + folder)) return;
            var alias = AliasPath(s, path);
            if (folder)
            {
                var prefix = path + "/";
                var names = s.Mod == null ? coreKeys.Values.AsEnumerable() : Content(s.Mod).Keys;
                foreach (var key in names.Where(k => k.Length > prefix.Length
                             && k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                             && k.IndexOf('/', prefix.Length) < 0).ToList())
                {
                    var tex = Load(s, key);
                    if (tex != null) Put(alias + "/" + tex.name, tex);
                }
                return;
            }

            foreach (var suffix in FileSuffixes)
            {
                var tex = Load(s, path + suffix);
                // A mod that ships only part of a set relies on the base game for the rest. Not for the
                // plain or direction images themselves: those would mix two different drawings.
                if (tex == null && s.Mod != null && suffix.EndsWith("m", StringComparison.Ordinal))
                {
                    var main = suffix == "_m" ? "" : suffix.Substring(0, suffix.Length - 1);
                    if (Has(s, path + main)) tex = Load(Core, path + suffix);
                }
                if (tex != null) Put(alias + suffix, tex);
            }
        }

        private static readonly string[] FileSuffixes =
        {
            "", "_m", "_north", "_east", "_south", "_west", "_northm", "_eastm", "_southm", "_westm"
        };

        private static void Put(string key, Texture2D tex)
        {
            var holder = KeepOriginalTexturesMod.Pack.GetContentHolder<Texture2D>();
            if (holder.contentList.ContainsKey(key)) return;
            holder.contentList.Add(key, tex);
            // Folder lookups use a second, private index.
            var index = AccessTools.Field(holder.GetType(), "contentListTrie").GetValue(holder);
            AccessTools.Method(index.GetType(), "Add", new[] { typeof(string) }).Invoke(index, new object[] { key });
        }
    }
}
