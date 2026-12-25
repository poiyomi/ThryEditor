using System;
using System.Collections.Generic;
using System.Linq;
using Thry.ThryEditor.Helpers;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    internal sealed partial class RetainedFields
    {
        // Reuse the shader's fields, including the two conditional saturation
        // declarations. Unknown layouts fall back to the regular section tree.
        private bool TryGlobalThemes(VisualElement parent, IReadOnlyList<ShaderPart> parts)
        {
            if (parts.Count != 4) return false;
            string[] keys = { "Color", "HueShiftColorSpace", "HueSpeed", "Hue", "SaturationMethod",
                "Saturation", "Value", "Saturation", "Brightness" };
            var groups = new ShaderGroup[4];
            for (int i = 0; i < groups.Length; i++)
            {
                if (!(parts[i] is ShaderGroup group) || group.MaterialProperty?.name != "m_start_GlobalThemeColor" + i ||
                    group.Children.Count != keys.Length) return false;
                for (int j = 0; j < keys.Length; j++)
                    if (!(group.Children[j] is ShaderProperty p) || !CanRenderProperty(p) ||
                        p.MaterialProperty.name != "_GlobalTheme" + keys[j] + i) return false;
                groups[i] = group;
            }

            var table = new VisualElement { name = "global-theme-rows" };
            parent.Add(table);
            table.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                table.EnableInClassList("thry-theme-narrow", evt.newRect.width < 238);
                table.EnableInClassList("thry-theme-tiny", evt.newRect.width < 188);
            });
            var head = TableRow(table, "thry-table-head");
            TableLabel(head, RetainedText.Get(Model.Shader, "theme", "Theme"), "thry-theme-number");
            TableLabel(head, CompactText("color", "Color"), "thry-theme-color");
            TableLabel(head, CompactText("hue_shift", "Hue Shift"));
            TableLabel(head, CompactText("uses", "Uses"), "thry-theme-count");

            var links = new ThemeUseList[4];
            for (int i = 0; i < groups.Length; i++)
            {
                int index = i;
                void Toggle()
                {
                    Model.SetExpanded(groups[index], !groups[index].RetainedExpanded);
                    links[index].RefreshRow();
                }
                links[i] = BuildThemeRow(table, groups[i], index, Toggle);
            }
            void RefreshRows()
            {
                for (int i = 0; i < groups.Length; i++) links[i].RefreshRow();
            }
            Track(table, RefreshRows);
            BindThemeUses(table, links);
            return true;
        }

        private ThemeUseList BuildThemeRow(VisualElement table, ShaderGroup group, int index, Action toggle)
        {
            var p = group.Children.Cast<ShaderProperty>().ToArray();
            var section = new VisualElement { userData = group, name = "theme-row-" + index };
            section.AddToClassList("thry-section");
            table.Add(section);
            var row = TableRow(section, "thry-theme-row");
            var header = new Button(toggle) { name = "theme-toggle-" + index, tooltip = group.UnmarkedLabel };
            header.AddToClassList("thry-section-header");
            header.AddToClassList("thry-theme-number");
            var caret = new Image { pickingMode = PickingMode.Ignore, scaleMode = ScaleMode.ScaleToFit };
            caret.AddToClassList("thry-header-icon");
            header.Add(caret);
            header.Add(new Label(index.ToString()) { pickingMode = PickingMode.Ignore });
            row.Add(header);
            RetainedMenu.RegisterContext(header, _ => ShowCompactRowMenu(group, header));

            var swatch = Field(p[0], true);
            swatch.AddToClassList("thry-theme-color");
            row.Add(swatch);
            var hue = Field(p[3], true);
            hue.AddToClassList("thry-table-cell");
            row.Add(hue);
            BindHueTrack(hue.Q<Slider>(), p[0], p[1]);
            var count = new Button { name = "theme-uses-" + index };
            count.AddToClassList("thry-theme-count");
            row.Add(count);

            var details = new VisualElement { name = "theme-details-" + index };
            details.AddToClassList("thry-section-content");
            details.AddToClassList("thry-shade-details");
            section.Add(details);
            var linked = TableRow(details, "thry-theme-links");
            TableLabel(linked, CompactText("linked", "Linked"), "thry-theme-linked");
            var destinations = new VisualElement();
            destinations.AddToClassList("thry-theme-targets");
            linked.Add(destinations);
            var space = BuildField(p[1]);
            details.Add(space);
            var spaceLabel = space.Q<Label>(className: "thry-property-label");
            string shortSpace = CompactText("space", "Space");
            space.RegisterCallback<GeometryChangedEvent>(evt =>
                spaceLabel.text = evt.newRect.width < 230 ? shortSpace : RetainedText.PropertyCaption(p[1]));
            details.Add(BuildField(p[2], captionOverride: RetainedText.Get(Model.Shader, "range_speed", "Speed")));
            var style = BuildField(p[4], captionOverride: CompactText("style", "Style"));
            style.AddToClassList("thry-theme-style");
            var selector = style.Q<DropdownField>();
            if (selector != null && selector.choices.Count == 2)
            {
                string first = selector.choices[0], second = selector.choices[1];
                string legacy = CompactText("sat_value", "Saturation + Value"), current = CompactText("sat_brightness", "Saturation + Brightness");
                selector.formatSelectedValueCallback = value => value == first ? legacy : value == second ? current : value;
            }
            details.Add(style);
            // The legacy mode exposes value instead of brightness, with a
            // different saturation range. Keep each drawer and its condition.
            details.Add(BuildField(p[5], captionOverride: CompactText("saturation", "Saturation")));
            details.Add(BuildField(p[6], captionOverride: CompactText("value", "Value")));
            details.Add(Field(p[7]));
            details.Add(Field(p[8]));
            var down = Resources.Load<Texture2D>("ThryToolbar/header-caret-down");
            var right = Resources.Load<Texture2D>("ThryToolbar/header-caret-right");
            void RefreshRow()
            {
                bool open = group.RetainedExpanded;
                section.style.display = group.RetainedVisible ? DisplayStyle.Flex : DisplayStyle.None;
                section.SetEnabled(group.RetainedChildrenEnabled && (group.Options.condition_enable == null || group.Options.condition_enable.Test()));
                details.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
                header.EnableInClassList("thry-theme-open", open);
                caret.image = open ? down : right;
            }
            return new ThemeUseList { Count = count, Destinations = destinations, RefreshRow = RefreshRow };
        }

        private sealed class ThemeUseList
        {
            internal Button Count;
            internal VisualElement Destinations;
            internal Action RefreshRow;
            internal readonly List<ShaderPart> Targets = new List<ShaderPart>();
        }

        // Read the reference on the color rather than inferring its owner from
        // its name. Rim and Anisotropics use different naming conventions.
        private void BindThemeUses(VisualElement table, ThemeUseList[] rows)
        {
            var properties = Model.Shader.ShaderParts.OfType<ShaderProperty>().ToList();
            var owners = new Dictionary<string, ShaderPart>();
            foreach (var property in properties)
            {
                var reference = property.Options.reference_property;
                if (!string.IsNullOrEmpty(reference) && !owners.ContainsKey(reference)) owners.Add(reference, property);
            }
            var indices = properties.Where(p => p.MaterialProperty != null &&
                (p.MaterialProperty.name.EndsWith("ThemeIndex", StringComparison.Ordinal) ||
                 p.MaterialProperty.name == "_Aniso0TintIndex" || p.MaterialProperty.name == "_Aniso1TintIndex"))
                .GroupBy(p => p.MaterialProperty.name).Select(g => g.First()).ToArray();
            var targets = indices.Select(p => owners.TryGetValue(p.MaterialProperty.name, out var owner) ? owner : p).ToArray();
            var masks = new int[indices.Length];
            bool initial = true;
            foreach (var row in rows)
            {
                row.Count.clicked += () =>
                {
                    var items = row.Targets.Select(target => new RetainedMenu.Item {
                        Text = ThemeDestination(target, true), Action = () => _view.Navigate(target)
                    });
                    RetainedMenu.Open(row.Count.worldBound, row.Count, items);
                };
            }

            // A shared assignment counts once. For a mixed selection, include
            // each property on every theme it references across the materials.
            int Bit(float number) => number >= 1 && number <= 4 ? 1 << ((int)number - 1) : 0;
            TrackVisible(table, () =>
            {
                int changed = initial ? 15 : 0;
                initial = false;
                for (int i = 0; i < indices.Length; i++)
                {
                    var mp = indices[i].MaterialProperty;
                    int mask = Bit(mp.GetNumber());
                    if (mp.hasMixedValue)
                    {
                        mask = 0;
                        foreach (var material in Model.Owners(indices[i])) mask |= Bit(material.GetNumber(mp));
                    }
                    changed |= mask ^ masks[i];
                    masks[i] = mask;
                }
                for (int i = 0; i < rows.Length; i++)
                {
                    if ((changed & (1 << i)) == 0) continue;
                    var row = rows[i];
                    row.Targets.Clear();
                    for (int j = 0; j < masks.Length; j++) if ((masks[j] & (1 << i)) != 0) row.Targets.Add(targets[j]);
                    row.Count.text = row.Targets.Count.ToString();
                    row.Count.SetEnabled(row.Targets.Count != 0);
                    row.Count.tooltip = string.Join("\n", row.Targets.Select(target => ThemeDestination(target, true)));
                    row.Destinations.parent.style.display = row.Targets.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                    row.Destinations.Clear();
                    foreach (var target in row.Targets)
                    {
                        var link = new Button(() => _view.Navigate(target)) {
                            text = ThemeDestination(target, false), tooltip = ThemeDestination(target, true)
                        };
                        link.AddToClassList("thry-theme-link");
                        row.Destinations.Add(link);
                    }
                }
            });
        }

        private string ThemeDestination(ShaderPart target, bool full)
        {
            string id = target.MaterialProperty.name;
            string label = RetainedText.PropertyCaption(target);
            if (string.IsNullOrWhiteSpace(label)) label = id.TrimStart('_');
            if (full)
            {
                var path = new Stack<string>();
                path.Push(label);
                for (var part = target.Parent; part?.MaterialProperty != null; part = part.Parent)
                    if (!string.IsNullOrEmpty(part.UnmarkedLabel)) path.Push(part.UnmarkedLabel);
                return string.Join(" › ", path);
            }
            switch (id)
            {
                case "_Color": return CompactText("base", "Base");
                case "_EmissionColor": return RetainedText.Get(Model.Shader, "range_emission", "Emission");
                case "_DissolveEdgeColor": case "_DissolveEdgeColor2": case "_DissolveEdgeColor3":
                    return CompactText("edge", "Edge") + " " + (id == "_DissolveEdgeColor" ? "1" : id.Substring(id.Length - 1));
                default: return label;
            }
        }

        private void BindHueTrack(Slider slider, ShaderProperty swatch, ShaderProperty space)
        {
            var track = slider?.Q(className: "unity-base-slider__tracker");
            if (track == null) return;
            // The ramp clips itself so the default tick can extend past the track.
            var ramp = new VisualElement { pickingMode = PickingMode.Ignore };
            ramp.AddToClassList("thry-theme-ramp");
            track.Insert(0, ramp);
            var format = RetainedColorPicker.Format(swatch.MaterialProperty);
            var source = new Color();
            int mode = -1;
            Func<float, Color> sample = null;
            TrackVisible(slider, () =>
            {
                var color = swatch.MaterialProperty;
                var choice = space.MaterialProperty;
                int next = color.hasMixedValue || choice.hasMixedValue ? -1 : (int)choice.GetNumber();
                if (next == mode && source.Equals(color.colorValue)) return;
                source = color.colorValue;
                mode = next;
                sample = mode < 0 ? null : HueSamples(ThryColorMath.Preview(source, format).linear, mode);
                ramp.MarkDirtyRepaint();
            });
            ramp.generateVisualContent += ctx =>
            {
                if (sample != null) ColorPickerDrawing.Gradient(ctx, ramp.contentRect, sample, 0, 1, 64);
            };
        }

        // Sweep one turn from the row's base color in the selected color space.
        private static Func<float, Color> HueSamples(Color rgb, int space)
        {
            if (space == 2) return EvenLabGradient.HueSamples(rgb);
            if (space == 1)
            {
                Color.RGBToHSV(rgb, out float hue, out float saturation, out float value);
                return t => Color.HSVToRGB(Mathf.Repeat(hue + t, 1), saturation, value).gamma;
            }
            float l = Mathf.Pow(.41222147f * rgb.r + .53633254f * rgb.g + .05144599f * rgb.b, 1f / 3f);
            float m = Mathf.Pow(.21190350f * rgb.r + .68069955f * rgb.g + .10739696f * rgb.b, 1f / 3f);
            float s = Mathf.Pow(.08830246f * rgb.r + .28171884f * rgb.g + .62997870f * rgb.b, 1f / 3f);
            float lightness = .21045426f * l + .79361779f * m - .00407205f * s;
            float a = 1.97799850f * l - 2.42859221f * m + .45059371f * s;
            float b = .02590404f * l + .78277177f * m - .80867577f * s;
            float Cube(float v) => v * v * v;
            return t =>
            {
                float angle = t * (2 * Mathf.PI), cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
                float u = cos * a - sin * b, v = sin * a + cos * b;
                float x = Cube(lightness + .39633778f * u + .21580376f * v);
                float y = Cube(lightness - .10556135f * u - .06385417f * v);
                float z = Cube(lightness - .08948418f * u - 1.29148555f * v);
                return ThryColorMath.EncodeGamma(new Color(
                    4.07674166f * x - 3.30771159f * y + .23096993f * z,
                    -1.26843800f * x + 2.60975740f * y - .34131940f * z,
                    -.00419609f * x - .70341861f * y + 1.70761470f * z));
            };
        }
    }
}
