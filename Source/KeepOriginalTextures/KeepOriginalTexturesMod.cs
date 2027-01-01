using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using HarmonyLib;
using Verse;

namespace KeepOriginalTextures
{
    public class KeepOriginalTexturesMod : Mod
    {
        public static ModContentPack Pack;
        public static readonly Harmony Harmony = new Harmony("tm4.KeepOriginalTextures");

        public KeepOriginalTexturesMod(ModContentPack content) : base(content)
        {
            Pack = content;
            // Mod classes are made before the XML patches run, whatever the load order.
            Harmony.Patch(AccessTools.Method(typeof(LoadedModManager), nameof(LoadedModManager.ApplyPatches)),
                prefix: new HarmonyMethod(typeof(PatchWatcher), nameof(PatchWatcher.Start)) { priority = Priority.First },
                finalizer: new HarmonyMethod(typeof(PatchWatcher), nameof(PatchWatcher.Stop)));
            Harmony.Patch(AccessTools.Method(typeof(PatchOperation), nameof(PatchOperation.Apply)),
                prefix: new HarmonyMethod(typeof(PatchWatcher), nameof(PatchWatcher.BeforeOperation)));
        }
    }

    public static class PatchWatcher
    {
        private static XmlHistory watching;
        private static Dictionary<PatchOperation, ModContentPack> owner;
        private static ModContentPack current;
        public static Dictionary<string, List<GraphicSnapshot>> History = new Dictionary<string, List<GraphicSnapshot>>();

        public static void Start(XmlDocument xmlDoc, Dictionary<XmlNode, LoadableXmlAsset> assetlookup)
        {
            try
            {
                owner = new Dictionary<PatchOperation, ModContentPack>();
                foreach (var mod in LoadedModManager.RunningModsListForReading)
                {
                    foreach (var op in mod.Patches) owner[op] = mod;
                }
                current = null;
                watching = new XmlHistory(xmlDoc, n => assetlookup.TryGetValue(n, out var a) ? a.mod : null);
                watching.Attach();
            }
            catch (Exception e)
            {
                watching = null;
                Log.Error("[Keep Original Textures] Could not watch the patches, so only same-name textures will be kept: " + e);
            }
        }

        public static void BeforeOperation(PatchOperation __instance)
        {
            // Operations inside other operations are not in the list and belong to the mod already running.
            if (watching == null || !owner.TryGetValue(__instance, out var mod) || mod == current) return;
            current = mod;
            watching.Flush();
        }

        public static void Stop()
        {
            if (watching == null) return;
            watching.Detach();
            watching.Flush();
            History = watching.History;
            watching = null;
            owner = null;
            current = null;
        }
    }

    [StaticConstructorOnStartup]
    public static class Startup
    {
        static Startup()
        {
            try
            {
                Offers.Build(PatchWatcher.History);
                PatchWatcher.History = new Dictionary<string, List<GraphicSnapshot>>();
                WorldbuilderPatches.Apply();
            }
            catch (Exception e)
            {
                Log.Error("[Keep Original Textures] Could not start: " + e);
            }
        }
    }
}
