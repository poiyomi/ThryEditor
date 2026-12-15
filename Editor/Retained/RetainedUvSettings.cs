using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    internal sealed partial class RetainedFields
    {
        private void PolarSettings(VisualElement parent, ShaderProperty[] p)
        {
            var panel = new VisualElement { name = "polar-settings" };
            parent.Add(panel);
            var selectors = TableRow(panel, "thry-polar-selectors");
            for (int i = 0; i < 2; i++)
            {
                var field = Field(p[i]);
                field.AddToClassList("thry-table-cell");
                selectors.Add(field);
            }
            panel.Add(BuildField(p[2], captionOverride: CompactText("center", "Center")));
            var row = TableRow(panel, "thry-polar-transform");
            var preview = new PolarChecker();
            row.Add(preview);
            var values = new VisualElement();
            values.AddToClassList("thry-polar-values");
            row.Add(values);
            values.Add(BuildField(p[3], captionOverride: CompactText("radial", "Radial")));
            values.Add(BuildField(p[4], captionOverride: CompactText("length", "Length")));
            values.Add(BuildField(p[5], captionOverride: CompactText("spiral", "Spiral")));
            panel.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                float width = panel.contentRect.width;
                panel.EnableInClassList("thry-polar-compact", width < 188);
                panel.EnableInClassList("thry-polar-stack", width < 158);
            });
            string help = CompactText("polar_grid", "Polar coordinates on a repeating grid. The dot marks the center.");
            string mixed = CompactText("polar_mixed", "The selected materials use different polar settings.");
            void Refresh()
            {
                if (!RetainedViewport.OnScreen(preview)) return;
                foreach (var property in p)
                    if (property.MaterialProperty.hasMixedValue)
                    {
                        preview.image = null;
                        preview.tooltip = mixed;
                        return;
                    }
                preview.tooltip = help;
                preview.Refresh(p[2].MaterialProperty.vectorValue, (int)p[1].MaterialProperty.GetNumber(),
                    p[3].MaterialProperty.GetNumber(), p[4].MaterialProperty.GetNumber(), p[5].MaterialProperty.GetNumber());
            }
            preview.RegisterCallback<GeometryChangedEvent>(_ => Refresh());
            TrackVisible(preview, Refresh);
        }

        private bool TryUvSettings(VisualElement parent, IReadOnlyList<ShaderPart> parts)
        {
            if (parts.Count != 5 || !(parts[4] is ShaderProperty shift) ||
                shift.MaterialProperty?.name != "_UVSettingsShiftBackfaceUV" || !CanRenderProperty(shift)) return false;
            var keys = new[] { "Tiling", "Offset", "Angle", "Pan", "Rotate" };
            var groups = new ShaderGroup[4];
            for (int i = 0; i < groups.Length; i++)
            {
                if (!(parts[i] is ShaderGroup group) || group.MaterialProperty?.name != "s_start_uvSettingsUV" + i ||
                    group.Children.Count != keys.Length) return false;
                for (int j = 0; j < keys.Length; j++)
                    if (!(group.Children[j] is ShaderProperty p) || p.MaterialProperty?.name != "_UVSettings" + keys[j] + i ||
                        !CanRenderProperty(p)) return false;
                groups[i] = group;
            }

            var tabs = TableRow(parent, "thry-enum-buttons");
            tabs.name = "uv-settings-buttons";
            tabs.RegisterCallback<GeometryChangedEvent>(e => tabs.EnableInClassList("thry-uv-small", e.newRect.width < 190));
            var buttons = new Button[4];
            var panels = new VisualElement[4];
            // The selected channel belongs to this inspector. Preserve the material's foldout flags.
            void Select(int index)
            {
                for (int i = 0; i < groups.Length; i++)
                {
                    buttons[i].EnableInClassList("thry-selected", i == index);
                    panels[i].style.display = i == index ? DisplayStyle.Flex : DisplayStyle.None;
                }
            }

            double start = EditorApplication.timeSinceStartup;
            for (int i = 0; i < groups.Length; i++)
            {
                int index = i;
                var group = groups[i];
                var tab = buttons[i] = new Button(() => {
                    Select(index);
                    Synchronize(panels[index].Contains);
                }) { name = "uv-set-" + i, text = group.UnmarkedLabel };
                tabs.Add(tab);
                RetainedMenu.RegisterContext(tab, _ => ShowCompactRowMenu(group, tab));
                var preview = new UvChecker(start);
                tab.Add(preview);
                var dot = new VisualElement { name = "changed-section-indicator", pickingMode = PickingMode.Ignore };
                dot.AddToClassList("thry-section-changed-dot");
                tab.Add(dot);
                var properties = group.Children.Cast<ShaderProperty>().ToArray();
                // First layout and foldout changes can happen between inspector refreshes.
                preview.RegisterCallback<GeometryChangedEvent>(_ => preview.Refresh(properties));
                var changes = RetainedMaterialBody.ChangeScope(Model.Shader, group, properties, Array.Empty<string>());
                string help = CompactText("uv_preview", "Checker preview of the UV settings. Mesh UV islands are not shown.");
                string mixed = CompactText("uv_mixed", "The selected materials use different UV settings.");
                TrackVisible(tab, () =>
                {
                    bool differs = preview.Refresh(properties);
                    tab.tooltip = differs ? mixed : help;
                    tab.EnableInClassList("thry-enum-mixed", differs);
                    if (!Config.Instance.showStarNextToNonDefaultProperties) dot.style.display = DisplayStyle.None;
                    else if (!Model.DeferSummaryRefresh)
                        dot.style.display = RetainedPropertyDefaults.HasChangedSection(Model.Shader, changes) ? DisplayStyle.Flex : DisplayStyle.None;
                });

                var panel = panels[i] = new VisualElement { userData = (Action)(() => Select(index)) };
                parent.Add(panel);
                var section = new VisualElement { name = "section-" + group.PropertyIdentifier, userData = group };
                section.AddToClassList("thry-section");
                section.AddToClassList("thry-uv-fields");
                panel.Add(section);
                section.Add(Field(properties[0]));
                section.Add(Field(properties[1]));
                section.Add(BuildField(properties[2], captionOverride: RetainedText.PropertyCaption(properties[2]) + " °"));
                section.Add(BuildField(properties[3], captionOverride: RetainedText.PropertyCaption(properties[3]) + " /s"));
                var spin = BuildField(properties[4], captionOverride: CompactText("uv_spin", "Spin"));
                var input = spin.Q(className: "thry-property-value");
                input.AddToClassList("thry-uv-spin");
                input.Add(new Label("°/s") { pickingMode = PickingMode.Ignore });
                section.Add(spin);
            }
            Select(Math.Max(0, Array.FindIndex(groups, group => group.RetainedExpanded)));
            var backface = Field(shift);
            backface.AddToClassList("thry-uv-backface");
            parent.Add(backface);
            return true;
        }
    }

    internal sealed class PolarChecker : Image
    {
        const int Size = 128;
        Color _accent, _background, _foreground;
        Color32[] _pixels;
        Texture2D _texture;
        Vector2 _center;
        Vector4 _settings;
        internal PolarChecker()
        {
            name = "polar-checker";
            AddToClassList("thry-polar-checker");
            RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                image = null;
                if (_texture != null) UnityEngine.Object.DestroyImmediate(_texture);
                _texture = null;
                _pixels = null;
            });
        }

        internal void Refresh(Vector2 center, int mode, float radial, float length, float spiral)
        {
            var settings = new Vector4(mode, radial, length, spiral);
            var style = resolvedStyle;
            if (_texture != null && image == _texture && _center.Equals(center) && _settings.Equals(settings) &&
                _accent == style.color && _background == style.backgroundColor && _foreground == parent.resolvedStyle.color) return;
            if (_texture == null)
            {
                _pixels = new Color32[Size * Size];
                _texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false)
                {
                    name = "Polar UV checker", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp
                };
            }
            if (image != _texture) image = _texture;
            _settings = settings;
            _center = center;
            _accent = style.color;
            _background = style.backgroundColor;
            _foreground = parent.resolvedStyle.color;
            var dark = Color.Lerp(_background, _accent, .08f);
            var light = Color.Lerp(_background, _accent, .28f);
            var grid = Color.Lerp(_foreground, _accent, .55f);
            for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                var uv = new Vector2((x + .5f) / Size, (y + .5f) / Size) - center;
                var polar = Transform(uv, mode, radial, length, spiral);
                float u = polar.x * 4, v = polar.y * 4;
                float edge = Mathf.Min(Mathf.Abs(u - Mathf.Round(u)), Mathf.Abs(v - Mathf.Round(v)));
                var color = ((Mathf.FloorToInt(u) + Mathf.FloorToInt(v)) & 1) == 0 ? light : dark;
                color = Color.Lerp(color, grid, 1.35f - edge * 18);
                if (Mathf.Abs(polar.y - Mathf.Round(polar.y)) < .009f) color = _accent;
                if (uv.sqrMagnitude < .001f) color = _foreground;
                _pixels[y * Size + x] = color;
            }
            _texture.SetPixels32(_pixels);
            _texture.Apply(false);
            MarkDirtyRepaint();
        }

        // calculatePolarCoordinate in VRLTC_PoiUVModifiers uses atan2(x, y), with zero at the top.
        internal static Vector2 Transform(Vector2 delta, int mode, float radial, float length, float spiral)
        {
            float dist = delta.magnitude;
            float radius = mode == 0 ? dist * 2 * radial : mode == 1 ? Mathf.Log(dist + .001f) * radial + 1 :
                Mathf.Max(Mathf.Abs(delta.x), Mathf.Abs(delta.y)) * 2 * radial;
            float phi = Mathf.Atan2(delta.x, delta.y) / (2 * Mathf.PI);
            return new Vector2(radius, (phi - Mathf.Floor(phi)) * length + dist * spiral);
        }
    }

    // Sample the checker in UV space, so mirrored, collapsed and repeated tiles
    // all work without inverting the transform or building geometry per tile.
    internal sealed class UvChecker : Image
    {
        const int Size = 64;
        readonly Color32[] _pixels = new Color32[Size * Size];
        readonly double _start;
        readonly IVisualElementScheduledItem _tick;
        Texture2D _texture;
        Vector2 _tiling, _offset, _pan;
        float _angle, _rotate;
        static readonly CustomStyleProperty<Color> Accent = new CustomStyleProperty<Color>("--thry-accent-color");
        Color32 _accent = new Color32(122, 173, 214, 255);
        bool _colorChanged;

        internal UvChecker(double start)
        {
            _start = start;
            pickingMode = PickingMode.Ignore;
            AddToClassList("thry-uv-checker");
            _tick = schedule.Execute(Animate).Every(50);
            _tick.Pause();
            RegisterCallback<CustomStyleResolvedEvent>(_ => RefreshColor());
            RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                _tick.Pause();
                image = null;
                if (_texture != null) UnityEngine.Object.DestroyImmediate(_texture);
                _texture = null;
            });
        }

        void RefreshColor()
        {
            if (!customStyle.TryGetValue(Accent, out Color color)) return;
            Color32 next = color;
            if (_accent.Equals(next)) return;
            _accent = next;
            _colorChanged = true;
            if (_texture != null && InView()) Draw();
        }

        bool InView() => RetainedViewport.OnScreen(this);

        internal bool Refresh(ShaderProperty[] p)
        {
            bool mixed = false;
            foreach (var field in p) mixed |= field.MaterialProperty.hasMixedValue;
            style.visibility = mixed ? Visibility.Hidden : Visibility.Visible;
            if (mixed || !InView())
            {
                if (_tick.isActive) _tick.Pause();
                return mixed;
            }
            Vector2 tiling = p[0].MaterialProperty.vectorValue, offset = p[1].MaterialProperty.vectorValue;
            float angle = p[2].MaterialProperty.floatValue, rotate = p[4].MaterialProperty.floatValue;
            Vector2 pan = p[3].MaterialProperty.vectorValue;
            bool moving = rotate != 0 || pan.x != 0 || pan.y != 0;
            bool starting = moving && !_tick.isActive;
            if (starting) _tick.Resume();
            else if (!moving && _tick.isActive) _tick.Pause();
            if (!starting && !_colorChanged && _texture != null && _tiling.Equals(tiling) && _offset.Equals(offset) && _angle == angle &&
                _pan.Equals(pan) && _rotate == rotate) return false;

            _tiling = tiling;
            _offset = offset;
            _angle = angle;
            _pan = pan;
            _rotate = rotate;
            if (_texture == null)
            {
                RefreshColor();
                _texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false)
                {
                    name = "UV checker preview", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp
                };
                image = _texture;
            }
            Draw();
            return false;
        }

        void Animate()
        {
            // Scrolling can hide a checker without changing its layout. Stop here
            // and let the next visible inspector binding restart the schedule.
            if (_texture == null || !InView()) { _tick.Pause(); return; }
            Draw();
        }

        void Draw()
        {
            _colorChanged = false;
            Sample(_pixels, _tiling, _offset, _angle, _pan, _rotate, (float)(EditorApplication.timeSinceStartup - _start), _accent);
            _texture.SetPixels32(_pixels);
            _texture.Apply(false);
            MarkDirtyRepaint();
        }

        internal static void Sample(Color32[] pixels, Vector2 tiling, Vector2 offset, float angle, Vector2 pan,
            float rotate, float seconds, Color32 accent)
        {
            // Match applyUVSettings in VRLTC_PoiUVModifiers, using a local preview clock.
            float radians = angle * Mathf.Deg2Rad + rotate * Mathf.Deg2Rad * seconds;
            float c = Mathf.Cos(radians), s = Mathf.Sin(radians);
            Vector2 movement = pan * seconds;
            var dark = new Color32(41, 41, 41, 255);
            var light = new Color32(188, 188, 188, 255);
            for (int y = 0; y < Size; y++)
            {
                float v = (y + .5f) / Size * tiling.y + offset.y - .5f;
                for (int x = 0; x < Size; x++)
                {
                    float u = (x + .5f) / Size * tiling.x + offset.x - .5f;
                    float tx = u * c - v * s + .5f + movement.x;
                    float ty = u * s + v * c + .5f + movement.y;
                    bool left = tx - Mathf.Floor(tx) < .5f;
                    bool bottom = ty - Mathf.Floor(ty) < .5f;
                    pixels[y * Size + x] = left == bottom ? dark : left ? accent : light;
                }
            }
        }
    }
}
