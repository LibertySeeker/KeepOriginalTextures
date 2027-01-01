using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace KeepOriginalTextures
{
    /// <summary>Worldbuilder is reached by name, so this mod builds without its dll.</summary>
    public static class WorldbuilderPatches
    {
        private static FieldInfo windowDef, windowStyles, windowData, windowTab, dataColor;
        private static PropertyInfo dataStyle;
        private static MethodInfo applyChanges;
        private static object drawing;

        private sealed class TintState
        {
            public ThingStyleDef Style;
            public Color? Set;
        }
        private static readonly ConditionalWeakTable<object, TintState> tints = new ConditionalWeakTable<object, TintState>();

        public static void Apply()
        {
            var window = AccessTools.TypeByName("Worldbuilder.Window_ThingCustomization");
            var data = AccessTools.TypeByName("Worldbuilder.CustomizationData");
            var util = AccessTools.TypeByName("Worldbuilder.CustomizationGraphicUtility");
            if (window == null || data == null || util == null)
            {
                Log.Warning("[Keep Original Textures] Worldbuilder is not active, so there is no Customize window to add to.");
                return;
            }
            windowDef = Need(AccessTools.Field(window, "thingDef"), "thingDef");
            windowStyles = Need(AccessTools.Field(window, "availableStyles"), "availableStyles");
            windowData = Need(AccessTools.Field(window, "customizationData"), "customizationData");
            windowTab = Need(AccessTools.Field(window, "currentAppearanceTab"), "currentAppearanceTab");
            applyChanges = Need(AccessTools.Method(window, "ApplyVisualChanges"), "ApplyVisualChanges");
            dataColor = Need(AccessTools.Field(data, "color"), "color");
            dataStyle = Need(AccessTools.Property(data, "styleDef"), "styleDef");

            var h = KeepOriginalTexturesMod.Harmony;
            HarmonyMethod Mine(string name) => new HarmonyMethod(typeof(WorldbuilderPatches), name);
            h.Patch(Need(AccessTools.Method(data, "ExposeData"), "ExposeData"), prefix: Mine(nameof(BeforeExpose)));
            foreach (var name in new[] { "GetGraphic", "GetGraphicForDef" })
                h.Patch(Need(AccessTools.Method(data, name), name), prefix: Mine(nameof(BeforeGetGraphic)));
            h.Patch(Need(AccessTools.Method(window, "GetAvailableStylesForThing"), "GetAvailableStylesForThing"), postfix: Mine(nameof(AddStyles)));
            h.Patch(AccessTools.GetDeclaredConstructors(window, false).First(), postfix: Mine(nameof(WindowOpened)));
            h.Patch(applyChanges, prefix: Mine(nameof(BeforeApply)));
            h.Patch(Need(AccessTools.Method(util, "DrawCustomizedGraphic"), "DrawCustomizedGraphic"), prefix: Mine(nameof(BeforeDraw)));
            h.Patch(Need(AccessTools.Method(window, "DrawAppearanceTab"), "DrawAppearanceTab"),
                prefix: Mine(nameof(BeforeTab)), transpiler: Mine(nameof(SplitUploadButton)));
        }

        private static T Need<T>(T member, string name) where T : class =>
            member ?? throw new MissingMemberException("Worldbuilder no longer has " + name);

        private static void BeforeExpose()
        {
            if (Scribe.mode != LoadSaveMode.LoadingVars) return;
            var node = Scribe.loader.curXmlParent;
            Offers.EnsureLoaded(node?["styleDef"]?.InnerText);
            Offers.EnsureLoaded(node?["originalStyleDef"]?.InnerText);
        }

        /// <summary>
        /// While a save loads, images can't be fetched yet. Worldbuilder would remember the failure,
        /// so it gets "nothing for now" and asks again when loading is done.
        /// </summary>
        private static bool BeforeGetGraphic(object __instance, ref Graphic __result)
        {
            var offer = Offers.For((ThingStyleDef)dataStyle.GetValue(__instance));
            if (offer == null || (offer.Ready && UnityData.IsInMainThread)) return true;
            __result = null;
            return false;
        }

        private static void AddStyles(object __instance, List<ThingStyleDef> __result)
        {
            var mine = Offers.StylesFor((ThingDef)windowDef.GetValue(__instance)).Where(s => !__result.Contains(s)).ToList();
            int at = __result.Count > 0 && __result[0] == null ? 1 : 0;
            __result.InsertRange(at, mine);
        }

        private static void WindowOpened(object __instance)
        {
            var data = windowData.GetValue(__instance);
            var style = (ThingStyleDef)dataStyle.GetValue(data);
            var tint = Offers.For(style)?.Tint;
            var state = tints.GetOrCreateValue(__instance);
            state.Style = style;
            state.Set = tint != null && Equals(dataColor.GetValue(data), tint) ? tint : null;
        }

        /// <summary>Start a texture in its own colours, and undo that when another one is chosen.</summary>
        private static void BeforeApply(object __instance)
        {
            var data = windowData.GetValue(__instance);
            var style = (ThingStyleDef)dataStyle.GetValue(data);
            var state = tints.GetOrCreateValue(__instance);
            if (state.Style == style) return;
            state.Style = style;
            var color = (Color?)dataColor.GetValue(data);
            if (state.Set != null && color == state.Set) color = null;
            state.Set = null;
            if (color == null) color = state.Set = Offers.For(style)?.Tint;
            dataColor.SetValue(data, color);
        }

        private static void BeforeDraw(object data, ref Color color)
        {
            if (data == null || dataColor.GetValue(data) != null) return;
            var tint = Offers.For((ThingStyleDef)dataStyle.GetValue(data))?.Tint;
            if (tint != null) color = tint.Value;
        }

        private static void BeforeTab(object __instance) => drawing = __instance;

        private static IEnumerable<CodeInstruction> SplitUploadButton(IEnumerable<CodeInstruction> code)
        {
            var button = AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonText),
                new[] { typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?) });
            bool upload = false, done = false;
            foreach (var c in code)
            {
                if (c.opcode == OpCodes.Ldstr && (string)c.operand == "WB_CustomizeUploadImage") upload = true;
                if (upload && !done && c.Calls(button))
                {
                    c.opcode = OpCodes.Call;
                    c.operand = AccessTools.Method(typeof(WorldbuilderPatches), nameof(UploadAndPick));
                    done = true;
                }
                yield return c;
            }
            if (!done) Log.Warning("[Keep Original Textures] Could not find Worldbuilder's Upload image button, so the texture picker has no button.");
        }

        public static bool UploadAndPick(Rect rect, string label, bool background, bool sound, bool active, TextAnchor? anchor)
        {
            var left = rect.LeftPartPixels(rect.width / 2f);
            var right = rect.RightPartPixels(rect.width / 2f);
            var window = drawing;
            if (Widgets.ButtonText(right, "KOT_GameTexture".Translate(), background, sound, active, anchor))
            {
                var def = (ThingDef)windowDef.GetValue(window);
                Find.WindowStack.Add(new Dialog_PickTexture(def, entry => Use(window, def, entry)));
            }
            TooltipHandler.TipRegion(right, "KOT_GameTextureDesc".Translate());
            return Widgets.ButtonText(left, label, background, sound, active, anchor);
        }

        private static void Use(object window, ThingDef def, PickEntry entry)
        {
            var style = Offers.Pick(def, entry);
            var styles = (List<ThingStyleDef>)windowStyles.GetValue(window);
            if (!styles.Contains(style)) styles.Add(style);
            dataStyle.SetValue(windowData.GetValue(window), style);
            windowTab.SetValue(window, 1);
            applyChanges.Invoke(window, null);
        }
    }
}
