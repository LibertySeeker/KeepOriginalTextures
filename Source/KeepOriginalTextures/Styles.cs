using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace KeepOriginalTextures
{
    /// <summary>One texture offered for one def.</summary>
    public sealed class Offer
    {
        public ThingDef Def;
        public Source Source;
        public string Path;
        public Type GraphicClass;
        public GraphicSnapshot Snapshot; // null: same settings as the def has now
        public bool Picked;              // chosen in the texture picker
        public ThingStyleDef Style;
        public bool Ready;               // its images are in place and it can be drawn
        public Color? Tint;              // colour to start from, null for the thing's own

        public bool Folder => Offers.UsesFolder(GraphicClass);

        /// <summary>Saved with the game, and enough to rebuild the style when it is loaded.</summary>
        public string DefName => string.Join("|", Picked ? Offers.PickPrefix : Offers.OriginalPrefix,
            Def.defName, Source.Id, GraphicClass.Name, Path);
    }

    /// <summary>
    /// Works out which textures each def can be offered, and turns one into a style only when it is
    /// shown or loaded, so nothing extra is loaded at startup.
    /// </summary>
    public static class Offers
    {
        public const string OriginalPrefix = "KOT_Original";
        public const string PickPrefix = "KOT_Picked";

        private static Dictionary<ThingDef, List<Offer>> offers = new Dictionary<ThingDef, List<Offer>>();
        private static readonly Dictionary<ThingStyleDef, Offer> byStyle = new Dictionary<ThingStyleDef, Offer>();
        private static readonly Dictionary<string, Offer> byDefName = new Dictionary<string, Offer>();
        private static Dictionary<string, ThingDef> owners;
        private static readonly object sync = new object();

        public static bool UsesFolder(Type c) =>
            typeof(Graphic_Collection).IsAssignableFrom(c) || typeof(Graphic_Appearances).IsAssignableFrom(c);

        private static bool Wanted(ThingDef d) => d?.graphicData != null
            && (d.category == ThingCategory.Building || d.category == ThingCategory.Item || d.category == ThingCategory.Plant)
            && !d.graphicData.texPath.NullOrEmpty() && d.graphicData.graphicClass != null;

        public static Offer For(ThingStyleDef style)
        {
            if (style == null) return null;
            lock (sync) return byStyle.TryGetValue(style, out var o) ? o : null;
        }

        public static void Build(Dictionary<string, List<GraphicSnapshot>> history)
        {
            // "first" is how the def was set up before any patch, when it already used this same path.
            var asked = new List<(ThingDef def, string path, Type cls, GraphicSnapshot snap, GraphicSnapshot first)>();
            foreach (var def in DefDatabase<ThingDef>.AllDefsListForReading)
            {
                if (!Wanted(def)) continue;
                var gd = def.graphicData;
                GraphicSnapshot first = null;
                if (history.TryGetValue(def.defName, out var snaps))
                {
                    foreach (var s in snaps)
                    {
                        var cls = ParseClass(s.Get("graphicClass"));
                        if (cls == null) continue;
                        // The same path can still be another image when it changes between a file and a folder.
                        if (s.TexPath == gd.texPath && UsesFolder(cls) == UsesFolder(gd.graphicClass)) first ??= s;
                        else asked.Add((def, s.TexPath, cls, s, null));
                    }
                }
                asked.Add((def, gd.texPath, gd.graphicClass, null, first));
            }

            var files = new HashSet<string>();
            var folders = new HashSet<string>();
            foreach (var a in asked) (UsesFolder(a.cls) ? folders : files).Add(a.path);
            var providers = Textures.Providers(files, folders);

            var result = new Dictionary<ThingDef, List<Offer>>();
            foreach (var a in asked)
            {
                bool folder = UsesFolder(a.cls);
                if (!providers.TryGetValue(folder ? a.path + "/" : a.path, out var from)) continue;
                for (int i = 0; i < from.Count; i++)
                {
                    if (a.snap == null)
                    {
                        // This is the texture in use. A file is taken from the last source, a folder from all of them.
                        if (folder ? from.Count == 1 : i == from.Count - 1) continue;
                    }
                    if (!result.TryGetValue(a.def, out var list)) result[a.def] = list = new List<Offer>();
                    if (list.Any(o => o.Source == from[i] && o.Path == a.path && o.Folder == folder)) continue;
                    bool official = from[i].Mod == null || from[i].Mod.IsOfficialMod;
                    list.Add(new Offer
                    {
                        Def = a.def, Source = from[i], Path = a.path, GraphicClass = a.cls,
                        Snapshot = a.snap ?? (official ? a.first : null)
                    });
                }
            }
            foreach (var key in result.Keys.ToList())
            {
                result[key] = result[key].OrderBy(o => o.Source.Mod == null ? 0 : o.Source.Mod.IsOfficialMod ? 1 : 2).ToList();
            }
            offers = result;
            Log.Message($"[Keep Original Textures] {result.Values.Sum(l => l.Count)} replaced textures kept for {result.Count} things.");
        }

        private static Type ParseClass(string name) =>
            name.NullOrEmpty() ? null : GenTypes.GetTypeInAnyAssembly(name, "Verse");

        /// <summary>Styles to add to the Customize window for this def. Main thread only.</summary>
        public static IEnumerable<ThingStyleDef> StylesFor(ThingDef def)
        {
            var all = new List<Offer>();
            if (offers.TryGetValue(def, out var list)) all.AddRange(list);
            lock (sync) all.AddRange(byDefName.Values.Where(o => o.Picked && o.Def == def));
            foreach (var o in all)
            {
                Activate(o);
                var g = o.Style.graphicData.Graphic;
                if (g != null && g != BaseContent.BadGraphic) yield return o.Style;
            }
        }

        public static ThingStyleDef Pick(ThingDef def, PickEntry entry)
        {
            var o = new Offer
            {
                Def = def, Source = entry.Source, Path = entry.Path, Picked = true,
                GraphicClass = entry.Multi ? typeof(Graphic_Multi) : typeof(Graphic_Single)
            };
            lock (sync) if (byDefName.TryGetValue(o.DefName, out var known)) o = known;
            Activate(o);
            return o.Style;
        }

        /// <summary>Called before a saved customization is read, so the style it names exists.</summary>
        public static void EnsureLoaded(string defName)
        {
            if (defName == null || !defName.StartsWith("KOT_", StringComparison.Ordinal)) return;
            lock (sync) if (byDefName.ContainsKey(defName)) return;
            var parts = defName.Split(new[] { '|' }, 5);
            if (parts.Length != 5) return;
            var def = DefDatabase<ThingDef>.GetNamedSilentFail(parts[1]);
            if (def?.graphicData == null) return;
            var source = Textures.ById(parts[2]);
            var cls = ParseClass(parts[3]);
            if (source == null || cls == null) return;

            Offer o = null;
            if (offers.TryGetValue(def, out var list)) o = list.FirstOrDefault(x => x.DefName == defName);
            if (o == null)
            {
                // Not replaced any more, but the image may still be there.
                o = new Offer { Def = def, Source = source, Path = parts[4], GraphicClass = cls, Picked = parts[0] == PickPrefix };
                bool there = !o.Folder ? Textures.HasFile(source, o.Path)
                    : source.Mod == null ? Textures.CoreHasFolder(o.Path)
                    : Textures.Content(source.Mod).Keys.Any(k => k.StartsWith(o.Path + "/", StringComparison.Ordinal));
                if (!there || o.DefName != defName) return;
            }
            Activate(o);
        }

        private static void Activate(Offer o)
        {
            lock (sync)
            {
                if (o.Style != null) return;
                var gd = new GraphicData();
                gd.CopyFrom(o.Def.graphicData);
                gd.texPath = Textures.AliasPath(o.Source, o.Path);
                gd.graphicClass = o.GraphicClass;
                if (o.Picked) SetUpPicked(o, gd);
                else if (o.Snapshot != null) SetUpOriginal(o, gd);
                gd.shaderType ??= ShaderTypeDefOf.Cutout;

                var style = new ThingStyleDef
                {
                    defName = o.DefName,
                    label = o.Source.Label,
                    graphicData = gd,
                    uiIconScale = o.Def.uiIconScale,
                    modContentPack = KeepOriginalTexturesMod.Pack,
                    generated = true
                };
                style.ResolveDefNameHash();
                var category = o.Picked
                    ? new StyleCategoryDef { defName = "KOT_Name", label = LastPart(o.Path), thingDefStyles = new List<ThingDefStyle>() }
                    : o.Source.Category;
                AccessTools.Field(typeof(ThingStyleDef), "cachedCategory").SetValue(style, category);
                AccessTools.Field(typeof(ThingStyleDef), "hasCategory").SetValue(style, (bool?)true);

                DefDatabase<ThingStyleDef>.Add(style);
                GiveHash(style);
                o.Style = style;
                byStyle[style] = o;
                byDefName[o.DefName] = o;

                // Runs at once in play, and on the main thread at the end when a save is loading.
                LongEventHandler.ExecuteWhenFinished(() => Textures.Alias(o.Source, o.Path, o.Folder));
                style.PostLoad();
                LongEventHandler.ExecuteWhenFinished(() => o.Ready = true);
            }
        }

        public static string LastPart(string path) => path.Substring(path.LastIndexOf('/') + 1);

        private static void GiveHash(ThingStyleDef style)
        {
            var taken = (Dictionary<Type, HashSet<ushort>>)AccessTools.Field(typeof(ShortHashGiver), "takenHashesPerDeftype").GetValue(null);
            if (!taken.TryGetValue(typeof(ThingStyleDef), out var set)) taken[typeof(ThingStyleDef)] = set = new HashSet<ushort>();
            AccessTools.Method(typeof(ShortHashGiver), "GiveShortHash").Invoke(null, new object[] { style, typeof(ThingStyleDef), set });
            DefDatabase<ThingStyleDef>.InitializeShortHashDictionary();
        }

        private static void SetUpOriginal(Offer o, GraphicData gd)
        {
            var s = o.Snapshot;
            var fresh = new GraphicData();
            T Read<T>(string name, T fallback)
            {
                var text = s.Get(name);
                if (text.NullOrEmpty()) return fallback;
                try { return ParseHelper.FromString<T>(text); }
                catch (Exception) { return fallback; }
            }
            Vector3? ReadOffset(string name) => s.Get(name).NullOrEmpty() ? (Vector3?)null : Read(name, Vector3.zero);

            gd.shaderType = s.Get("shaderType").NullOrEmpty() ? null : DefDatabase<ShaderTypeDef>.GetNamedSilentFail(s.Get("shaderType"));
            gd.maskPath = s.Get("maskPath");
            gd.drawSize = Read("drawSize", fresh.drawSize);
            gd.color = Read("color", fresh.color);
            gd.colorTwo = Read("colorTwo", fresh.colorTwo);
            gd.drawOffset = Read("drawOffset", fresh.drawOffset);
            gd.drawOffsetNorth = ReadOffset("drawOffsetNorth");
            gd.drawOffsetEast = ReadOffset("drawOffsetEast");
            gd.drawOffsetSouth = ReadOffset("drawOffsetSouth");
            gd.drawOffsetWest = ReadOffset("drawOffsetWest");
            gd.drawRotated = Read("drawRotated", fresh.drawRotated);
            gd.allowFlip = Read("allowFlip", fresh.allowFlip);
            gd.flipExtraRotation = Read("flipExtraRotation", fresh.flipExtraRotation);
            gd.onGroundRandomRotateAngle = Read("onGroundRandomRotateAngle", fresh.onGroundRandomRotateAngle);

            // A thing a mod made buildable from materials would paint the old image in the material's colour.
            if (!s.Stuffed && (o.Def.MadeFromStuff || gd.color != o.Def.graphicData.color)) o.Tint = gd.color;
        }

        private static void SetUpPicked(Offer o, GraphicData gd)
        {
            bool mask = o.GraphicClass == typeof(Graphic_Multi)
                ? Textures.Dirs.Any(d => Textures.Has(o.Source, o.Path + d + "m"))
                : Textures.Has(o.Source, o.Path + Graphic_Single.MaskSuffix);
            if (mask) gd.shaderType = ShaderTypeDefOf.CutoutComplex;
            else
            {
                if (gd.shaderType == ShaderTypeDefOf.CutoutComplex) gd.shaderType = ShaderTypeDefOf.Cutout;
                gd.color = Color.white;
                o.Tint = Color.white;
            }
            gd.colorTwo = Color.white;
            gd.maskPath = null;
            gd.linkType = LinkDrawerType.None;
            gd.asymmetricLink = null;
            gd.cornerOverlayPath = null;
            gd.attachments = null;
            gd.drawSize = PickedSize(o.Def, o.Path, gd.drawSize);
        }

        /// <summary>Path of a texture to the first thing that uses it, for names and proportions.</summary>
        public static Dictionary<string, ThingDef> Owners
        {
            get
            {
                if (owners == null)
                {
                    var map = new Dictionary<string, ThingDef>(StringComparer.OrdinalIgnoreCase);
                    foreach (var d in DefDatabase<ThingDef>.AllDefsListForReading)
                    {
                        if (d.graphicData?.texPath != null && !d.IsBlueprint && !d.IsFrame) map.TryAdd(d.graphicData.texPath, d);
                    }
                    owners = map;
                }
                return owners;
            }
        }

        /// <summary>Same footprint: the size it normally has. Otherwise its own proportions, inside the size this thing has.</summary>
        private static Vector2 PickedSize(ThingDef def, string path, Vector2 box)
        {
            if (!Owners.TryGetValue(path, out var owner)) return box;
            var own = owner.graphicData.drawSize;
            if (own.x <= 0f || own.y <= 0f) return box;
            if (owner.size == def.size) return own;
            float k = Mathf.Min(box.x / own.x, box.y / own.y);
            return new Vector2(own.x * k, own.y * k);
        }
    }
}
