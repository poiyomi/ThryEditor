using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    internal sealed partial class RetainedFields
    {
        private bool TryDecalSheet(VisualElement parent, string layer, ShaderProperty[] p)
        {
            string texture = "_DecalTexture" + (layer == "0" ? "" : layer);
            if (!Model.Shader.PropertyDictionary.TryGetValue(texture, out var map) || map.MaterialProperty == null) return false;
            var root = new VisualElement { name = "decal-sheet-" + layer };
            root.AddToClassList("thry-decal-sheet");
            parent.Add(root);
            var row = TableRow(root);
            var thumb = new Image { name = "frame-picker", scaleMode = ScaleMode.ScaleToFit };
            thumb.AddToClassList("thry-sheet-thumb");
            row.Add(thumb);
            var controls = new VisualElement();
            controls.AddToClassList("thry-table-cell");
            row.Add(controls);
            var grid = TableRow(controls);
            var gridTitle = TableLabel(grid, CompactText("grid", "Grid"), "thry-sheet-label");
            void Entry(VisualElement r, ShaderProperty property)
            {
                var field = Field(property, true);
                field.AddToClassList("thry-table-cell");
                r.Add(field);
            }
            Entry(grid, p[0]);
            TableLabel(grid, "×", "thry-sheet-times");
            Entry(grid, p[1]);
            Label Line(string text, ShaderProperty property)
            {
                var r = TableRow(controls);
                var label = TableLabel(r, text, "thry-sheet-label");
                Entry(r, property);
                return label;
            }
            var frames = Line(CompactText("frames", "Frames"), p[2]);
            var count = frames.parent.Q<FloatField>();
            var auto = new Button { name = "sheet-auto", text = CompactText("auto", "Auto") };
            count.parent.Add(auto);
            // An automatic count stays zero in the material until the user enters an override.
            bool typing = false;
            auto.clicked += () =>
            {
                typing = true;
                auto.style.display = DisplayStyle.None;
                count.style.display = DisplayStyle.Flex;
                count.Focus();
                count.SelectAll();
            };
            count.RegisterCallback<FocusOutEvent>(_ => { typing = false; UpdateCount(); });
            void UpdateCount()
            {
                bool show = !typing && !p[2].MaterialProperty.hasMixedValue && p[2].MaterialProperty.GetNumber() == 0;
                auto.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                count.style.display = show ? DisplayStyle.None : DisplayStyle.Flex;
            }
            Line("FPS", p[3]);
            string first = CompactText("start", "Start"), frame = CompactText("frame", "Frame");
            var frameCaption = Line(first, p[4]);
            var status = TableRow(root, "thry-sheet-status");
            var totalLabel = TableLabel(status, "", "thry-sheet-total");
            var time = TableLabel(status, "", "thry-sheet-time");
            var details = new Button { name = "sheet-details" };
            root.Add(details);
            var extra = new VisualElement();
            root.Add(extra);
            extra.Add(BuildField(p[5], captionOverride: CompactText("area", "Area")));
            extra.Add(BuildField(p[6], captionOverride: CompactText("inset", "Inset")));
            string detailName = CompactText("sheet_details", "Used Area & Inset");
            bool Adjusted() => p[5].MaterialProperty.hasMixedValue || p[6].MaterialProperty.hasMixedValue ||
                (Vector2)p[5].MaterialProperty.vectorValue != Vector2.one || p[6].MaterialProperty.GetNumber() != 0;
            bool open = Adjusted();
            void Expand(bool visible)
            {
                open = visible;
                extra.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                details.text = (visible ? "▾  " : "▸  ") + detailName + (!visible && Adjusted() ? "  •" : "");
            }
            details.clicked += () => Expand(!open);
            extra.userData = (Action)(() => Expand(true));
            Expand(open);

            int columns = 0, rows = 0, length = 0, selected = -1;
            Vector2 area = Vector2.one;
            bool small = false;
            string info = CompactText("frame_count", "{0} of {1} frames");
            string manual = CompactText("manual", "Manual"), seconds = CompactText("loop_seconds", "{0} s loop");
            string hint = CompactText("auto_frames", "Click to enter a frame count. Enter 0 to use the full grid.");
            auto.tooltip = count.tooltip = hint;
            string shortInfo = CompactText("total_frames", "{0} frames");
            string pick = CompactText("pick_frame", "Click a cell to select the first frame.");
            int Capacity() => columns * rows;
            float lastFps = float.NaN;
            bool lastSmall = false, adjusted = open;
            void RefreshSheet()
            {
                UpdateCount();
                bool changed = Adjusted();
                if (changed != adjusted) { adjusted = changed; Expand(open); }
                var source = map.MaterialProperty;
                var image = source.hasMixedValue ? null : source.textureValue;
                bool same = true;
                for (int i = 0; i < 6; ++i) same &= !p[i].MaterialProperty.hasMixedValue;
                float Read(int index) => p[index].MaterialProperty.GetNumber();
                // Decal frames run left to right from the top, within Used Area.
                int Dimension(float n) => n >= 1 && n <= 4096 && n == Mathf.Floor(n) ? (int)n : 0;
                int x = same ? Dimension(Read(0)) : 0, y = same ? Dimension(Read(1)) : 0;
                int size = x * y;
                float raw = Read(2);
                int used = raw <= 0 ? size : raw <= size && raw == Mathf.Floor(raw) ? (int)raw : 0;
                float fps = Read(3);
                var region = (Vector2)p[5].MaterialProperty.vectorValue;
                bool valid = used > 0 && region.x > 0 && region.y > 0 && region.x <= 1 && region.y <= 1;
                int index = valid ? Mathf.FloorToInt(Mathf.Repeat(Mathf.Floor(Read(4)), used)) : -1;
                frameCaption.text = !p[3].MaterialProperty.hasMixedValue && fps == 0 ? frame : first;
                bool show = valid && image != null;
                thumb.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                gridTitle.style.display = !show || root.contentRect.width >= 250 ? DisplayStyle.Flex : DisplayStyle.None;
                if (x == columns && y == rows && used == length && selected == index &&
                    area == region && lastFps == fps && image == thumb.image && lastSmall == small) return;
                columns = x; rows = y; length = used; selected = index; area = region;
                lastSmall = small; lastFps = fps;
                thumb.image = image;
                thumb.tooltip = pick;
                thumb.MarkDirtyRepaint();
                totalLabel.text = !same ? "—" : used <= 0 ? string.Format(info, raw, size)
                    : small ? string.Format(shortInfo, used) : string.Format(info, used, size);
                time.text = !same || used == 0 ? "" : fps == 0 ? manual :
                    string.Format(seconds, (used / Mathf.Abs(fps)).ToString("0.##"));
            }
            root.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                small = evt.newRect.width < 190;
                root.EnableInClassList("thry-sheet-small", small);
                RefreshSheet();
            });
            TrackVisible(root, RefreshSheet);
            Rect Bounds()
            {
                var rect = thumb.contentRect;
                if (thumb.image == null) return default;
                float scale = Mathf.Min(rect.width / thumb.image.width, rect.height / thumb.image.height);
                var size = new Vector2(thumb.image.width, thumb.image.height) * scale;
                return new Rect(rect.center - size * .5f, Vector2.Scale(size, area));
            }
            thumb.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0 || selected < 0 || !Model.CanEdit(p[4])) return;
                var rect = Bounds();
                Vector2 hit = e.localPosition;
                if (!rect.Contains(hit)) return;
                int col = Mathf.FloorToInt((hit.x - rect.x) * columns / rect.width);
                int line = Mathf.FloorToInt((hit.y - rect.y) * rows / rect.height);
                int index = line * columns + col;
                if (index >= length) return;
                Model.Number(p[4], index);
                e.StopPropagation();
            });
            thumb.generateVisualContent += ctx =>
            {
                Rect rect = Bounds();
                if (selected < 0 || rect.width <= 0 || rect.height <= 0) return;
                var pen = ctx.painter2D;
                float w = rect.width / columns, h = rect.height / rows;
                void Box(int x, int y, int span, int height, bool active)
                {
                    float inset = active ? Mathf.Min(1, w * .25f, h * .25f) : 0;
                    float left = rect.x + x * w + inset, top = rect.y + y * h + inset;
                    float right = left + span * w - inset * 2, bottom = top + height * h - inset * 2;
                    pen.BeginPath();
                    pen.MoveTo(new Vector2(left, top)); pen.LineTo(new Vector2(right, top));
                    pen.LineTo(new Vector2(right, bottom)); pen.LineTo(new Vector2(left, bottom)); pen.ClosePath();
                    if (active) { pen.strokeColor = thumb.resolvedStyle.color; pen.lineWidth = 1.6f; pen.Stroke(); }
                    else
                    {
                        var shade = thumb.resolvedStyle.backgroundColor;
                        shade.a = .76f;
                        pen.fillColor = shade;
                        pen.Fill();
                    }
                }
                if (length < Capacity())
                {
                    int r = length / columns, c = length % columns;
                    Box(c, r, columns - c, 1, false);
                    if (r + 1 < rows) Box(0, r + 1, columns, rows - r - 1, false);
                }
                if (w >= 4 && h >= 4 && (columns > 1 || rows > 1))
                {
                    pen.BeginPath();
                    for (int i = 1; i < columns; i++)
                    {
                        pen.MoveTo(new Vector2(rect.x + i*w, rect.y)); pen.LineTo(new Vector2(rect.x + i*w, rect.yMax));
                    }
                    for (int i = 1; i < rows; i++)
                    {
                        pen.MoveTo(new Vector2(rect.x, rect.y + i*h)); pen.LineTo(new Vector2(rect.xMax, rect.y + i*h));
                    }
                    var stroke = thumb.resolvedStyle.color;
                    stroke.a = .35f;
                    pen.strokeColor = stroke; pen.lineWidth = .75f; pen.Stroke();
                }
                Box(selected % columns, selected / columns, 1, 1, true);
            };
            return true;
        }
    }
}
