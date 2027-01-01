using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace KeepOriginalTextures
{
    public sealed class PickEntry
    {
        public Source Source;
        public string Path;
        public bool Multi;
        public string Label;
        public string Search;
        private Texture2D[] images;

        public bool Loaded => images != null;

        /// <summary>North, east, south, west. A missing side falls back like the game does.</summary>
        public Texture2D Image(int side)
        {
            if (images == null)
            {
                images = new Texture2D[4];
                for (int i = 0; i < 4; i++) images[i] = Multi ? Textures.Load(Source, Path + Textures.Dirs[i]) : null;
                var any = images[0] ?? images[2] ?? images[1] ?? images[3] ?? Textures.Load(Source, Path);
                images[1] ??= images[3];
                images[3] ??= images[1];
                for (int i = 0; i < 4; i++) images[i] ??= any;
            }
            return images[side];
        }
    }

    public static class PickList
    {
        private static List<PickEntry> all;

        public static List<PickEntry> All => all ??= Build();

        private static List<PickEntry> Build()
        {
            var result = new List<PickEntry>();
            var owners = Offers.Owners;
            foreach (var source in Textures.Sources)
            {
                var keys = source.Mod == null ? Textures.CoreKeys : Textures.Content(source.Mod).Keys;
                var multi = new HashSet<string>();
                foreach (var key in keys)
                {
                    string path = key;
                    bool sided = false;
                    foreach (var d in Textures.Dirs)
                    {
                        if (key.EndsWith(d, StringComparison.Ordinal))
                        {
                            path = key.Substring(0, key.Length - d.Length);
                            sided = true;
                        }
                        else if (key.EndsWith(d + "m", StringComparison.Ordinal)) path = null;
                        if (path == null) break;
                    }
                    if (path == null || (sided && !multi.Add(path))) continue;
                    // Colour masks belong to another image.
                    if (!sided && key.EndsWith(Graphic_Single.MaskSuffix, StringComparison.Ordinal)
                        && (Textures.Has(source, key.Substring(0, key.Length - 2)) || Textures.Has(Textures.Core, key.Substring(0, key.Length - 2)))) continue;

                    var thing = owners.TryGetValue(path, out var owner) ? owner.LabelCap.ToString() : null;
                    var name = Offers.LastPart(path);
                    result.Add(new PickEntry
                    {
                        Source = source, Path = path, Multi = sided,
                        Label = thing ?? name,
                        Search = (path + " " + thing + " " + source.Label).ToLowerInvariant()
                    });
                }
            }
            result.SortBy(e => e.Label);
            return result;
        }
    }

    public class Dialog_PickTexture : Window
    {
        private const float Tile = 112f, Gap = 8f, LabelHeight = 36f, Side = 210f;
        private const int LoadsPerFrame = 6;

        private readonly ThingDef def;
        private readonly Action<PickEntry> use;
        private static string search = "";
        private static bool icons;
        private static string sourceId;
        private List<PickEntry> shown;
        private PickEntry selected;
        private Vector2 scroll;

        public override Vector2 InitialSize => new Vector2(960f, 720f);

        public Dialog_PickTexture(ThingDef def, Action<PickEntry> use)
        {
            this.def = def;
            this.use = use;
            doCloseX = true;
            draggable = true;
            forcePause = true;
            absorbInputAroundWindow = true;
            closeOnAccept = false;
        }

        private void Filter()
        {
            var words = search.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            shown = PickList.All.Where(e =>
                (icons || !e.Path.StartsWith("UI/", StringComparison.OrdinalIgnoreCase))
                && (sourceId == null || e.Source.Id == sourceId)
                && words.All(w => e.Search.Contains(w, StringComparison.Ordinal))).ToList();
            scroll = Vector2.zero;
        }

        public override void DoWindowContents(Rect inRect)
        {
            if (shown == null) Filter();
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(inRect.x, inRect.y, inRect.width - 40f, 34f), "KOT_PickTitle".Translate(def.label));
            Text.Font = GameFont.Small;

            float y = inRect.y + 40f;
            var typed = Widgets.TextField(new Rect(inRect.x, y, 320f, 30f), search);
            if (typed != search)
            {
                search = typed;
                Filter();
            }
            if (search.Length == 0)
            {
                GUI.color = Color.gray;
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(new Rect(inRect.x + 8f, y, 300f, 30f), "KOT_SearchHint".Translate());
                Text.Anchor = TextAnchor.UpperLeft;
                GUI.color = Color.white;
            }
            var from = sourceId == null ? "KOT_AllSources".Translate().ToString() : Textures.ById(sourceId)?.Label ?? sourceId;
            if (Widgets.ButtonText(new Rect(inRect.x + 330f, y, 260f, 30f), from.Truncate(250f))) SourceMenu();
            bool was = icons;
            Widgets.CheckboxLabeled(new Rect(inRect.x + 605f, y, 190f, 30f), "KOT_ShowIcons".Translate(), ref icons);
            if (was != icons) Filter();
            y += 38f;

            var grid = new Rect(inRect.x, y, inRect.width - Side - 12f, inRect.yMax - y - 26f);
            DrawGrid(grid);
            Widgets.Label(new Rect(grid.x, grid.yMax + 4f, grid.width, 24f), "KOT_Count".Translate(shown.Count));
            DrawSide(new Rect(grid.xMax + 12f, y, Side, inRect.yMax - y));
        }

        private void SourceMenu()
        {
            void Choose(string id)
            {
                sourceId = id;
                Filter();
            }
            var options = new List<FloatMenuOption> { new FloatMenuOption("KOT_AllSources".Translate(), () => Choose(null)) };
            options.AddRange(PickList.All.GroupBy(e => e.Source)
                .OrderBy(g => g.Key.Mod == null ? 0 : g.Key.Mod.IsOfficialMod ? 1 : 2).ThenBy(g => g.Key.Label)
                .Select(g => new FloatMenuOption(g.Key.Label + " (" + g.Count() + ")", () => Choose(g.Key.Id))));
            Find.WindowStack.Add(new FloatMenu(options));
        }

        private void DrawGrid(Rect rect)
        {
            float inner = rect.width - 16f;
            int columns = Mathf.Max(1, Mathf.FloorToInt((inner + Gap) / (Tile + Gap)));
            float row = Tile + LabelHeight + Gap;
            int rows = Mathf.CeilToInt(shown.Count / (float)columns);
            Widgets.BeginScrollView(rect, ref scroll, new Rect(0f, 0f, inner, rows * row));
            int loads = 0;
            PickEntry chosen = null;
            int first = Mathf.Max(0, Mathf.FloorToInt(scroll.y / row));
            int last = Mathf.Min(rows - 1, Mathf.FloorToInt((scroll.y + rect.height) / row));
            for (int i = first * columns; i < Mathf.Min(shown.Count, (last + 1) * columns); i++)
            {
                var e = shown[i];
                var tile = new Rect(i % columns * (Tile + Gap), i / columns * row, Tile, Tile);
                var whole = new Rect(tile.x, tile.y, Tile, Tile + LabelHeight);
                Widgets.DrawMenuSection(tile);
                if (e.Loaded || loads++ < LoadsPerFrame) Draw(tile.ContractedBy(6f), e.Image(0));
                if (e == selected) Widgets.DrawBox(tile, 2);
                Widgets.DrawHighlightIfMouseover(whole);

                Text.Font = GameFont.Tiny;
                Text.Anchor = TextAnchor.UpperCenter;
                Widgets.Label(new Rect(tile.x, tile.yMax, Tile, LabelHeight / 2f), e.Label.Truncate(Tile));
                GUI.color = Color.gray;
                Widgets.Label(new Rect(tile.x, tile.yMax + LabelHeight / 2f, Tile, LabelHeight / 2f), e.Source.Label.Truncate(Tile));
                GUI.color = Color.white;
                Text.Anchor = TextAnchor.UpperLeft;
                Text.Font = GameFont.Small;

                if (Mouse.IsOver(whole)) TooltipHandler.TipRegion(whole, e.Label + "\n" + e.Path + "\n" + e.Source.Label);
                if (Widgets.ButtonInvisible(whole))
                {
                    if (selected == e) chosen = e;
                    selected = e;
                }
            }
            Widgets.EndScrollView();
            if (chosen != null) Choose(chosen);
        }

        private static void Draw(Rect rect, Texture2D tex)
        {
            if (tex != null) GUI.DrawTexture(rect, tex, ScaleMode.ScaleToFit);
        }

        private void DrawSide(Rect rect)
        {
            Widgets.DrawMenuSection(rect);
            rect = rect.ContractedBy(10f);
            if (selected == null)
            {
                Widgets.Label(rect, "KOT_SelectHint".Translate());
                return;
            }
            var big = new Rect(rect.x, rect.y, rect.width, rect.width);
            Draw(big, selected.Image(0));
            float y = big.yMax + 6f;
            if (selected.Multi)
            {
                float small = (rect.width - 12f) / 4f;
                for (int i = 0; i < 4; i++)
                {
                    var r = new Rect(rect.x + i * (small + 4f), y, small, small);
                    Widgets.DrawLightHighlight(r);
                    // The west side is usually the east one mirrored.
                    bool mirrored = i == 3 && selected.Image(3) == selected.Image(1);
                    if (mirrored) GUI.DrawTextureWithTexCoords(r, selected.Image(3), new Rect(1f, 0f, -1f, 1f));
                    else Draw(r, selected.Image(i));
                    TooltipHandler.TipRegion(r, ((Rot4)new Rot4(i)).ToStringHuman().CapitalizeFirst());
                }
                y += small + 8f;
            }
            Widgets.Label(new Rect(rect.x, y, rect.width, rect.yMax - y - 40f),
                selected.Label + "\n" + selected.Source.Label + "\n\n" + selected.Path.Replace("/", "/ "));
            if (Widgets.ButtonText(new Rect(rect.x, rect.yMax - 34f, rect.width, 34f), "KOT_Use".Translate())) Choose(selected);
        }

        private void Choose(PickEntry e)
        {
            use(e);
            Close();
        }

        public override void OnAcceptKeyPressed()
        {
            if (selected != null) Choose(selected);
        }
    }
}
