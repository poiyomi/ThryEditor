using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    internal sealed partial class RetainedFields
    {
        internal string CompactSectionTitle(ShaderGroup group) => group.MaterialProperty?.name switch
        {
            "m_start_audioLink" => CompactText("global_controls", "Global Controls"),
            "m_start_GlobalMaskModifiersBackface" => CompactText("backface_mask", "Backface Mask"),
            "m_start_GlobalMaskModifiersDistance" => CompactText("distance_mask", "Distance Mask"),
            "m_start_GlobalMaskModifiersMirror" => CompactText("mirror_mask", "Mirror Mask"),
            "m_start_GlobalMaskModifiersCamera" => CompactText("camera_mask", "Camera Mask"),
            "m_start_GlobalMaskModifiersViewAngle" => CompactText("view_angle", "View Angle"),
            _ => null
        };

        // Only take over complete, known sections. Older shaders, partial selections
        // and modules with extra properties must keep their original fields.
        internal bool TryCompactSection(VisualElement parent, ShaderGroup group, Action<VisualElement, ShaderPart> add)
        {
            string id = group.MaterialProperty?.name;
            const string distance = "m_start_GlobalMaskDistanceM_";
            const string angle = "m_start_GlobalMaskViewAngleM_";
            var parts = group.Children;
            bool Matches(IEnumerable<string> ids) => parts.Select(p => p.MaterialProperty?.name).SequenceEqual(ids)
                && parts.All(p => p is ShaderProperty property && CanRenderProperty(property));
            switch (id)
            {
                case "ss_start_PathALChronoMenu":
                    if (!Matches("RGBA".SelectMany(c => new[] { "_PathChronoBand" + c, "_PathChronoType" + c,
                        "_PathChronoSpeed" + c }))) return false;
                    return TryPathChrono(parent, parts.Cast<ShaderProperty>().ToArray());
                case "ss_start_PathALTimeOffsetMenu":
                case "ss_start_PathALEmissionOffsetMenu":
                case "ss_start_PathALWidthOffsetMenu":
                    string path = "_AudioLinkPath" + (id == "ss_start_PathALTimeOffsetMenu" ? "TimeOffset" :
                        id == "ss_start_PathALEmissionOffsetMenu" ? "EmissionAdd" : "WidthOffset");
                    if (!Matches("RGBA".SelectMany(c => new[] { path + "Band" + c, path + c }))) return false;
                    return TryPathOffsets(parent, parts.Cast<ShaderProperty>().ToArray());
                case "m_start_uvPolar":
                    if (!Matches(new[] { "_PolarUV", "_PolarMode", "_PolarCenter", "_PolarRadialScale",
                        "_PolarLengthScale", "_PolarSpiralPower" })) return false;
                    PolarSettings(parent, parts.Cast<ShaderProperty>().ToArray());
                    return true;
                case "s_start_TextNumericValue":
                    if (!Matches(new[] { "_TextNumericValue", "_TextNumericWholeDigits",
                        "_TextNumericDecimalDigits", "_TextNumericTrimZeroes" })) return false;
                    return TryNumberFormat(parent, parts.Cast<ShaderProperty>().ToArray());
                case "s_start_EmissionLightBased0":
                case "s_start_EmissionLightBased1":
                case "s_start_EmissionLightBased2":
                case "s_start_EmissionLightBased3":
                    string index = id.EndsWith("0", StringComparison.Ordinal) ? "" : id.Substring(id.Length - 1);
                    if (!Matches(new[] { "WorldOrMesh", "MinEmissionMultiplier", "MaxEmissionMultiplier",
                        "MinLight", "MaxLight" }.Select(k => "_GITDE" + k + index))) return false;
                    LightEndpoints(parent, parts.Cast<ShaderProperty>().ToArray());
                    return true;
                case "m_start_uvSettings":
                    return TryUvSettings(parent, parts);
                case "m_start_FXProximityColor":
                    return TryProximityColor(parent, parts);
                case "s_start_Decal0SpriteSheet":
                case "s_start_Decal1SpriteSheet":
                case "s_start_Decal2SpriteSheet":
                case "s_start_Decal3SpriteSheet":
                    string layer = id.Substring("s_start_Decal".Length, 1);
                    if (!Matches(new[] { "Columns", "Rows", "Frames", "FPS", "Frame", "Area", "Inset" }
                        .Select(k => "_Decal" + layer + "SpriteSheet" + k))) return false;
                    return TryDecalSheet(parent, layer, parts.Cast<ShaderProperty>().ToArray());
                case "s_start_GlobalMaskOptionsForceToggles":
                    if (!Matches(new[] { "On", "Off" }.SelectMany(s => Enumerable.Range(0, 16)
                        .Select(i => "_GlobalMaskToggle" + s + "_" + i)))) return false;
                    ForceChannels(parent, parts.Cast<ShaderProperty>().ToArray());
                    return true;
                case "m_start_blending":
                case "m_start_alphaBlending":
                    return TryBlendPasses(parent, parts, id == "m_start_alphaBlending", add);
                case "m_start_GlobalThemes":
                    return TryGlobalThemes(parent, parts);
                case "s_start_UVTileDissolve":
                    return TryTileDissolve(parent, parts);
                case "s_start_EdgeLine":
                    return TryEdgeLine(parent, parts, add);
                case "s_start_ALDecalClippingOptions":
                    if (!Matches(new[] { "VolumeStep", "VolumeClipMin", "VolumeClipMax",
                        "BandStep", "BandClipMin", "BandClipMax", "ShapeClip",
                        "ShapeClipVolumeWidth", "ShapeClipBandWidth" }.Select(key => "_ALDecal" + key))) return false;
                    SpectrumClipping(parent, parts.Cast<ShaderProperty>().ToArray());
                    return true;
                case "m_start_GlobalMaskModifiersBackface":
                case "m_start_GlobalMaskModifiersCamera":
                case "m_start_GlobalMaskModifiersMirror":
                    string mode = id.Substring("m_start_GlobalMaskModifiers".Length);
                    var keys = Enumerable.Range(0, 16).Select(i => "_GlobalMask" + mode + "_" + i);
                    if (mode == "Mirror") keys = keys.Prepend("_GlobalMaskMirrorVisibilityMode");
                    if (mode == "Camera") keys = keys.Prepend("_GlobalMaskModifiersCameraInfo");
                    if (!Matches(keys)) return false;
                    if (mode == "Mirror") parent.Add(BuildField((ShaderProperty)parts[0], captionOverride: CompactText("detect", "Detect")));
                    if (mode == "Camera") parent.Add(CompactHint((ShaderProperty)parts[0], CompactText("vrc_only", "VRChat only")));
                    VisibilityMatrix(parent, parts.Skip(parts.Count - 16).Cast<ShaderProperty>().ToArray(), mode);
                    return true;
                case "m_start_GlobalMaskModifiersDistance":
                case "m_start_GlobalMaskModifiersViewAngle":
                    if (parts.Count != 16 || !parts.All(p => p is ShaderGroup)) return false;
                    bool viewAngle = id == "m_start_GlobalMaskModifiersViewAngle";
                    var switches = new ShaderProperty[parts.Count];
                    for (int i = 0; i < parts.Count; i++)
                    {
                        var key = (viewAngle ? "_GlobalMaskViewAngleEnable_" : "_GlobalMaskDistanceEnable_") + i;
                        if (parts[i].MaterialProperty?.name != (viewAngle ? angle : distance) + i || parts[i].Options.reference_property != key ||
                            !Model.Shader.PropertyDictionary.TryGetValue(key, out switches[i]) || switches[i]?.MaterialProperty == null) return false;
                    }
                    ChannelFilter(parent, parts, switches, add, viewAngle);
                    return true;
                case "s_start_ALVolumeColorsAndBlending":
                    if (!Matches(new[] { "_ALVolumeColorLow", "_ALLowEmission", "_ALVolumeColorMid", "_ALMidEmission",
                        "_ALVolumeColorHigh", "_ALHighEmission", "_ALVolumeColorBlendType", "_ALVolumeColorBlendAlpha" })) return false;
                    VolumeColors(parent, parts.Cast<ShaderProperty>().ToArray());
                    return true;
                default:
                    bool isAngle = id != null && id.StartsWith(angle, StringComparison.Ordinal);
                    if (id == null || (!isAngle && !id.StartsWith(distance, StringComparison.Ordinal))) return false;
                    string suffix = id.Substring((isAngle ? angle : distance).Length);
                    string prefix = isAngle ? "_GlobalMaskViewAngle" : "_GlobalMaskDistance";
                    if (!Matches(new[] { "Type", "Min", "Max", "MinAlpha", "MaxAlpha", "BlendType" }
                        .Skip(isAngle ? 1 : 0).Select(key => prefix + key + "_" + suffix))) return false;
                    MaskEndpoints(parent, parts.Cast<ShaderProperty>().ToArray(), isAngle);
                    return true;
            }
        }

        private bool TryPathChrono(VisualElement parent, ShaderProperty[] fields)
        {
            // Each motion is stored as a pair, with the smoothed variant immediately after it.
            for (int i = 1; i < fields.Length; i += 3)
            {
                var type = fields[i];
                var choices = type.MyShader.GetPropertyAttributes(type.ShaderPropertyIndex)
                    .Select(a => new DrawerAttribute(a)).FirstOrDefault(a => a.Name == "ThryWideEnum")?.Args;
                if (choices == null || choices.Length != 16) return false;
                for (int j = 0; j < 8; j++)
                    if (choices[2 * j + 1] != j.ToString(CultureInfo.InvariantCulture) ||
                        (j % 2 == 1 && choices[2 * j] != choices[2 * j - 2] + " Smoothed")) return false;
            }

            var table = new VisualElement { name = "path-chrono" };
            table.AddToClassList("thry-path-offsets");
            parent.Add(table);
            table.RegisterCallback<GeometryChangedEvent>(e =>
                table.EnableInClassList("thry-chrono-narrow", e.newRect.width < 188));
            var motions = new List<string> {
                CompactText("chrono_loud", "Faster when loud"), CompactText("chrono_both", "Back and forth"),
                CompactText("chrono_quiet", "Only when quiet"), CompactText("chrono_reverse", "Reverse on loud")
            };
            for (int i = 0; i < 4; i++)
            {
                var channel = new VisualElement();
                if (i > 0) channel.AddToClassList("thry-chrono-divider");
                table.Add(channel);
                var source = TableRow(channel, "thry-chrono-source");
                TableLabel(source, "RGBA"[i].ToString(), "thry-offset-key").AddToClassList("thry-pack-" + i);
                var band = Field(fields[3 * i], true);
                band.Q("thry-separator")?.RemoveFromHierarchy();
                band.AddToClassList("thry-offset-band");
                source.Add(band);
                var speed = BuildField(fields[3 * i + 2], captionOverride: CompactText("speed", "Speed"));
                speed.AddToClassList("thry-chrono-speed");
                channel.Add(speed);
                var type = fields[3 * i + 1];
                channel.Add(BuildField(type, inline: true, customInput: input => ChronoMotion(input, type, motions)));
            }
            return true;
        }

        private void ChronoMotion(VisualElement input, ShaderProperty property, List<string> motions)
        {
            input.AddToClassList("thry-chrono-motion");
            var motion = new DropdownField(motions, 0) { name = "value-" + property.MaterialProperty.name };
            motion.AddToClassList("thry-input");
            BindProperty(motion, property);
            _view.UseInspectorMenu(motion);
            input.Add(motion);
            var smooth = new Toggle { name = "smooth-" + property.MaterialProperty.name, text = CompactText("smooth", "Smooth") };
            smooth.AddToClassList("thry-input");
            MixedDash(smooth);
            BindProperty(smooth, property);
            input.Add(smooth);

            TrackVisible(input, () =>
            {
                var p = property.MaterialProperty;
                int value = (int)p.GetNumber();
                bool mixedMotion = false, mixedSmooth = false;
                if (p.hasMixedValue)
                    foreach (var target in p.targets)
                    {
                        if (!(target is Material material) || !material.HasProperty(p.name)) continue;
                        int other = ReadBitValue(material, property);
                        mixedMotion |= (value >> 1) != (other >> 1);
                        mixedSmooth |= (value & 1) != (other & 1);
                    }
                SynchronizeValue(motion, value >= 0 && value < 8 ? motions[value / 2] : "—", mixedMotion);
                SynchronizeValue(smooth, (value & 1) != 0, mixedSmooth);
            });
            motion.RegisterValueChangedCallback(e =>
            {
                int index = motions.IndexOf(e.newValue);
                if (index < 0) return;
                Model.EditSingleProperty(property, p => p.SetNumber(index * 2 + ((int)p.GetNumber() & 1)),
                    perMaterial: property.MaterialProperty.hasMixedValue);
            });
            smooth.RegisterValueChangedCallback(e =>
                Model.EditSingleProperty(property, p => p.SetNumber(((int)p.GetNumber() & ~1) | (e.newValue ? 1 : 0)),
                    perMaterial: property.MaterialProperty.hasMixedValue));
        }

        private bool TryPathOffsets(VisualElement parent, ShaderProperty[] p)
        {
            // Use the original vector drawer to keep per-component edits, Undo and mixed values.
            for (int i = 1; i < p.Length; i += 2)
                if (!p[i].MyShader.GetPropertyAttributes(p[i].ShaderPropertyIndex).Select(a => new DrawerAttribute(a))
                    .Any(a => a.Name == "VectorLabel" && a.Args.Length == 2)) return false;

            var table = new VisualElement { name = "path-offsets" };
            table.AddToClassList("thry-path-offsets");
            parent.Add(table);
            var head = TableRow(table, "thry-table-head");
            var sourceHead = TableRow(head, "thry-offset-source");
            TableLabel(sourceHead, "", "thry-offset-key");
            TableLabel(sourceHead, CompactText("band", "Band"), "thry-offset-band");
            TableLabel(head, RetainedText.Get(Model.Shader, "range_min", "Min"));
            TableLabel(head, RetainedText.Get(Model.Shader, "range_max", "Max"));
            var numbers = new FloatField[8];
            for (int i = 0; i < 4; i++)
            {
                var row = TableRow(table, "thry-offset-row");
                var source = TableRow(row, "thry-offset-source");
                var key = TableLabel(source, "RGBA"[i].ToString(), "thry-offset-key");
                key.AddToClassList("thry-pack-" + i);
                var band = Field(p[2 * i], true);
                band.Q("thry-separator")?.RemoveFromHierarchy();
                band.AddToClassList("thry-offset-band");
                source.Add(band);
                var range = Field(p[2 * i + 1], true);
                range.AddToClassList("thry-offset-range");
                row.Add(range);
                numbers[2 * i] = range.Q<FloatField>("component-0");
                numbers[2 * i + 1] = range.Q<FloatField>("component-1");
            }

            // Keep one grid across all four channels. Reflow after edits, never under a drag.
            float lastWidth = -1;
            int lastLength = -1;
            void Fit()
            {
                float width = table.contentRect.width;
                int length = 0;
                foreach (var field in numbers)
                {
                    if (field == null || HasFocus(field)) return;
                    length = Math.Max(length, field.text?.Length ?? 0);
                }
                if (Mathf.Approximately(width, lastWidth) && length == lastLength) return;
                lastWidth = width;
                lastLength = length;
                table.EnableInClassList("thry-offset-narrow", width < 188);
                table.EnableInClassList("thry-offset-stack", width < 148 + Math.Max(0, length - 4) * 14);
            }
            table.RegisterCallback<GeometryChangedEvent>(_ => Fit());
            TrackVisible(table, Fit);
            return true;
        }

        private void LightEndpoints(VisualElement parent, ShaderProperty[] p)
        {
            var table = new VisualElement { name = "light-endpoints" };
            table.AddToClassList("thry-distance-table");
            table.AddToClassList("thry-number-only");
            parent.Add(table);
            table.Add(BuildField(p[0], captionOverride: CompactText("source", "Source")));
            var head = TableRow(table, "thry-table-head");
            TableLabel(head, "", "thry-distance-label");
            TableLabel(head, CompactText("dark", "Dark"));
            TableLabel(head, CompactText("bright", "Bright"));
            PairRow(table, CompactText("light", "Light"), p[3], p[4]);
            PairRow(table, CompactText("glow_multiplier", "Glow ×"), p[1], p[2]);
        }

        private bool TryNumberFormat(VisualElement parent, ShaderProperty[] p)
        {
            for (int i = 1; i <= 2; i++)
                if (p[i].MaterialProperty.GetPropertyType() != UnityEngine.Rendering.ShaderPropertyType.Range ||
                    p[i].MaterialProperty.rangeLimits != new Vector2(0, 4)) return false;

            var panel = new VisualElement { name = "number-format" };
            parent.Add(panel);
            var top = TableRow(panel, "thry-number-row");
            var input = BuildField(p[0], captionOverride: CompactText("value", "Value"));
            top.Add(input);
            TableLabel(top, "→", "thry-number-arrow");
            var preview = TableLabel(top, "", "thry-number-preview");
            preview.name = "formatted-number";
            var digits = TableRow(panel, "thry-digit-row");
            for (int i = 1; i <= 2; i++)
            {
                var property = p[i];
                var label = i == 1 ? CompactText("whole", "Whole") : CompactText("decimals", "Decimals");
                // Use the inspector's popup binding. Unity can clear the selection when
                // displaying mixed materials, which must not dispatch a property edit.
                var field = BuildField(property, inline: true, customInput: holder =>
                    Enumeration(holder, property, new DrawerAttribute("Enum(0,0,1,1,2,2,3,3,4,4)")));
                var caption = TableLabel(digits, label, "thry-digit-label");
                if (i == 2) caption.AddToClassList("thry-decimal-label");
                digits.Add(field);
            }
            var trim = Field(p[3], true);
            trim.Q<Toggle>().text = RetainedText.PropertyCaption(p[3]);
            panel.Add(trim);
            panel.RegisterCallback<GeometryChangedEvent>(_ =>
                panel.EnableInClassList("thry-format-small", panel.contentRect.width < 185));

            Vector4 previous = default;
            bool initialized = false;
            TrackVisible(preview, () =>
            {
                foreach (var property in p)
                    if (property.MaterialProperty.hasMixedValue)
                    {
                        preview.text = "—";
                        preview.tooltip = "";
                        panel.RemoveFromClassList("thry-long-number");
                        initialized = false;
                        return;
                    }
                var values = new Vector4(p[0].MaterialProperty.GetNumber(), p[1].MaterialProperty.GetNumber(),
                    p[2].MaterialProperty.GetNumber(), p[3].MaterialProperty.GetNumber());
                if (initialized && values.Equals(previous)) return;
                previous = values;
                initialized = true;
                preview.text = FormatShaderNumber(values.x, (int)values.y, (int)values.z, values.w != 0);
                preview.tooltip = preview.text;
                panel.EnableInClassList("thry-long-number", preview.text.Length > 7);
            });
            return true;
        }

        // Match ApplyNumericText: wrap the whole part, truncate fractional digits with
        // the shader's precision bias, and leave one zero when trimming a zero value.
        internal static string FormatShaderNumber(float value, int whole, int decimals, bool trim)
        {
            whole = Mathf.Clamp(whole, 0, 4);
            decimals = Mathf.Clamp(decimals, 0, 4);
            if (whole + decimals == 0) return "";
            if (float.IsNaN(value) || float.IsInfinity(value)) return "—";
            float magnitude = Mathf.Abs(value);
            string text = value < 0 ? "-" : "";
            if (whole > 0)
            {
                int integer = (int)(Math.Truncate(magnitude) % Math.Pow(10, whole));
                text += integer.ToString(trim ? "D" : "D" + whole, CultureInfo.InvariantCulture);
            }
            if (decimals == 0) return text;
            int scale = (int)Math.Pow(10, decimals);
            int fraction = Math.Min((int)((magnitude - Mathf.Floor(magnitude)) * scale + .001f), scale - 1);
            return text + "." + fraction.ToString("D" + decimals, CultureInfo.InvariantCulture);
        }

        private static VisualElement TableRow(VisualElement parent, string style = null)
        {
            var row = new VisualElement();
            row.AddToClassList("thry-table-row");
            if (style != null) row.AddToClassList(style);
            parent.Add(row);
            return row;
        }

        private static Label TableLabel(VisualElement row, string text, string style = null)
        {
            var label = new Label(text);
            label.AddToClassList("thry-table-label");
            if (style != null) label.AddToClassList(style);
            row.Add(label);
            return label;
        }

        private void ShowCompactRowMenu(ShaderGroup group, VisualElement header)
        {
            var menu = ShaderHeader.RetainedHeaderMenu(group, Model.Shader.Materials, actions =>
                actions.AddItem(new GUIContent(RetainedText.Get(Model.Shader, "search_section", "Search in this section")), false,
                    () => _view.SearchSection(group)));
            menu.AddItem(new GUIContent(RetainedText.Get(Model.Shader, "global_links", "Global links")), false,
                () => GlobalLinker.Popup(group));
            _view.ShowLegacyMenu(menu, header);
        }

        // UV tiles are addressed by floor(uv). V0 is the bottom row. Keep the
        // original ShaderGroups as navigation targets and row menu owners.
        private bool TryTileDissolve(VisualElement parent, IReadOnlyList<ShaderPart> parts)
        {
            if (parts.Count != 6 || !(parts[0] is ShaderProperty uv) || uv.MaterialProperty?.name != "_UVTileDissolveUV" ||
                !(parts[1] is ShaderProperty discard) || discard.MaterialProperty?.name != "_UVTileDissolveDiscardAtMax") return false;
            string suffix = Model.Shader.RenamedPropertySuffix;
            for (int v = 3; v >= 0; v--)
            {
                if (!(parts[5 - v] is ShaderGroup row) || row.MaterialProperty?.name != "ss_start_UVTileDissolveRow" + v ||
                    row.Children.Count != 4) return false;
                for (int u = 0; u < 4; u++)
                {
                    if (!(row.Children[u] is ShaderProperty p) || !CanRenderProperty(p)) return false;
                    string key = "_UVTileDissolveAlpha_Row" + v + "_" + u;
                    if (p.MaterialProperty.name != key && (string.IsNullOrEmpty(suffix) || p.MaterialProperty.name != key + "_" + suffix)) return false;
                    if (p.MaterialProperty.GetPropertyType() != UnityEngine.Rendering.ShaderPropertyType.Range ||
                        p.MaterialProperty.rangeLimits != new Vector2(-1, 1)) return false;
                }
            }

            parent.Add(Field(uv));
            var limit = BuildField(discard, captionOverride: CompactText("discard_at_one", "Discard at 1"));
            limit.AddToClassList("thry-uv-limit");
            parent.Add(limit);
            var grid = new VisualElement { name = "uv-dissolve-grid" };
            grid.AddToClassList("thry-dissolve-grid");
            grid.RegisterCallback<GeometryChangedEvent>(e =>
                grid.EnableInClassList("thry-uv-small", e.newRect.width < 190));
            parent.Add(grid);
            var top = TableRow(grid, "thry-table-head");
            TableLabel(top, "", "thry-uv-index");
            for (int u = 0; u < 4; u++) TableLabel(top, "U" + u);
            for (int v = 3; v >= 0; v--)
            {
                var group = (ShaderGroup)parts[5 - v];
                var row = TableRow(grid, "thry-dissolve-row");
                row.userData = group;
                row.AddToClassList("thry-section");
                var header = new Button { text = "V" + v, tooltip = group.UnmarkedLabel };
                header.AddToClassList("thry-section-header");
                header.AddToClassList("thry-uv-index");
                row.Add(header);
                void ShowMenu() => ShowCompactRowMenu(group, header);
                header.clicked += ShowMenu;
                RetainedMenu.RegisterContext(header, _ => ShowMenu());
                Track(row, () =>
                {
                    row.style.display = group.RetainedVisible ? DisplayStyle.Flex : DisplayStyle.None;
                    row.SetEnabled(group.RetainedChildrenEnabled && (group.Options.condition_enable == null || group.Options.condition_enable.Test()));
                });
                for (int u = 0; u < 4; u++)
                {
                    var p = (ShaderProperty)group.Children[u];
                    var field = Field(p, true);
                    field.AddToClassList("thry-table-cell");
                    row.Add(field);
                    var slider = field.Q<Slider>();
                    if (slider == null) continue;
                    slider.tooltip = RetainedMaterialBody.Hover("U" + u + "  V" + v, p.TooltipText, p.Note);
                    SignedTrack(slider);
                }
            }
            return true;
        }

        private void SignedTrack(Slider slider)
        {
            var track = slider.Q(className: "unity-base-slider__tracker");
            if (track == null) return;
            // Unity detaches the handle while a multi-material selection has mixed values.
            VisualElement thumb = null;
            float value = float.NaN;
            void Refresh()
            {
                float current = slider.showMixedValue ? 0 : slider.value;
                if (current == value) return;
                value = current;
                track.EnableInClassList("thry-negative", value < 0);
                track.MarkDirtyRepaint();
            }
            track.generateVisualContent += context =>
            {
                float width = track.contentRect.width;
                float height = track.contentRect.height;
                if (value == 0 || float.IsNaN(value) || height <= 0) return;
                if (thumb?.parent == null) thumb = slider.Q(className: "unity-base-slider__dragger");
                if (thumb == null || !(thumb.layout.width > 0 && width > thumb.layout.width)) return;
                var painter = context.painter2D;
                var center = track.contentRect.center;
                painter.BeginPath();
                painter.MoveTo(center);
                painter.LineTo(center + Vector2.right * (value * .5f * (width - thumb.layout.width)));
                painter.lineWidth = height;
                painter.strokeColor = track.resolvedStyle.color;
                painter.Stroke();
            };
            // SetValueWithoutNotify also runs during undo and material animation.
            slider.RegisterValueChangedCallback(_ => Refresh());
            TrackVisible(slider, Refresh);
        }

        private void VisibilityMatrix(VisualElement parent, ShaderProperty[] properties, string mode)
        {
            var table = new VisualElement { name = mode.ToLowerInvariant() + "-matrix" };
            table.AddToClassList("thry-face-table");
            parent.Add(table);
            var heading = TableRow(table, "thry-table-head");
            TableLabel(heading, "", "thry-pack-index");
            for (int column = 0; column < 4; column++)
                TableLabel(heading, "RGBA"[column].ToString(), "thry-pack-" + column);
            bool faces = mode == "Backface";
            string[] captions = faces
                ? new[] { CompactText("both", "Both"), CompactText("back", "Back"), CompactText("front", "Front") }
                : new[] { CompactText("both_views", "Both"), CompactText("outside", "Outside"), CompactText("inside", "Inside") };
            string[] abbreviated = faces ? captions : new[] { captions[0], CompactText("out", "Out"), CompactText("in", "In") };
            bool small = false;
            Action resize = null;
            for (int pack = 0; pack < 4; pack++)
            {
                var row = TableRow(table);
                TableLabel(row, (pack + 1).ToString(), "thry-pack-index");
                var pair = row;
                for (int column = 0; column < 4; column++)
                {
                    if (column % 2 == 0) pair = TableRow(row, "thry-face-pair");
                    var p = properties[pack * 4 + column];
                    var cell = Field(p, true);
                    cell.AddToClassList("thry-table-cell");
                    pair.Add(cell);
                    var dropdown = cell.Q<DropdownField>();
                    if (dropdown == null) continue;
                    // Keep the original enum choices and context menu. Only the closed caption is shortened.
                    var input = dropdown.Q(className: "unity-base-popup-field__input");
                    var label = new Label { pickingMode = PickingMode.Ignore };
                    label.AddToClassList("thry-face-caption");
                    var code = new Label((pack + 1).ToString() + "RGBA"[column]) { pickingMode = PickingMode.Ignore };
                    code.AddToClassList("thry-face-code");
                    input.Insert(0, code);
                    input.Insert(1, label);
                    void UpdateCell()
                    {
                        var mp = p.MaterialProperty;
                        int index = (int)mp.GetNumber();
                        bool mixed = mp.hasMixedValue;
                        var text = mixed || index < 0 || index >= captions.Length ? "—" : (small ? abbreviated : captions)[index];
                        if (label.text == text) return;
                        label.text = text;
                        dropdown.EnableInClassList("thry-face-restricted", !mixed && index != 0);
                        string choice = mixed ? MixedDropdownText : dropdown.value;
                        dropdown.tooltip = p.UnmarkedLabel + " · " + choice;
                    }
                    TrackVisible(dropdown, UpdateCell);
                    if (!faces) resize += UpdateCell;
                }
            }
            table.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                float width = table.contentRect.width;
                bool narrow = width < (faces ? 230 : 248);
                if (small != narrow) { small = narrow; resize?.Invoke(); }
                table.EnableInClassList("thry-face-small", small);
                table.EnableInClassList("thry-face-wrap", width < 169);
            });
        }

        private void ChannelFilter(VisualElement parent, IReadOnlyList<ShaderPart> parts, ShaderProperty[] switches,
            Action<VisualElement, ShaderPart> add, bool angle)
        {
            var bar = TableRow(parent, "thry-mask-filter");
            var count = TableLabel(bar, "");
            var hide = new Toggle(CompactText("hide_unused", "Hide unused")) { name = angle ? "angle-hide-unused" : "distance-hide-unused" };
            bar.Add(hide);
            var rows = new VisualElement[parts.Count];
            var used = new bool[parts.Count];
            var format = CompactText("active_count", "{0} of {1} active");
            int last = -1;
            void UpdateCount() => count.text = bar.contentRect.width < 170
                ? last + " / " + rows.Length : string.Format(format, last, rows.Length);
            bar.RegisterCallback<GeometryChangedEvent>(_ => UpdateCount());
            // Navigation can reveal a filtered channel without changing its material toggle.
            Action reveal = () => hide.value = false;
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i] = new VisualElement { userData = reveal };
                parent.Add(rows[i]);
                add(rows[i], parts[i]);
            }
            void Update()
            {
                int active = 0;
                for (int i = 0; i < rows.Length; i++)
                {
                    var mp = switches[i].MaterialProperty;
                    used[i] = mp.hasMixedValue || mp.GetNumber() != 0;
                    if (used[i]) active++;
                }
                if (active != last)
                {
                    if (last < 0 || active == 0) hide.SetValueWithoutNotify(active != 0);
                    hide.SetEnabled(active != 0);
                    last = active;
                    UpdateCount();
                }
                for (int i = 0; i < rows.Length; i++)
                    rows[i].style.display = hide.value && !used[i] && !switches[i].IsAnimated ? DisplayStyle.None : DisplayStyle.Flex;
            }
            hide.RegisterValueChangedCallback(_ => Update());
            Track(bar, Update);
        }

        private void MaskEndpoints(VisualElement parent, ShaderProperty[] properties, bool angle)
        {
            string id = angle ? "angle" : "distance";
            var table = new VisualElement { name = id + "-endpoints" };
            parent.Add(table);
            table.AddToClassList("thry-distance-table");
            if (!angle) table.Add(BuildField(properties[0], captionOverride: CompactText("from", "From")));
            var p = properties.Skip(angle ? 0 : 1).ToArray();
            var head = TableRow(table, "thry-table-head");
            var graph = new VisualElement { name = id + "-curve" };
            graph.AddToClassList("thry-curve");
            head.Add(graph);
            TableLabel(head, angle ? RetainedText.Get(Model.Shader, "range_min", "Min") : CompactText("near", "Near"));
            TableLabel(head, angle ? RetainedText.Get(Model.Shader, "range_max", "Max") : CompactText("far", "Far"));
            Vector4 values = default;
            graph.generateVisualContent += context =>
            {
                var painter = context.painter2D;
                painter.strokeColor = graph.resolvedStyle.color;
                painter.lineWidth = 1.5f;
                float width = graph.contentRect.width - 4, height = graph.contentRect.height - 4;
                painter.BeginPath();
                for (int sample = 0; sample <= 48; sample++)
                {
                    float t = sample / 48f;
                    // The shader clamps a reversed angle range to a hard transition.
                    float u = angle ? Mathf.InverseLerp(values.x, Mathf.Max(values.y, values.x + .001f), 90 * t) : t;
                    var point = new Vector2(2 + t * width, 2 + (1 - Mathf.SmoothStep(values.z, values.w, u)) * height);
                    if (sample == 0) painter.MoveTo(point); else painter.LineTo(point);
                }
                painter.Stroke();
            };
            TrackVisible(graph, () =>
            {
                var next = new Vector4();
                bool known = true;
                for (int i = 0; i < 4; i++)
                {
                    known &= !p[i].MaterialProperty.hasMixedValue;
                    next[i] = p[i].MaterialProperty.GetNumber();
                }
                graph.style.visibility = known && (angle || next.x != next.y) ? Visibility.Visible : Visibility.Hidden;
                if (values.Equals(next)) return;
                values = next;
                graph.MarkDirtyRepaint();
            }, head);
            PairRow(table, angle ? RetainedText.Get(Model.Shader, "range_angle", "Angle") + " °" :
                RetainedText.Get(Model.Shader, "range_distance", "Distance"), p[0], p[1]);
            PairRow(table, RetainedText.Get(Model.Shader, "range_alpha", "Alpha"), p[2], p[3]);
            table.Add(BuildField(p[4], captionOverride: CompactText("blend", "Blend")));
            table.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                table.EnableInClassList("thry-number-only", table.contentRect.width < 230);
                table.EnableInClassList("thry-distance-small", table.contentRect.width < 164);
            });
        }

        private VisualElement PairRow(VisualElement table, string label, ShaderProperty left, ShaderProperty right)
        {
            var row = TableRow(table);
            TableLabel(row, label, "thry-distance-label");
            foreach (var property in new[] { left, right })
            {
                var field = Field(property, true);
                field.AddToClassList("thry-table-cell");
                row.Add(field);
            }
            return row;
        }

        private bool TryEdgeLine(VisualElement parent, IReadOnlyList<ShaderPart> parts, Action<VisualElement, ShaderPart> add)
        {
            string[] ids = { "Color", "Gradient", "Color2", "Color3", "Border1", "Border2", "Blur1", "Blur2", "Width", "Fade", "Emission", "Flip" };
            if (parts.All(x => x.MaterialProperty?.name != "_DissolveEdgeFade")) ids = ids.Where(x => x != "Fade").ToArray();
            if (parts.Count != ids.Length + 1 || !(parts[ids.Length] is ShaderGroup hue) ||
                hue.MaterialProperty?.name != "ss_start_DissolveEdgeHueShiftSS") return false;
            var p = new ShaderProperty[ids.Length];
            for (int i = 0; i < p.Length; i++)
            {
                p[i] = parts[i] as ShaderProperty;
                if (!CanRenderProperty(p[i]) || p[i].MaterialProperty.name != "_DissolveEdge" + ids[i]) return false;
            }
            VisualElement EdgeField(ShaderProperty property)
            {
                var field = Field(property);
                field.AddToClassList("thry-edge-field");
                parent.Add(field);
                return field;
            }
            var gradient = EdgeField(p[1]);
            foreach (int i in new[] { 0, 2, 3 }) EdgeField(p[i]);
            var table = PreviewTable(parent, "edge-transitions");
            var head = TableRow(table, "thry-table-head");
            TableLabel(head, "", "thry-distance-label");
            TableLabel(head, CompactText("border", "Border"));
            TableLabel(head, CompactText("blur", "Blur"));
            var numbers = new Label[4];
            for (int i = 0; i < 2; i++)
            {
                var row = PairRow(table, "", p[4+i], p[6+i]);
                var pair = row[0];
                pair.AddToClassList("thry-transition");
                numbers[2*i] = TableLabel(pair, (i + 1).ToString());
                TableLabel(pair, "→");
                numbers[2*i+1] = TableLabel(pair, (i + 2).ToString());
            }
            Track(table, () => table.style.display = p[4].RetainedVisible ? DisplayStyle.Flex : DisplayStyle.None);
            var ramp = new VisualElement { name = "edge-gradient-preview", pickingMode = PickingMode.Ignore };
            var slot = gradient.Q(className: "thry-property-value");
            slot.AddToClassList("thry-edge-toggle");
            slot.Add(ramp);
            BindEdgePreview(ramp, numbers, p);
            for (int i = 8; i < p.Length; i++) EdgeField(p[i]);
            add(parent, hue);
            return true;
        }

        private VisualElement PreviewTable(VisualElement parent, string name)
        {
            var table = new VisualElement { name = name };
            table.AddToClassList("thry-preview-table");
            parent.Add(table);
            table.RegisterCallback<GeometryChangedEvent>(evt =>
                table.EnableInClassList("thry-number-only", evt.newRect.width < 198));
            return table;
        }

        private void BindEdgePreview(VisualElement ramp, Label[] numbers, ShaderProperty[] p)
        {
            var stops = new[] { p[0], p[2], p[3] };
            var themes = new ShaderProperty[4];
            for (int i = 0; i < themes.Length; i++)
                Model.Shader.PropertyDictionary.TryGetValue("_GlobalThemeColor" + i, out themes[i]);
            var indices = new ShaderProperty[3];
            for (int i = 0; i < indices.Length; i++)
                Model.Shader.PropertyDictionary.TryGetValue(stops[i].MaterialProperty.name + "ThemeIndex", out indices[i]);
            var previous = new ShaderProperty[3];
            var raw = new Color[3];
            var colors = new Color[3];
            var bands = new Vector4();
            Color caption = default;
            bool valid = false;
            TrackVisible(ramp, () =>
            {
                var toggle = p[1].MaterialProperty;
                bool known = !toggle.hasMixedValue && toggle.GetNumber() >= .5f;
                bool dirty = false;
                for (int i = 0; i < 3 && known; i++)
                {
                    // ColorChord and AudioLink colors come from the live audio texture.
                    var index = indices[i]?.MaterialProperty;
                    int selected = index == null ? 0 : (int)index.GetNumber();
                    if (index?.hasMixedValue == true || selected < 0 || selected > themes.Length) { known = false; break; }
                    var source = selected == 0 ? stops[i] : themes[selected - 1];
                    var mp = source?.MaterialProperty;
                    if (mp == null || mp.hasMixedValue) { known = false; break; }
                    var value = mp.colorValue;
                    if (previous[i] == source && raw[i].Equals(value)) continue;
                    previous[i] = source;
                    raw[i] = value;
                    var color = Helpers.ThryColorMath.Preview(value, RetainedColorPicker.Format(mp));
                    color.a = 1;
                    colors[i] = color.linear;
                    dirty = true;
                }
                for (int i = 0; i < 4 && known; i++)
                {
                    var mp = p[i + 4].MaterialProperty;
                    known = !mp.hasMixedValue;
                    float n = mp.GetNumber();
                    if (n == bands[i]) continue;
                    bands[i] = n;
                    dirty = true;
                }
                // The first binding can run before USS has supplied the theme colors.
                if (!dirty && valid == known && caption.Equals(ramp.resolvedStyle.color)) return;
                caption = ramp.resolvedStyle.color;
                valid = known;
                for (int i = 0; i < 4; i++)
                {
                    var color = colors[(i+1)/2].gamma;
                    numbers[i].style.color = known && caption.a > 0
                        ? new StyleColor(Color.Lerp(color, caption, .38f)) : new StyleColor(StyleKeyword.Null);
                }
                ramp.MarkDirtyRepaint();
            }, ramp.parent);
            ramp.generateVisualContent += ctx =>
            {
                if (!valid) return;
                float width = ramp.contentRect.width, height = ramp.contentRect.height;
                if (width <= 1 || height <= 1) return;
                float Band(float t, float center, float blur)
                {
                    float lo = Mathf.Clamp01(center - blur * .5f), hi = Mathf.Clamp01(center + blur * .5f);
                    if (hi == lo) return t < lo ? 0 : 1;
                    return Mathf.SmoothStep(0, 1, Mathf.InverseLerp(lo, hi, t));
                }
                // Same two smooth steps and ordered lerps as the dissolve edge shader.
                Color Sample(float t)
                {
                    float first = Band(t, bands.x, bands.z);
                    float second = Mathf.Min(first, Band(t, bands.y, bands.w));
                    return Color.Lerp(Color.Lerp(colors[0], colors[1], first), colors[2], second).gamma;
                }
                ColorPickerDrawing.Gradient(ctx, ramp.contentRect, Sample, 0, 1, Mathf.Clamp(Mathf.CeilToInt(width), 32, 256));
                var pen = ctx.painter2D;
                for (int i = 0; i < 2; i++)
                {
                    float x = Mathf.Clamp01(bands[i]) * width;
                    pen.BeginPath();
                    pen.MoveTo(new Vector2(x - 4, height + 1));
                    pen.LineTo(new Vector2(x, height - 5));
                    pen.LineTo(new Vector2(x + 4, height + 1));
                    pen.ClosePath();
                    pen.fillColor = ramp.resolvedStyle.color;
                    pen.Fill();
                    pen.strokeColor = ramp.resolvedStyle.borderBottomColor;
                    pen.lineWidth = 1;
                    pen.Stroke();
                }
            };
        }

        private void SpectrumClipping(VisualElement parent, ShaderProperty[] p)
        {
            var table = PreviewTable(parent, "spectrum-clipping");
            var heading = TableRow(table, "thry-table-head");
            TableLabel(heading, "", "thry-distance-label");
            TableLabel(heading, CompactText("height_steps", "Height Steps"));
            TableLabel(heading, CompactText("bars", "Bars"));
            PairRow(table, CompactText("count", "Count"), p[0], p[3]);
            PairRow(table, CompactText("clip_min", "Clip Min"), p[1], p[4]);
            PairRow(table, CompactText("clip_max", "Clip Max"), p[2], p[5]);
            var fill = PairRow(table, CompactText("fill", "Fill"), p[7], p[8]);
            Track(fill, () => fill.style.display = p[7].RetainedVisible || p[8].RetainedVisible
                ? DisplayStyle.Flex : DisplayStyle.None);
            var footer = TableRow(table, "thry-spectrum-footer");
            var controls = new VisualElement();
            controls.AddToClassList("thry-spectrum-gaps");
            controls.Add(BuildField(p[6], captionOverride: CompactText("gaps", "Gaps")));
            controls.Add(new Label(CompactText("continuous", "0 = continuous")));
            footer.Add(controls);
            var preview = new VisualElement { name = "spectrum-preview",
                tooltip = CompactText("example_signal", "Example signal using these clip and fill settings.") };
            footer.Add(preview);
            var settings = new float[p.Length];
            bool valid = false;
            TrackVisible(preview, () =>
            {
                bool dirty = false, known = true;
                for (int i = 0; i < p.Length; i++)
                {
                    var mp = p[i].MaterialProperty;
                    if (i >= 7 && settings[6] < .5f) continue;
                    known &= !mp.hasMixedValue;
                    float n = mp.GetNumber();
                    if (settings[i] == n) continue;
                    settings[i] = n;
                    dirty = true;
                }
                if (dirty || valid != known) preview.MarkDirtyRepaint();
                valid = known;
            });
            preview.generateVisualContent += ctx =>
            {
                if (valid) DrawSpectrum(ctx.painter2D, preview, settings);
            };
        }

        private static void DrawSpectrum(Painter2D pen, VisualElement preview, float[] settings)
        {
            float width = preview.contentRect.width - 6, height = preview.contentRect.height - 6;
            if (width < 1 || height < 1) return;
            int levels = Mathf.Clamp(Mathf.RoundToInt(settings[0]), 0, 128);
            int bars = Mathf.Clamp(Mathf.RoundToInt(settings[3]), 0, 128);
            bool gaps = settings[6] >= .5f;
            float fy = gaps && levels > 0 ? Mathf.Clamp01(settings[7]) : 1;
            float fx = gaps && bars > 0 ? Mathf.Clamp01(settings[8]) : 1;
            if (fx <= 0 || fy <= 0 || settings[2] < settings[1] || settings[5] < settings[4]) return;
            // Keep the example waveform fixed while switching between counts. At
            // subpixel spacing show averaged coverage instead of drawing invisible gaps.
            int samples = bars > 0 ? bars : Mathf.Clamp(Mathf.CeilToInt(width), 1, 256);
            float dx = width / samples;
            bool mergeX = dx < 1.5f;
            bool mergeY = levels == 0 || height / levels < 1.5f || fy == 1;
            var paint = preview.resolvedStyle.color;
            if (mergeX) paint.a *= fx;
            if (mergeY) paint.a *= fy;
            pen.strokeColor = paint;
            pen.lineWidth = mergeX || fx == 1 ? dx + .5f : dx * fx;
            pen.BeginPath();
            for (int i = 0; i < samples; i++)
            {
                float u = i / (float)samples;
                if (u < settings[4] || u > settings[5]) continue;
                float wave = Mathf.Clamp01(.56f + .25f * Mathf.Sin(u * 16 - 1.3f) +
                    .13f * Mathf.Cos(u * 42) + .1f * Mathf.Sin(u * 8.4f));
                float x = 3 + dx * (i + .5f);
                void Draw(float lo, float hi)
                {
                    if (hi <= lo) return;
                    pen.MoveTo(new Vector2(x, 3 + height * (1 - lo)));
                    pen.LineTo(new Vector2(x, 3 + height * (1 - hi)));
                }
                if (levels == 0) { Draw(settings[1], Mathf.Min(settings[2], wave)); continue; }
                int start = Mathf.Max(0, Mathf.CeilToInt(settings[1] * levels));
                int end = Mathf.Min(Mathf.RoundToInt(levels * wave), Mathf.FloorToInt(settings[2] * levels) + 1);
                if (mergeY) Draw((float)start / levels, (float)end / levels);
                else for (int j = start; j < end; j++) Draw((j + .5f - fy * .5f) / levels, (j + .5f + fy * .5f) / levels);
            }
            pen.Stroke();
        }

        private void VolumeColors(VisualElement parent, ShaderProperty[] properties)
        {
            var table = new VisualElement { name = "volume-levels" };
            table.AddToClassList("thry-volume-table");
            parent.Add(table);
            var header = TableRow(table, "thry-table-head");
            TableLabel(header, CompactText("level", "Level"), "thry-level");
            TableLabel(header, CompactText("color", "Color"));
            TableLabel(header, RetainedText.Get(Model.Shader, "range_emission", "Emission"), "thry-emission");
            string[] levels = { CompactText("low", "Low"), CompactText("mid", "Mid"), CompactText("high", "High") };
            for (int i = 0; i < levels.Length; i++)
            {
                var row = TableRow(table, "thry-volume-row");
                // Keep the full color drawer for the referenced theme, eyedropper and HDR picker.
                var amount = properties[2 * i + 1];
                var related = new[] { new KeyValuePair<ShaderProperty, string>(amount, amount.UnmarkedLabel) };
                var color = BuildField(properties[2 * i], captionOverride: levels[i], related: related);
                color.AddToClassList("thry-volume-color");
                row.Add(color);
                var emission = BuildField(amount, captionOverride: RetainedText.Get(Model.Shader, "range_emission", "Emission"));
                emission.AddToClassList("thry-emission");
                row.Add(emission);
            }
            table.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                float width = table.contentRect.width;
                table.EnableInClassList("thry-number-only", width < 270 && width >= 200);
                table.EnableInClassList("thry-volume-stack", width < 200);
            });
            parent.Add(BuildField(properties[6], captionOverride: CompactText("blend", "Blend")));
            parent.Add(Field(properties[7]));
        }

        private VisualElement AudioLinkHint(ShaderProperty property) =>
            CompactHint(property, CompactText("audio_hint", "Set up Audio Link inside each effect."));

        private VisualElement CompactHint(ShaderProperty property, string caption)
        {
            var hint = new Label(caption)
            {
                name = "property-" + property.MaterialProperty.name, tooltip = property.UnmarkedLabel, userData = property
            };
            hint.AddToClassList("thry-audio-hint");
            Track(hint, () => hint.style.display = property.RetainedVisible ? DisplayStyle.Flex : DisplayStyle.None);
            return hint;
        }

        private VisualElement CycleSpeed(ShaderProperty property)
        {
            var field = BuildField(property, captionOverride: RetainedText.Get(Model.Shader, "range_speed", "Speed") + " (Hz)");
            var input = field.Q<FloatField>();
            if (input == null) return field;
            var period = new Label { name = "dissolve-period" };
            input.parent.AddToClassList("thry-cycle-speed");
            input.parent.Add(period);
            var format = CompactText("period", "{0} s / cycle");
            var paused = CompactText("paused", "Paused");
            float last = float.NaN;
            bool mixed = false;
            void ShowPeriod()
            {
                bool compact = field.contentRect.width < 196;
                field.EnableInClassList("thry-speed-small", compact);
                string duration = (last > 0 ? 1 / last : 0).ToString("G3", CultureInfo.CurrentCulture);
                period.tooltip = mixed ? MixedDropdownText : last == 0 ? paused : string.Format(format, duration);
                period.text = mixed ? "—" : compact && last > 0 ? duration + " s" : period.tooltip;
            }
            field.RegisterCallback<GeometryChangedEvent>(_ => ShowPeriod());
            TrackVisible(period, () =>
            {
                float hz = Mathf.Abs(property.MaterialProperty.GetNumber());
                bool multiple = property.MaterialProperty.hasMixedValue;
                if (hz == last && mixed == multiple) return;
                last = hz;
                mixed = multiple;
                ShowPeriod();
            });
            return field;
        }

        private static void WaveIcon(Button button, int shape)
        {
            var icon = new VisualElement { pickingMode = PickingMode.Ignore };
            icon.AddToClassList("thry-wave-icon");
            button.Add(icon);
            icon.generateVisualContent += context =>
            {
                float w = icon.contentRect.width - 3, h = icon.contentRect.height - 3;
                if (w <= 0 || h <= 0) return;
                var pen = context.painter2D;
                pen.strokeColor = icon.resolvedStyle.color;
                pen.lineWidth = 1.65f;
                pen.lineJoin = LineJoin.Round;
                Vector2 Point(float x, float y) => new Vector2(1.5f + x * w, 1.5f + (1 - y) * h);
                pen.BeginPath();
                pen.MoveTo(Point(0, shape == 0 ? .5f : 0));
                switch (shape)
                {
                    case 0:
                        for (int i = 1; i <= 32; i++)
                        {
                            float t = i / 32f;
                            pen.LineTo(Point(t, .5f + .5f * Mathf.Sin(2 * Mathf.PI * t)));
                        }
                        break;
                    case 1: pen.LineTo(Point(.5f, 1)); pen.LineTo(Point(1, 0)); break;
                    case 2:
                        pen.LineTo(Point(1, 1));
                        pen.LineTo(Point(1, 0)); // Reset at the end of the sawtooth cycle.
                        break;
                    case 3: pen.LineTo(Point(.5f, 0)); pen.LineTo(Point(.5f, 1)); pen.LineTo(Point(1, 1)); break;
                }
                pen.Stroke();
            };
        }
    }
}
