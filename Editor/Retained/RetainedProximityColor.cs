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
        private bool TryProximityColor(VisualElement parent, IReadOnlyList<ShaderPart> parts)
        {
            const string prefix = "_FXProximityColor";
            if (parts.Count != 6 || !(parts[4] is ShaderGroup transition) || !(parts[5] is ShaderGroup outputs) ||
                transition.MaterialProperty?.name != "s_start_FXProximityColorTransition" ||
                outputs.MaterialProperty?.name != "s_start_FXProximityColorOverride") return false;
            bool Match(IEnumerable<ShaderPart> items, params string[] suffixes) =>
                items.Select(p => p.MaterialProperty?.name).SequenceEqual(suffixes.Select(s => prefix + s)) &&
                items.All(q => q is ShaderProperty p && CanRenderProperty(p));
            if (!Match(parts.Take(4), "MinColor", "MaxColor", "BackFace", "BackFaceReminder") ||
                !Match(transition.Children, "Type", "MinDistance", "MaxDistance", "Curve", "Solid", "EdgeColor", "EdgeWidth") ||
                !Match(outputs.Children, "OverrideColor", "OverrideAlpha", "OverrideEmission")) return false;

            var table = new VisualElement { name = "proximity-colors" };
            parent.Add(table);
            var t = transition.Children.Cast<ShaderProperty>().ToArray();
            var colors = parts.Take(2).Cast<ShaderProperty>().ToArray();
            var names = new[] { CompactText("near", "Near"), CompactText("far", "Far") };
            string meters = CompactText("meters", "Meters");
            // Preserve group anchors, section menus and the original theme pickers.
            VisualElement Group(ShaderGroup group)
            {
                var section = new VisualElement { userData = group };
                section.AddToClassList("thry-section");
                table.Add(section);
                return section;
            }
            var panel = Group(transition);
            var heading = TableRow(panel, "thry-table-head");
            heading.AddToClassList("thry-section-header");
            RetainedMenu.RegisterContext(heading, _ => ShowCompactRowMenu(transition, heading));
            TableLabel(heading, CompactText("point", "Point"), "thry-prox-point");
            var units = TableLabel(heading, meters, "thry-prox-meters");
            TableLabel(heading, CompactText("color", "Color"));
            var rows = new VisualElement[2];
            var numbers = new VisualElement[2];
            for (int i = 0; i < 2; i++)
            {
                var row = rows[i] = TableRow(panel);
                var endpoint = TableLabel(row, names[i], "thry-prox-point");
                numbers[i] = Field(t[i + 1], true);
                numbers[i].AddToClassList("thry-prox-meters");
                row.Add(numbers[i]);
                var color = Field(colors[i]);
                color.AddToClassList("thry-prox-color");
                row.Add(color);
                ChangedPropertyIndicator(row, endpoint, colors[i], new[] {
                    new KeyValuePair<ShaderProperty, string>(t[i + 1], t[i + 1].UnmarkedLabel)
                });
            }
            var pair = TableRow(panel);
            TableLabel(pair, meters, "thry-prox-units");
            pair.style.display = DisplayStyle.None;
            bool stacked = false;
            table.RegisterCallback<GeometryChangedEvent>(e =>
            {
                bool small = e.newRect.width < 210;
                if (stacked == small) return;
                stacked = small;
                units.style.display = small ? DisplayStyle.None : DisplayStyle.Flex;
                pair.style.display = small ? DisplayStyle.Flex : DisplayStyle.None;
                for (int i = 0; i < 2; i++)
                {
                    if (small) pair.Add(numbers[i]);
                    else rows[i].Insert(1, numbers[i]);
                }
            });
            ProximityRamp(panel, colors, t);
            panel.Add(BuildField(t[0], captionOverride: CompactText("measure", "Measure")));
            var solid = t[4];
            panel.Add(BuildField(solid, captionOverride: CompactText("transition", "Transition"), customInput: input =>
            {
                input.style.flexDirection = FlexDirection.Row;
                var fade = ChoiceButton(input, CompactText("fade", "Fade"), () => Set(false));
                var step = ChoiceButton(input, CompactText("solid", "Solid"), () => Set(true));
                fade.name = "proximity-fade";
                step.name = "proximity-solid";
                void Set(bool value)
                {
                    if (Model.CanEdit(solid)) Model.Number(solid, value ? 1 : 0);
                }
                TrackVisible(input, () =>
                {
                    bool mixed = solid.MaterialProperty.hasMixedValue;
                    bool hard = solid.MaterialProperty.GetNumber() >= .5f;
                    fade.EnableInClassList("thry-selected", !mixed && !hard);
                    step.EnableInClassList("thry-selected", !mixed && hard);
                    fade.EnableInClassList("thry-enum-mixed", mixed);
                    step.EnableInClassList("thry-enum-mixed", mixed);
                });
            }));
            panel.Add(Field(t[3], true));
            panel.Add(BuildField(t[5], captionOverride: CompactText("edge", "Edge")));
            panel.Add(BuildField(t[6], captionOverride: CompactText("width", "Width")));
            var line = TableRow(Group(outputs));
            line.AddToClassList("thry-section-header");
            var affects = TableLabel(line, CompactText("affects", "Affects"), "thry-prox-affects");
            RetainedMenu.RegisterContext(affects, _ => ShowCompactRowMenu(outputs, affects));
            var captions = new[] { CompactText("color", "Color"), CompactText("alpha", "Alpha"),
                RetainedText.Get(Model.Shader, "range_emission", "Emission") };
            for (int i = 0; i < 3; i++)
            {
                var p = (ShaderProperty)outputs.Children[i];
                string text = captions[i];
                var field = BuildField(p, inline: true, customInput: slot =>
                {
                    slot.style.flexDirection = FlexDirection.Row;
                    var b = ChoiceButton(slot, text, () =>
                    {
                        if (Model.CanEdit(p)) Model.Number(p, p.MaterialProperty.hasMixedValue || p.MaterialProperty.GetNumber() < .5f ? 1 : 0);
                    });
                    b.name = "value-" + p.MaterialProperty.name;
                    TrackVisible(b, () =>
                    {
                        b.EnableInClassList("thry-selected", !p.MaterialProperty.hasMixedValue && p.MaterialProperty.GetNumber() >= .5f);
                        b.EnableInClassList("thry-enum-mixed", p.MaterialProperty.hasMixedValue);
                    });
                });
                field.AddToClassList("thry-table-cell");
                if (i == 2) field.style.flexGrow = 1.45f;
                line.Add(field);
            }
            table.RegisterCallback<GeometryChangedEvent>(e => affects.style.display =
                e.newRect.width < 208 ? DisplayStyle.None : DisplayStyle.Flex);
            var back = BuildField((ShaderProperty)parts[2], captionOverride: CompactText("back_color", "Force backface color"));
            back.AddToClassList("thry-prox-backface");
            table.Add(back);
            table.Add(Field((ShaderProperty)parts[3]));
            return true;
        }

        private void ProximityRamp(VisualElement panel, ShaderProperty[] colors, ShaderProperty[] t)
        {
            var ramp = new VisualElement { name = "proximity-ramp", pickingMode = PickingMode.Ignore };
            panel.Add(ramp);
            var themes = new ShaderProperty[4];
            for (int i = 0; i < themes.Length; ++i)
                Model.Shader.PropertyDictionary.TryGetValue("_GlobalThemeColor" + i, out themes[i]);
            var indices = new ShaderProperty[2];
            for (int i = 0; i < 2; i++)
                if (!string.IsNullOrEmpty(colors[i].Options.reference_property))
                    Model.Shader.PropertyDictionary.TryGetValue(colors[i].Options.reference_property, out indices[i]);
            var ends = new Color[2];
            Vector4 curve = default;
            bool hard = false;
            Color edge = Color.white;
            float halfWidth = 0;
            bool Refresh()
            {
                bool solid = t[4].MaterialProperty.GetNumber() >= .5f;
                if (t[3].MaterialProperty.hasMixedValue || t[4].MaterialProperty.hasMixedValue ||
                    (solid && (t[5].MaterialProperty.hasMixedValue || t[6].MaterialProperty.hasMixedValue))) return false;
                var next = t[3].MaterialProperty.vectorValue;
                var tint = solid ? t[5].MaterialProperty.colorValue : Color.white;
                float half = solid ? Mathf.Clamp01(t[6].MaterialProperty.GetNumber() * .5f) : 0;
                bool dirty = hard != solid || next != curve || tint != edge || half != halfWidth;
                for (int i = 0; i < 2; ++i)
                {
                    var index = indices[i]?.MaterialProperty;
                    int id = index == null ? 0 : (int)index.GetNumber();
                    // AudioLink and ColorChord have no reliable editor sample.
                    if (index?.hasMixedValue == true || id < 0 || id > themes.Length) return false;
                    var source = id == 0 ? colors[i] : themes[id - 1];
                    var mp = source?.MaterialProperty;
                    if (mp == null || mp.hasMixedValue) return false;
                    var rgb = ThryColorMath.Preview(mp.colorValue, RetainedColorPicker.Format(mp)).linear;
                    dirty |= ends[i] != rgb;
                    ends[i] = rgb;
                }
                hard = solid;
                curve = next;
                edge = tint;
                halfWidth = half;
                if (dirty) ramp.MarkDirtyRepaint();
                return true;
            }
            TrackVisible(ramp, () => ramp.style.display = Refresh() ? DisplayStyle.Flex : DisplayStyle.None, panel);
            Color Sample(float x)
            {
                // poiSampleCurve4 runs before both the hard cutoff and edge tint.
                float u = 1 - x;
                float f = Mathf.Clamp01(curve.x*u*u*u + 3*curve.y*u*u*x + 3*curve.z*u*x*x + curve.w*x*x*x);
                Color c = hard ? ends[f < .5f ? 0 : 1] : Color.Lerp(ends[0], ends[1], f);
                if (hard && Mathf.Abs(f - .5f) < halfWidth) c *= edge;
                c.a = 1;
                return c.gamma;
            }
            ramp.generateVisualContent += ctx =>
            {
                if (ramp.contentRect.width > 1)
                    ColorPickerDrawing.Gradient(ctx, ramp.contentRect, Sample, 0, 1, Mathf.Clamp(Mathf.CeilToInt(ramp.contentRect.width), 32, 256));
            };
        }
    }
}
