using System;
using System.Collections.Generic;
using System.Xml;

namespace KeepOriginalTextures
{
    /// <summary>What a ThingDef's graphic looked like at one moment of the patching.</summary>
    public sealed class GraphicSnapshot
    {
        public readonly Dictionary<string, string> Fields;
        public readonly bool Stuffed;

        public GraphicSnapshot(Dictionary<string, string> fields, bool stuffed)
        {
            Fields = fields;
            Stuffed = stuffed;
        }

        public string Get(string name) => Fields.TryGetValue(name, out var v) ? v : null;
        public string TexPath => Get("texPath");
    }

    /// <summary>
    /// Follows the combined def XML while mods patch it and keeps every texture path a ThingDef had,
    /// oldest first. Only looks at defs whose graphic is about to change.
    /// No game types here, so it can be tested outside the game.
    /// </summary>
    public sealed class XmlHistory
    {
        private readonly XmlDocument doc;
        private readonly Func<XmlNode, object> sourceOf;
        private readonly Dictionary<string, XmlElement> byDefName = new Dictionary<string, XmlElement>();
        private readonly Dictionary<string, List<XmlElement>> byName = new Dictionary<string, List<XmlElement>>();
        private readonly Dictionary<string, HashSet<XmlElement>> children = new Dictionary<string, HashSet<XmlElement>>();
        private readonly HashSet<string> touched = new HashSet<string>();

        public readonly Dictionary<string, List<GraphicSnapshot>> History = new Dictionary<string, List<GraphicSnapshot>>();

        public XmlHistory(XmlDocument doc, Func<XmlNode, object> sourceOf)
        {
            this.doc = doc;
            this.sourceOf = sourceOf;
            var replaced = new List<XmlElement>();
            foreach (XmlNode n in doc.DocumentElement.ChildNodes)
            {
                if (!IsThingDef(n)) continue;
                var old = Index((XmlElement)n);
                if (old != null) replaced.Add(old);
            }
            // A mod that redefines a whole def replaces the earlier one without any patch.
            foreach (var old in replaced)
            {
                Record(DefName(old), old);
                touched.Add(DefName(old));
            }
            Flush();
        }

        public void Attach()
        {
            doc.NodeInserting += Before;
            doc.NodeRemoving += Before;
            doc.NodeChanging += Before;
            doc.NodeInserted += Inserted;
            doc.NodeRemoved += Removed;
        }

        public void Detach()
        {
            doc.NodeInserting -= Before;
            doc.NodeRemoving -= Before;
            doc.NodeChanging -= Before;
            doc.NodeInserted -= Inserted;
            doc.NodeRemoved -= Removed;
        }

        /// <summary>Call when one mod's patches are done: notes the graphics it left behind.</summary>
        public void Flush()
        {
            foreach (var name in touched)
            {
                if (byDefName.TryGetValue(name, out var node)) Record(name, node);
            }
            touched.Clear();
        }

        private static bool IsThingDef(XmlNode n) => n is XmlElement e && e.Name == "ThingDef";

        private static string DefName(XmlElement e)
        {
            var t = e["defName"]?.InnerText;
            return string.IsNullOrWhiteSpace(t) ? null : t.Trim();
        }

        private static string Attr(XmlElement e, string name)
        {
            var v = e.GetAttribute(name);
            return v.Length == 0 ? null : v;
        }

        /// <summary>Returns the def this one replaces, if any.</summary>
        private XmlElement Index(XmlElement e)
        {
            XmlElement old = null;
            var dn = DefName(e);
            if (dn != null)
            {
                byDefName.TryGetValue(dn, out old);
                byDefName[dn] = e;
            }
            var name = Attr(e, "Name");
            if (name != null)
            {
                if (!byName.TryGetValue(name, out var list)) byName[name] = list = new List<XmlElement>();
                list.Add(e);
            }
            var parent = Attr(e, "ParentName");
            if (parent != null)
            {
                if (!children.TryGetValue(parent, out var set)) children[parent] = set = new HashSet<XmlElement>();
                set.Add(e);
            }
            return old == e ? null : old;
        }

        private void Inserted(object s, XmlNodeChangedEventArgs e)
        {
            if (e.NewParent == doc.DocumentElement && IsThingDef(e.Node)) Index((XmlElement)e.Node);
        }

        private void Removed(object s, XmlNodeChangedEventArgs e)
        {
            if (e.OldParent != doc.DocumentElement || !IsThingDef(e.Node)) return;
            var el = (XmlElement)e.Node;
            var dn = DefName(el);
            if (dn != null && byDefName.TryGetValue(dn, out var cur) && cur == el) byDefName.Remove(dn);
            var name = Attr(el, "Name");
            if (name != null && byName.TryGetValue(name, out var list)) list.Remove(el);
            var parent = Attr(el, "ParentName");
            if (parent != null && children.TryGetValue(parent, out var set)) set.Remove(el);
        }

        private static bool Relevant(string name) =>
            name == "graphicData" || name == "costStuffCount" || name == "stuffCategories";

        private void Before(object s, XmlNodeChangedEventArgs e)
        {
            var root = doc.DocumentElement;
            XmlNode parent = e.Action == XmlNodeChangedAction.Insert ? e.NewParent
                : e.Action == XmlNodeChangedAction.Remove ? e.OldParent
                : e.Node.ParentNode;

            if (parent == root)
            {
                if (IsThingDef(e.Node)) Touch((XmlElement)e.Node);
                return;
            }

            bool relevant = Relevant(e.Node.Name);
            for (var n = parent; n != null; n = n.ParentNode)
            {
                if (n.ParentNode == root)
                {
                    if (relevant && IsThingDef(n)) Touch((XmlElement)n);
                    return;
                }
                relevant |= Relevant(n.Name);
            }
        }

        private void Touch(XmlElement def)
        {
            TouchOne(def);
            var name = Attr(def, "Name");
            if (name != null) TouchChildren(name, 0);
        }

        private void TouchChildren(string name, int depth)
        {
            if (depth > 30 || !children.TryGetValue(name, out var set)) return;
            foreach (var c in set)
            {
                TouchOne(c);
                var n = Attr(c, "Name");
                if (n != null && n != name) TouchChildren(n, depth + 1);
            }
        }

        private void TouchOne(XmlElement def)
        {
            var dn = DefName(def);
            if (dn == null || !touched.Add(dn)) return;
            // For a whole def being swapped, the old one is still the indexed one here.
            if (!History.ContainsKey(dn) && byDefName.TryGetValue(dn, out var current)) Record(dn, current);
        }

        private void Record(string defName, XmlElement node)
        {
            var snap = Resolve(node);
            if (string.IsNullOrEmpty(snap.TexPath)) return;
            if (!History.TryGetValue(defName, out var list)) History[defName] = list = new List<GraphicSnapshot>();
            foreach (var old in list)
            {
                if (old.TexPath == snap.TexPath && old.Get("graphicClass") == snap.Get("graphicClass")) return;
            }
            list.Add(snap);
        }

        private GraphicSnapshot Resolve(XmlElement node)
        {
            var chain = new List<XmlElement>();
            for (var n = node; n != null && !chain.Contains(n); n = ParentOf(n)) chain.Add(n);

            var fields = new Dictionary<string, string>();
            bool stuffed = false;
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                var count = chain[i]["costStuffCount"];
                if (count != null) stuffed = int.TryParse(count.InnerText.Trim(), out var c) && c > 0;
                var gd = chain[i]["graphicData"];
                if (gd == null) continue;
                if (string.Equals(gd.GetAttribute("Inherit"), "false", StringComparison.OrdinalIgnoreCase)) fields.Clear();
                foreach (XmlNode f in gd.ChildNodes)
                {
                    if (f is XmlElement fe && fe["li"] == null) fields[fe.Name] = fe.InnerText.Trim();
                }
            }
            return new GraphicSnapshot(fields, stuffed);
        }

        private XmlElement ParentOf(XmlElement node)
        {
            var p = Attr(node, "ParentName");
            if (p == null || !byName.TryGetValue(p, out var list) || list.Count == 0) return null;
            if (list.Count > 1)
            {
                var mine = sourceOf(node);
                foreach (var c in list)
                {
                    if (c != node && Equals(sourceOf(c), mine)) return c;
                }
            }
            return list[0];
        }
    }
}
