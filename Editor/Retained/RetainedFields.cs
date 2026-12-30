using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Thry.ThryEditor.Helpers;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    internal sealed class DrawerAttribute
    {
        internal readonly string Name;
        internal readonly string[] Args;
        internal DrawerAttribute(string source)
        {
            int bracket = source.IndexOf('(');
            Name = bracket < 0 ? source : source.Substring(0, bracket);
            Args = bracket < 0 ? Array.Empty<string>() : source.Substring(bracket + 1).TrimEnd(')').Split(',').Select(s => s.Trim().Trim('"')).ToArray();
        }
        internal static float Number(string text)
        {
            if (text.StartsWith("n")) text = "-" + text.Substring(1);
            else if (text.StartsWith("p")) text = text.Substring(1);
            return float.Parse(text, CultureInfo.InvariantCulture);
        }
    }

    internal sealed partial class RetainedFields
    {
        internal readonly RetainedMaterialModel Model;
        private readonly MaterialInspectorView _view;
        internal MaterialInspectorView View => _view;
        private sealed class Binding
        {
            internal VisualElement Element;
            internal Action Update;
            internal VisualElement VisibilityAnchor, ClipAnchor;
            internal bool Tracked = true;
            internal bool Deferred;
        }
        private readonly List<Binding> _updates = new List<Binding>();
        private Binding[] _updateSnapshot;
        private readonly Dictionary<Tuple<ShaderPart, ShaderProperty>, ShaderProperty> _referenceProjections = new Dictionary<Tuple<ShaderPart, ShaderProperty>, ShaderProperty>();
        private ILookup<string, ShaderProperty> _referenceSources;
        internal IEnumerable<ShaderProperty> ScopedReferences(ShaderPart owner, string name)
        {
            if (string.IsNullOrEmpty(name) || name == owner.MaterialProperty.name) yield break;
            if (_referenceSources == null) _referenceSources = Model.Shader.ShaderParts.OfType<ShaderProperty>().Where(p => p.MaterialProperty != null).ToLookup(p => p.MaterialProperty.name);
            foreach (var source in _referenceSources[name])
            {
                var targets = source.MaterialProperty.targets.OfType<Material>().Where(m => m != null
                    && Model.Shader.Materials.Contains(m) && owner.MaterialProperty.targets.Contains(m)).ToArray();
                if (targets.Length == 0) continue;
                var key = Tuple.Create(owner, source);
                if (!_referenceProjections.TryGetValue(key, out var reference))
                { reference = source.CreateRetainedProjection(owner, targets); _referenceProjections.Add(key, reference); }
                if (reference.RefreshRetainedProjection(Model.Renderers)) yield return reference;
            }
        }
        private readonly RetainedViewport _viewport;
        internal RetainedFields(RetainedMaterialModel model, MaterialInspectorView view) : this(model, view, null) { }
        internal RetainedFields(RetainedMaterialModel model, MaterialInspectorView view, RetainedViewport viewport) { Model = model; _view = view; _viewport = viewport; }
        internal void Synchronize() => Synchronize(null);
        internal int LastSynchronizeCount { get; private set; }
        internal void Synchronize(Func<VisualElement, bool> include) => Synchronize(include, false);
        internal void SynchronizeVisuals() => Synchronize(null, true);
        internal int LastSkippedCount { get; private set; }
        private void Synchronize(Func<VisualElement, bool> include, bool visualsOnly)
        {
            LastSynchronizeCount = 0; LastSkippedCount = 0;
            _viewport?.Begin();
            if (visualsOnly && _viewport != null && _viewport.IsOffscreen) return;
            // Updating a section can add/remove bindings. Keep a stable snapshot
            // for this pass, allocating a new one only when registrations change.
            var updates = _updateSnapshot ?? (_updateSnapshot = _updates.ToArray());
            using (RetainedPropertyDefaults.BeginEvaluation(Model.Shader))
                foreach (var binding in updates)
                {
                    if (visualsOnly && (binding.VisibilityAnchor == null || !binding.Deferred)) continue;
                    if (binding.VisibilityAnchor != null && _viewport != null && !_viewport.Includes(
                        binding.ClipAnchor ?? (binding.ClipAnchor = RetainedViewport.Anchor(binding.VisibilityAnchor))))
                    { binding.Deferred = true; LastSkippedCount++; continue; }
                    if (!AncestorsDisplayed(binding.Element) || (include != null && !include(binding.Element)))
                    { if (binding.VisibilityAnchor != null) binding.Deferred = true; continue; }
                    binding.Update(); binding.Deferred = false; LastSynchronizeCount++;
                }
        }
        // Check ancestors, not the element itself: a hidden conditional field must
        // still be able to show itself again. Inline display reflects foldout changes
        // immediately, before UI Toolkit's next layout pass.
        internal static bool AncestorsDisplayed(VisualElement element)
        {
            for (var parent = element.parent; parent != null; parent = parent.parent)
                if (parent.style.display == DisplayStyle.None) return false;
            return true;
        }
        internal void Track(VisualElement element, Action update) => TrackCore(element, update, null);
        internal void TrackVisible(VisualElement element, Action update, VisualElement anchor = null) => TrackCore(element, update, anchor ?? element);
        private void TrackCore(VisualElement element, Action update, VisualElement anchor)
        {
            var binding = new Binding { Element = element, Update = update, VisibilityAnchor = anchor };
            _updates.Add(binding);
            _updateSnapshot = null;
            element.RegisterCallback<DetachFromPanelEvent>(e => {
                if (e.target != element) return;
                _updates.Remove(binding); binding.Tracked = false; _updateSnapshot = null;
            });
            element.RegisterCallback<AttachToPanelEvent>(e => {
                if (e.target != element) return;
                binding.ClipAnchor = null;
                if (!binding.Tracked) { _updates.Add(binding); binding.Tracked = true; _updateSnapshot = null; }
                update();
            });
            update();
        }
        internal static bool CanRenderProperty(ShaderProperty property)
        {
            if (property?.MaterialProperty == null || property.MyShader == null || property.ShaderPropertyIndex < 0
                || property.ShaderPropertyIndex >= property.MyShader.GetPropertyCount()) return false;
            var attributes = property.MyShader.GetPropertyAttributes(property.ShaderPropertyIndex).Select(a => new DrawerAttribute(a)).ToArray();
            return !IsLegacyStencilStatus(property, attributes);
        }
        private bool HasAnimationKeyframes(ShaderProperty property)
        {
            foreach (var renderer in Model.Renderers)
            {
                if (property.HasAnimationKeyframes(renderer)) return true;
            }
            return false;
        }
        private static float LabelWidth(VisualElement row, RetainedMaterialBody body) =>
            Mathf.Max(40, body.worldBound.x + Mathf.Min(240, body.contentRect.width * .38f) - row.worldBound.x);

        internal static VisualElement Row(string label, out VisualElement value)
        {
            var row = new VisualElement(); row.AddToClassList("thry-property-row");
            var caption = new Label(label); caption.AddToClassList("thry-property-label"); row.Add(caption);
            value = new VisualElement(); value.AddToClassList("thry-property-value"); row.Add(value);
            row.RegisterCallback<GeometryChangedEvent>(e => {
                row.GetFirstAncestorOfType<MaterialInspectorView>()?.RequestRowBands();
                var body = row.GetFirstAncestorOfType<RetainedMaterialBody>(); if(body == null) return;
                float width = LabelWidth(row, body);
                var currentLabel = row.Q(className: "thry-property-label");
                if(currentLabel == null) return;
                // The texture square and picker share the label column, so a texture
                // caption may extend past it before the value column's asset name does.
                if(row.ClassListContains("thry-texture-heading-row"))
                { if(Mathf.Abs(currentLabel.resolvedStyle.minWidth.value-width)>.5f) currentLabel.style.minWidth=width; }
                else if(Mathf.Abs(currentLabel.resolvedStyle.width-width)>.5f) currentLabel.style.width=width;
            });
            return row;
        }

        private string CompactText(string key, string fallback) => RetainedText.Get(Model.Shader, "compact_" + key, fallback);

        private static float Measure(Label label, string text) => Mathf.Ceil(label.MeasureTextSize(text, 0,
            VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).x);

        // Allow the compact groups to borrow space from the value column at deep
        // indentation. Keep a common starting point for the controls in each group.
        private string ColumnCaption(bool glitter) => glitter
            ? CompactText("randomize", "Randomize") : CompactText("normal_view", "Normal View");

        internal VisualElement SectionField(ShaderProperty property)
        {
            string id = property.MaterialProperty?.name;
            if (id == "_AudioLinkHelp" && property.Parent?.MaterialProperty?.name == "m_start_audioLink")
                return AudioLinkHint(property);
            if (id == "_ContinuousDissolveSpeed") return CycleSpeed(property);
            string caption = id switch
            {
                "_AudioLinkAnimToggle" => CompactText("effects_active", "Effects Active"),
                "_VisibilityVRCRegular" or "_LookAtVisibilityVRCRegular" => ColumnCaption(false),
                "_GlitterFrequency" => CompactText("density", "Density"),
                "_GlitterSize" => RetainedText.Get(Model.Shader, "range_size", "Size"),
                "_GlitterFullCoverage" => CompactText("overlap", "Overlap"),
                _ => null
            };
            bool bands = id == "_AudioLinkBandOverrideSliders" &&
                property.Parent?.MaterialProperty?.name == "s_start_AudioLinkBandOverrides";
            if ((bands || (id != null && id.StartsWith("_DistortionGerstnerWave", StringComparison.Ordinal) &&
                property.Parent?.MaterialProperty?.name == "ss_start" + id)) && CanRenderProperty(property))
            {
                var vector = property.MyShader.GetPropertyAttributes(property.ShaderPropertyIndex)
                    .Select(a => new DrawerAttribute(a)).FirstOrDefault(a => a.Name == "VectorToSliders");
                if (vector?.Args.Length == 12) return SectionSliders(property, vector.Args, bands);
            }
            var field = BuildField(property, inline: id == "_ContinuousDissolveWave", captionOverride: caption);
            if (id == "_AudioLinkAnimToggle" || property.Parent?.MaterialProperty?.name == "s_start_Smoothing")
                field.AddToClassList("thry-audio-control");
            if (id == "_ContinuousDissolveBlend")
                field.RegisterCallback<GeometryChangedEvent>(_ => field.EnableInClassList("thry-blend-small", field.contentRect.width < 195));
            bool glitter = property.Parent?.MaterialProperty?.name == "s_start_GlitterPositionSize";
            if (glitter || id is "_VisibilityVRCRegular" or "_LookAtVisibilityVRCRegular" or
                "_VisibilityVRCCameraScreenshot" or "_LookAtVisibilityVRCCameraScreenshot")
            {
                var label = field.Q<Label>(className: "thry-property-label");
                if (label == null) return field;
                if (id == "_GlitterFullCoverage")
                    label.tooltip = CompactText("overlap_cost", "Allow glitter to overlap. This costs more to render.");
                // The range is already two lines high. Wrap its caption before
                // either number loses room for the decimal part.
                bool range = id == "_GlitterMinMaxSize";
                if (range) label.style.whiteSpace = WhiteSpace.Normal;
                string common = ColumnCaption(glitter);
                field.RegisterCallback<GeometryChangedEvent>(_ =>
                {
                    float needed = Mathf.Max(Measure(label, common), Measure(label, label.text)) + 10;
                    float reserve = range ? 112 : glitter && id != "_GlitterFullCoverage" ? 94 : 22;
                    label.style.minWidth = Mathf.Clamp(needed, 0, Mathf.Max(0, field.contentRect.width - reserve));
                });
            }
            return field;
        }

        internal bool TryAddPair(VisualElement parent, ShaderProperty first, ShaderProperty second)
        {
            string id = first.MaterialProperty?.name;
            string next = second.MaterialProperty?.name;
            if (id == null || next == null) return false;
            if (id.Contains("Min")) return TryAddMinMax(parent, first, second);
            bool glitter = id == "_GlitterRandomLocation" && next == "_GlitterRandomSize";
            bool mirror = id == "_LookAtVisibilityVRCMirrorVR" || id == "_VisibilityVRCMirrorVR";
            bool camera = id == "_LookAtVisibilityVRCCameraVR" || id == "_VisibilityVRCCameraVR";
            if (!glitter && ((!mirror && !camera) || next != id.Substring(0, id.Length - 2) + "Desktop")) return false;
            bool IsToggle(ShaderProperty p) => CanRenderProperty(p) &&
                p.MyShader.GetPropertyAttributes(p.ShaderPropertyIndex).Any(a => a.Contains("Toggle"));
            if (!IsToggle(first) || !IsToggle(second)) return false;
            // The Mirror/Camera panel already has a header for each view. LookAt
            // lists the same flags directly, so there the row identifies the view.
            string title = glitter ? ColumnCaption(true) :
                id.StartsWith("_Visibility", StringComparison.Ordinal) ? CompactText("platform", "Platform") :
                mirror ? CompactText("mirror", "Mirror") : RetainedText.Get(Model.Shader, "range_camera", "Camera");
            return AddPair(parent, first, second, title,
                glitter ? CompactText("position", "Position") : "VR",
                glitter ? RetainedText.Get(Model.Shader, "range_size", "Size") : CompactText("desktop", "Desktop"),
                first.UnmarkedLabel, second.UnmarkedLabel, toggles: true);
        }

        // Keep both real drawers. Min and Max are independent, sometimes even inverted
        // (e.g. alpha at the near and far distances). Never order or clamp them together.
        private bool TryAddMinMax(VisualElement parent, ShaderProperty min, ShaderProperty max)
        {
            string id = min.MaterialProperty?.name;
            // Glitter's upper brightness property predates the Min/Max naming convention.
            string upper = id == "_GlitterMinBrightness" || id == "_GlitterLinearMinBrightness"
                ? id.Replace("MinBrightness", "Brightness") : id.Replace("Min", "Max");
            if (max.MaterialProperty.name != upper) return false;
            var type = min.MaterialProperty.GetPropertyType();
            bool sliders = type == UnityEngine.Rendering.ShaderPropertyType.Range;
            if ((!sliders && type != UnityEngine.Rendering.ShaderPropertyType.Float) ||
                max.MaterialProperty.GetPropertyType() != type) return false;
            bool Plain(ShaderProperty p) => CanRenderProperty(p) && p.MyShader.GetPropertyAttributes(p.ShaderPropertyIndex).Length == 0 &&
                p.Options.reference_property == null && p.Options.reference_properties == null;
            if (!Plain(min) || !Plain(max)) return false;

            string lowName = min.MaterialProperty.displayName, highName = max.MaterialProperty.displayName;
            ShaderEditor.SplitOptionsFromDisplayName(ref lowName);
            ShaderEditor.SplitOptionsFromDisplayName(ref highName);
            if (lowName.Replace("Minimum", "Maximum").Replace("Min", "Max") != highName) return false;
            string title = lowName switch
            {
                "Emissive Blink Min" => "Emission",
                "Glitter Min Brightness" => "Brightness",
                "Minimum Frequency in Hz" => "Frequency (Hz)",
                _ when lowName.StartsWith("Min ", StringComparison.Ordinal) => lowName.Substring(4),
                _ when lowName.EndsWith(" Min", StringComparison.Ordinal) => lowName.Substring(0, lowName.Length - 4),
                _ => null
            };
            if (string.IsNullOrEmpty(title)) return false;
            string Text(string key, string fallback) => RetainedText.Get(Model.Shader, "range_" + key, fallback);
            bool translated = min.UnmarkedLabel != lowName || max.UnmarkedLabel != highName;
            string titleKey = title.Replace(" (Hz)", "").Replace(' ', '_').ToLowerInvariant();
            title = Text(titleKey, translated ? null : title);
            string low = Text("min", translated ? null : "Min"), high = Text("max", translated ? null : "Max");
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(low) || string.IsNullOrEmpty(high)) return false;
            bool blink = !translated && lowName == "Emissive Blink Min";
            string lowFull = blink ? "Min emission" : min.UnmarkedLabel;
            string highFull = blink ? "Max emission" : max.UnmarkedLabel;
            return AddPair(parent, min, max, title, low, high, lowFull, highFull, sliders: sliders);
        }

        private bool AddPair(VisualElement parent, ShaderProperty left, ShaderProperty right, string title,
            string low, string high, string lowFull, string highFull, bool sliders = false, bool toggles = false)
        {
            var pair = Row(title, out var values);
            pair.name = (toggles ? "toggles-" : "min-max-") + left.MaterialProperty.name;
            pair.AddToClassList("thry-field-pair");
            if (toggles) pair.AddToClassList("thry-toggle-pair");
            var heading = pair.Q<Label>(className: "thry-property-label");
            var a = BuildField(left, captionOverride: lowFull);
            var b = BuildField(right, captionOverride: highFull);
            if (toggles) a.AddToClassList("thry-pair-first");
            values.Add(a);
            values.Add(b);
            var first = a.Q<Label>(className: "thry-property-label");
            var second = b.Q<Label>(className: "thry-property-label");
            b.AddToClassList("thry-component-spaced");

            string columnCaption = toggles ? ColumnCaption(left.MaterialProperty.name == "_GlitterRandomLocation") : null;
            // The animation letter and mixed-selection badge can appear without
            // resizing the inspector. Reserve their live padding before pairing.
            float Extra(Label label) => label.style.paddingLeft.value.value + label.style.paddingRight.value.value;
            float Prefix(Label label, string text) => Measure(label, text) + label.style.paddingLeft.value.value +
                Mathf.Max(label.style.paddingRight.value.value, label.resolvedStyle.paddingRight) + 3;
            bool paired = false, bothVisible = false;
            bool BothVisible() => a.style.display != DisplayStyle.None && b.style.display != DisplayStyle.None;
            float firstExtra = 0, secondExtra = 0;
            void Layout()
            {
                var body = pair.GetFirstAncestorOfType<RetainedMaterialBody>();
                if (body == null || pair.contentRect.width <= 0) return;
                firstExtra = Extra(first);
                secondExtra = Extra(second);
                float column = LabelWidth(pair, body);
                float leftLabel = Prefix(first, low), rightLabel = Prefix(second, high);
                float prefix = Mathf.Max(leftLabel, rightLabel);
                float number = Mathf.Max(50, Measure(first, "-0.125") + 16);
                // The theme reserves 54 points for a slider's input and 14 for its
                // margins. Leave at least another input's width for the actual track.
                float control = sliders ? Mathf.Max(54, number) + 14 + 54 : number;
                bothVisible = BothVisible();
                float titleWidth = Measure(heading, title) + 8;
                if (toggles) column = Mathf.Max(column, Mathf.Max(titleWidth, Measure(heading, columnCaption) + 10));
                float room = pair.contentRect.width - column - 4;
                // Let the shorter caption (often VR) give space to the longer one.
                const float checkWidth = 19;
                paired = bothVisible && column >= titleWidth && room >=
                    (toggles ? leftLabel + rightLabel + 2 * checkWidth : 2 * (prefix + control));
                if (toggles)
                {
                    heading.style.minWidth = column;
                    a.style.flexBasis = paired ? new StyleLength(Mathf.Clamp(room * .5f,
                        leftLabel + checkWidth, room - rightLabel - checkWidth)) : StyleKeyword.Null;
                    // Stacked labels must show the platform suffix, even in a narrow inspector.
                    float stacked = Mathf.Max(pair.contentRect.width * (2f / 3f),
                        Mathf.Max(Measure(first, lowFull), Measure(second, highFull)) + 10);
                    first.style.minWidth = second.style.minWidth = paired ? StyleKeyword.Null :
                        new StyleLength(Mathf.Min(stacked, Mathf.Max(0, pair.contentRect.width - 22)));
                }
                heading.style.display = paired ? DisplayStyle.Flex : DisplayStyle.None;
                values.EnableInClassList("thry-components", paired);
                pair.EnableInClassList("thry-skip-band", !paired);
                void Apply(Label label, string shortName, string fullName)
                {
                    label.text = paired ? shortName : fullName;
                    label.parent.EnableInClassList("thry-skip-band", paired);
                    // The normal row alignment would push the second caption past its field.
                    if (!toggles) label.style.minWidth = label.style.maxWidth = paired ? new StyleLength(prefix) : StyleKeyword.Null;
                }
                Apply(first, low, lowFull);
                Apply(second, high, highFull);
            }
            pair.RegisterCallback<GeometryChangedEvent>(_ => Layout());
            first.RegisterCallback<GeometryChangedEvent>(_ => Layout());
            second.RegisterCallback<GeometryChangedEvent>(_ => Layout());
            Track(pair, () =>
            {
                if (bothVisible != BothVisible() || Extra(first) != firstExtra || Extra(second) != secondExtra ||
                    paired && (first.text != low || second.text != high)) Layout();
            });
            parent.Add(pair);
            return true;
        }

        internal VisualElement Field(ShaderProperty property, bool inline = false, bool chip = false)
            => BuildField(property, inline, chip);

        internal VisualElement BuildField(ShaderProperty property, bool inline = false, bool chip = false,
            string captionOverride = null, Action<VisualElement> customInput = null,
            IReadOnlyList<KeyValuePair<ShaderProperty, string>> related = null, bool indicators = true)
        {
            // Must run before the property or its attributes are read.
            if (!CanRenderProperty(property))
            {
                var hidden = new VisualElement { name = "property-" + property?.MaterialProperty?.name, userData = property };
                hidden.AddToClassList("thry-property");
                hidden.style.display = DisplayStyle.None;
                return hidden;
            }
            var attributes = property.MyShader.GetPropertyAttributes(property.ShaderPropertyIndex).Select(a => new DrawerAttribute(a)).ToArray();
            var root = new VisualElement { name = "property-" + property.MaterialProperty.name, userData = property, tooltip = property.TooltipText };
            root.AddToClassList("thry-property");
            if (property.IsRetainedProjection) Track(root, () => property.RefreshRetainedProjection(Model.Renderers));
            BindProperty(root, property);
            DecorateMultiMaterialProperty(root, property);
            if (indicators)
            {
                DecorateAnimation(root, property, inline);
                DecoratePreset(root, property);
            }
            Decorators(root,property,attributes);
            Track(root, () => {
                root.style.display = property.RetainedVisible ? DisplayStyle.Flex : DisplayStyle.None;
            });
            TrackVisible(root, () => {
                // Texture references have their own lock/animation state. Keep their
                // container interactive and gate only the texture's actual controls.
                root.SetEnabled(property is ShaderTextureProperty ? property.Options.condition_enable == null || property.Options.condition_enable.Test() : Model.CanEdit(property));
                root.EnableInClassList("thry-animated", property.IsAnimated);
                // While animating, a red edge marks properties the clip keys.
                root.EnableInClassList("thry-animation-keyframed", Model.Shader.IsInAnimationMode && HasAnimationKeyframes(property));
            });
            if(attributes.Any(a=>a.Name=="PoiBakeColorAdjust"||a.Name=="PoiBlackWhiteMeasure"||a.Name=="PoiBlackWhitePick"||a.Name=="PoiVolumeSetup"))return root;
            if (Presentation(root, property, attributes)) return root;
            var texture = property as ShaderTextureProperty;
            if (texture != null) { Texture(root, texture, attributes); return root; }
            VisualElement input;
            var row = Row(inline ? "" : RetainedText.PropertyCaption(property), out input);
            var label = row.Q<Label>(className: "thry-property-label");
            string lastCaption = null, lastTooltip = null, lastNote = null, lastInlineTooltip = root.tooltip;
            TrackVisible(label, () => {
                string caption = RetainedMaterialBody.SectionCaption(property);
                string tooltip = property.TooltipText, note = property.Note;
                if (caption == lastCaption && tooltip == lastTooltip && note == lastNote) return;
                int separator = caption.IndexOf('|');
                string text = separator < 0 ? caption : caption.Substring(0, separator);
                label.text = inline ? "" : captionOverride ?? text;
                label.tooltip = RetainedMaterialBody.Hover(caption, tooltip, note);
                // Inline controls have no visible caption; keep any tooltip a caller set instead.
                if (inline && root.tooltip == lastInlineTooltip) root.tooltip = lastInlineTooltip = RetainedMaterialBody.Hover(text, tooltip, note);
                lastCaption = caption; lastTooltip = tooltip; lastNote = note;
            }, row);
            if (!inline) ChangedPropertyIndicator(row, label, property, related);
            if (inline) row.AddToClassList("thry-inline");
            root.Add(row);
            if (customInput != null) { customInput(input); return root; }
            if (!inline && property.Options.reference_property != null)
            {
                foreach (var reference in ScopedReferences(property, property.Options.reference_property))
                { input.AddToClassList("thry-with-reference"); input.Add(Field(reference, true, true)); }
            }
            var maskSources = attributes.FirstOrDefault(a => a.Name == "ThryMaskSources");
            if (maskSources != null) { MaskSources(input, property, maskSources); return root; }
            if (Special(input, property, attributes)) return root;
            var enumeration = attributes.FirstOrDefault(a => a.Name == "ThryWideEnum" || a.Name == "Enum" || a.Name == "KeywordEnum");
            if (enumeration != null)
            {
                Enumeration(input, property, enumeration, !inline, chip);
                if (property.MaterialProperty.name.Contains("ShiftColorSpace") && enumeration.Args.Contains("EvenLab"))
                {
                    var notice = new HelpBox(RetainedText.Get(Model.Shader, "evenlab_hue_hint",
                        "EvenLab is slower on performance than OKLab or HSV. It should be mainly used for Baking."), HelpBoxMessageType.Warning)
                        { name = "helpbox-" + property.MaterialProperty.name };
                    root.Add(notice);
                    TrackVisible(notice, () =>
                    {
                        var choice = property.MaterialProperty;
                        notice.style.display = !choice.hasMixedValue && choice.GetNumber() == 2 ? DisplayStyle.Flex : DisplayStyle.None;
                    }, root);
                }
                if (property.Options.button_help != null) EnumHelp(input, property, property.Options.button_help);
                if (input.Q(className: "thry-theme-chip") != null) root.AddToClassList("thry-theme-chip-host");
                if (input.Q(className: "thry-channel-chip") != null) root.AddToClassList("thry-channel-chip-host");
                return root;
            }
            if (attributes.Any(a => a.Name.Contains("Toggle"))) { Toggle(input, property); return root; }
            if (property.MaterialProperty.GetPropertyType() == UnityEngine.Rendering.ShaderPropertyType.Int)
            {
                var integerField = new IntegerField(); Bind(integerField, property, p => p.intValue, (p, v) => p.intValue = v); input.Add(integerField); return root;
            }
            switch (property.MaterialProperty.GetPropertyType())
            {
                case UnityEngine.Rendering.ShaderPropertyType.Color:
                    // ThryHDR changes only the picker, not the property's color-space flags or stored value.
                    var color = new ThryColorField { Format = Helpers.ThryColorFormat.ForProperty(property.MaterialProperty.GetPropertyFlags(), attributes.Any(a => a.Name == "ThryHDR")) };
                    Bind(color, property, p => p.colorValue, (p,v) => p.colorValue = v);
                    RetainedColorPicker.Attach(color, property, Model); input.Add(color);
                    // A color the shader lock keeps from changing stays at full strength so that it can still be read or eyedropped. Shows a "Lock" Icon instead of fading with the row.
                    TrackVisible(color, () =>
                    {
                        bool locked = Model.IsLockedOut(property);
                        color.Locked = locked;
                        root.EnableInClassList("thry-locked-color", locked);
                    });
                    break;
                case UnityEngine.Rendering.ShaderPropertyType.Vector:
                    var vector = attributes.FirstOrDefault(a => a.Name == "VectorLabel" || a.Name == "Vector2" || a.Name == "Vector3" || a.Name == "Vector31");
                    string[] labels = vector?.Name == "VectorLabel" ? vector.Args.Where(a => !a.Equals("link", StringComparison.OrdinalIgnoreCase)).ToArray() :
                        new[] { "X", "Y", "Z", "W" }.Take(vector?.Name == "Vector2" ? 2 : vector?.Name == "Vector3" ? 3 : 4).ToArray();
                    Vector(input, property, labels, 0, false, vector?.Args.Any(a => a.Equals("link", StringComparison.OrdinalIgnoreCase)) == true); break;
                case UnityEngine.Rendering.ShaderPropertyType.Range:
                    var power = attributes.FirstOrDefault(a => a.Name == "PowerSlider");
                    if (power != null && power.Args.Length > 0 && DrawerAttribute.Number(power.Args[0]) > 0)
                    { PowerRange(input, property, DrawerAttribute.Number(power.Args[0])); break; }
                    var slider = new Slider(property.MaterialProperty.rangeLimits.x, property.MaterialProperty.rangeLimits.y) { showInputField = true };
                    bool integer = attributes.Any(a => a.Name == "IntRange" || a.Name == "ThryIntRange");
                    bool inverted = attributes.Any(a => a.Name == "InvertedSlider");
                    if (integer && !inverted && !string.IsNullOrEmpty(property.Options.zero_label))
                    { LabeledZeroRange(input, property, property.Options.zero_label); break; }
                    if (integer)
                    {
                        var integerSlider = new SliderInt((int)property.MaterialProperty.rangeLimits.x, (int)property.MaterialProperty.rangeLimits.y) { showInputField = true };
                        DefaultTick(integerSlider, property, integerSlider.lowValue, integerSlider.highValue, inverted);
                        Bind(integerSlider, property, p => (int)(inverted ? -p.GetNumber() : p.GetNumber()), (p,v) => p.SetNumber(inverted ? -v : v));
                        input.Add(integerSlider); break;
                    }
                    DefaultTick(slider, property, slider.lowValue, slider.highValue, inverted);
                    Bind(slider, property, p => inverted ? -p.GetNumber() : p.GetNumber(), (p,v) => p.SetNumber((inverted ? -1 : 1) * (integer ? Mathf.Round(v) : v))); input.Add(slider); break;
                default:
                    var number = new FloatField(); Bind(number, property, p => p.GetNumber(), (p,v) => p.SetNumber(v)); input.Add(number); break;
            }
            return root;
        }
        // A theme index beside a color: a small dropdown captioned Theme, which adds the theme's color and number while one is picked.
        private void ThemeChip(DropdownField field, ShaderProperty property)
        {
            field.AddToClassList("thry-theme-chip");
            var input = field.Q(className: BasePopupField<string, string>.inputUssClassName);
            var caption = new Label { pickingMode = PickingMode.Ignore }; caption.AddToClassList("thry-theme-chip-caption");
            var swatch = new VisualElement { pickingMode = PickingMode.Ignore }; swatch.AddToClassList("thry-theme-chip-swatch");
            var tag = new Label { pickingMode = PickingMode.Ignore }; tag.AddToClassList("thry-theme-chip-tag");
            input.Insert(0, caption); input.Insert(1, swatch); input.Insert(2, tag);
            TrackVisible(swatch, () =>
            {
                string name = RetainedText.Get(Model.Shader, "theme", "Theme");
                if (caption.text != name) caption.text = name;
                bool mixed = property.MaterialProperty.hasMixedValue;
                int value = mixed ? -1 : (int)property.MaterialProperty.GetNumber();
                ShaderProperty theme = null;
                bool themed = value >= 1 && value <= 4 && Model.Shader.PropertyDictionary.TryGetValue("_GlobalThemeColor" + (value - 1), out theme) && theme.MaterialProperty != null;
                swatch.style.display = themed ? DisplayStyle.Flex : DisplayStyle.None;
                if (themed)
                {
                    var color = Helpers.ThryColorMath.Preview(theme.MaterialProperty.colorValue, RetainedColorPicker.Format(theme.MaterialProperty));
                    color.a = 1; swatch.style.backgroundColor = color;
                }
                string text = mixed ? "\u2014" : value <= 0 ? "" : value <= 4 ? (value - 1).ToString() : value <= 8 ? "CC " + (value - 5) : "AL " + (value - 9);
                field.EnableInClassList("thry-theme-assigned", text.Length > 0);
                if (tag.text != text) tag.text = text;
                tag.style.display = text.Length > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                string tooltip = mixed || value <= 0 ? RetainedText.Get(Model.Shader, "theme_off_help", "Use a color from Global Themes in place of this one.")
                    : string.Format(RetainedText.Get(Model.Shader, "theme_on_help", "{0} is used in place of this color."), field.value);
                if (field.tooltip != tooltip) field.tooltip = tooltip;
            }, field);
        }
        // An int slider whose number field shows a symbol or word for 0. The field takes the place of the
        // slider's own one, so it is laid out and styled the same.
        private void LabeledZeroRange(VisualElement input, ShaderProperty property, string zeroLabel)
        {
            var limits = property.MaterialProperty.rangeLimits;
            var slider = new SliderInt((int)limits.x, (int)limits.y);
            DefaultTick(slider, property, slider.lowValue, slider.highValue);
            Bind(slider, property, p => (int)p.GetNumber(), (p, v) => p.SetNumber(v));
            var number = new IntegerField { name = "labeled-number-" + property.MaterialProperty.name, formatString = "0;-0;'" + zeroLabel.Replace("'", "") + "'" };
            number.AddToClassList("unity-base-slider__text-field");
            slider.Add(number);
            BindProperty(number, property);
            TrackVisible(number, () => SynchronizeValue(number, (int)property.MaterialProperty.GetNumber(), property.MaterialProperty.hasMixedValue));
            number.RegisterValueChangedCallback(e => Model.EditSingleProperty(property, p => p.SetNumber(Mathf.Clamp(e.newValue, limits.x, limits.y))));
            input.Add(slider);
        }
        internal static float PowerValue(float value, float power) => Mathf.Sign(value) * Mathf.Pow(Mathf.Abs(value), power);
        // Put the tick behind the handle so the default position looks like an ordinary slider.
        // Only the track is decorated. The number field, label dragger and hit testing stay native.
        static void DefaultTick(VisualElement slider, ShaderProperty property, float low, float high,
            bool inverted = false, float power = 1, int component = -1)
        {
            if (!Config.Instance.showStarNextToNonDefaultProperties) return;
            float value;
            switch (property.PropertyDefaultValue)
            {
                case float f: value = f; break;
                case int i: value = i; break;
                case Vector4 v when component >= 0 && component < 4: value = v[component]; break;
                default: return;
            }
            if (inverted) value = -value;
            if (power != 1) value = PowerValue(value, 1 / power);
            float fraction = (value - low) / (high - low);
            if (!(fraction >= 0 && fraction <= 1)) return;
            var track = slider.Q(className: "unity-base-slider__tracker");
            var handle = slider.Q(className: "unity-base-slider__dragger");
            if (track == null || handle == null) return;
            var tick = new VisualElement { pickingMode = PickingMode.Ignore };
            tick.AddToClassList("thry-slider-default");
            tick.style.left = Length.Percent(100 * fraction);
            track.Add(tick);
            // Unity maps the limits to the handle's centre, half a handle in from each end.
            handle.RegisterCallback<GeometryChangedEvent>(e =>
                tick.style.marginLeft = (.5f - fraction) * e.newRect.width);
        }
        private void PowerRange(VisualElement input, ShaderProperty property, float power)
        {
            var limits = property.MaterialProperty.rangeLimits;
            float low = PowerValue(limits.x, 1 / power), high = PowerValue(limits.y, 1 / power);
            var slider = new Slider(low, high) { name = "power-slider-" + property.MaterialProperty.name };
            DefaultTick(slider, property, low, high, power: power);
            BindProperty(slider, property);
            var number = new FloatField(); input.style.flexDirection = FlexDirection.Row;
            slider.style.flexGrow = 1; number.style.width = 52; number.style.flexGrow = 0;
            input.Add(slider); input.Add(number);
            TrackVisible(slider, () => { SynchronizeValue(slider, PowerValue(property.MaterialProperty.GetNumber(), 1 / power), property.MaterialProperty.hasMixedValue); });
            slider.RegisterValueChangedCallback(e => Model.Number(property, Mathf.Clamp(PowerValue(e.newValue, power), limits.x, limits.y)));
            Bind(number, property, p => p.GetNumber(), (p,v) => p.SetNumber(Mathf.Clamp(v, limits.x, limits.y)));
        }
        // SetValueWithoutNotify still invalidates paint and updates slider text/geometry
        // in Unity. Leave unchanged controls alone while another value is being dragged.
        internal static void SynchronizeValue<T>(BaseField<T> field, T value, bool mixed)
        {
            bool changed = !EqualityComparer<T>.Default.Equals(field.value, value) || field.showMixedValue != mixed;
            // Popup fields clear their value while mixed. Clear that state before
            // restoring a concrete value, so the first refresh is already correct.
            field.showMixedValue = mixed;
            if (changed) RefreshValue(field, value, mixed);
            // Checked on every refresh: replacing a dropdown's choices also rewrites its text.
            if (mixed) NameMixedDropdown(field);
        }
        static void RefreshValue<T>(BaseField<T> field, T value, bool mixed)
        {
            field.SetValueWithoutNotify(value);
            // A focused text field refuses the mixed state, so leave it alone.
            if (HasFocus(field)) return;
            // Number, slider and popup fields write the new value's text over the mixed dash, so put the dash back.
            if (mixed) { field.showMixedValue = false; field.showMixedValue = true; }
            // Unity 2022.3 sliders hide their handle while mixed but leave the number in their own input box.
            var sliderInput = field.ClassListContains(BaseSlider<float>.ussClassName) ? field.Q<TextField>(className: BaseSlider<float>.textFieldClassName) : null;
            if (sliderInput != null) { sliderInput.showMixedValue = false; sliderInput.showMixedValue = mixed; }
        }
        internal static string MixedDropdownText => RetainedText.Get("dropdown_mixed_values", "Multiple Values");
        static void NameMixedDropdown(VisualElement field)
        {
            if (!field.ClassListContains(BasePopupField<string, string>.ussClassName)) return;
            var text = field.Q<TextElement>(className: BasePopupField<string, string>.textUssClassName);
            string caption = MixedDropdownText;
            // Without notify: a ChangeEvent from the caption would bubble to the dropdown's own value callbacks.
            if (text != null && text.text != caption) ((INotifyValueChanged<string>)text).SetValueWithoutNotify(caption);
        }
        static bool HasFocus(VisualElement field)
        {
            var focused = field.focusController?.focusedElement as VisualElement;
            return focused != null && (focused == field || field.Contains(focused));
        }
        internal void Bind<T>(BaseField<T> field, ShaderProperty property, Func<MaterialProperty,T> read, Action<MaterialProperty,T> write)
        {
            BindProperty(field, property);
            field.AddToClassList("thry-input"); field.name = "value-" + property.MaterialProperty.name;
            TrackVisible(field, () => { SynchronizeValue(field, read(property.MaterialProperty), property.MaterialProperty.hasMixedValue); });
            field.RegisterValueChangedCallback(e => Model.EditSingleProperty(property, p => write(p, e.newValue)));
            var numeric = field as IValueField<T>;
            if (numeric != null)
            {
                bool attached = false;
                field.RegisterCallback<AttachToPanelEvent>(e =>
                {
                    if (attached) return;
                    var row = field.GetFirstAncestorOfType<VisualElement>();
                    while (row != null && !row.ClassListContains("thry-property-row")) row = row.parent;
                    if (row == null || row.ClassListContains("thry-inline")) return;
                    var caption = row.Q<Label>(className: "thry-property-label");
                    if (caption == null) return;
                    attached = true;
                    caption.focusable = true;
                    caption.AddToClassList(BaseField<T>.labelDraggerVariantUssClassName);
                    caption.RegisterCallback<PointerDownEvent>(pointer =>
                    {
                        if (pointer.button != 0) return;
                        if (!field.enabledInHierarchy || !Model.CanEdit(property))
                        { pointer.StopImmediatePropagation(); return; }
                        caption.Focus();
                    });
                    // Native dragging supplies sensitivity, Alt/Shift modifiers, range
                    // clamping, capture and Escape cancellation through the bound field.
                    var dragger = new FieldMouseDragger<T>(new MaterialNumericDrag<T>(numeric, property, read, write, Model));
                    dragger.SetDragZone(caption);
                });
            }
        }
        private sealed class MaterialNumericDrag<T> : IValueField<T>
        {
            private readonly IValueField<T> _field;
            private readonly ShaderProperty _property;
            private readonly Func<MaterialProperty,T> _read;
            private readonly Action<MaterialProperty,T> _write;
            private readonly RetainedMaterialModel _model;
            private readonly Dictionary<Material,(Shader Shader,T Value)> _originals = new Dictionary<Material,(Shader,T)>();
            private bool _dragging;

            internal MaterialNumericDrag(IValueField<T> field,ShaderProperty property,Func<MaterialProperty,T> read,Action<MaterialProperty,T> write,RetainedMaterialModel model)
            { _field=field; _property=property; _read=read; _write=write; _model=model; }

            public T value
            {
                get => _field.value;
                set
                {
                    // FieldMouseDragger assigns its single startValue only on Escape.
                    // That scalar cannot restore a mixed selection; use each owner's snapshot.
                    if (!_dragging) { _field.value=value; return; }
                    _model.EditSingleProperty(_property,p=>
                    {
                        var material=p.targets.OfType<Material>().FirstOrDefault();
                        if(material!=null && _originals.TryGetValue(material,out var original) && SectionLock.GetSourceShader(material.shader)==original.Shader)
                            _write(p,original.Value);
                    },true);
                }
            }
            public void StartDragging()
            {
                _originals.Clear();
                foreach(var material in _property.MaterialProperty.targets.OfType<Material>().Where(m=>m!=null && _model.Shader.Materials.Contains(m)))
                {
                    var property=MaterialEditor.GetMaterialProperty(new UnityEngine.Object[]{material},_property.MaterialProperty.name);
                    _originals[material]=(SectionLock.GetSourceShader(material.shader),_read(property));
                }
                _dragging=true; _field.StartDragging();
            }
            public void ApplyInputDeviceDelta(Vector3 delta,DeltaSpeed speed,T startValue) => _field.ApplyInputDeviceDelta(delta,speed,startValue);
            public void StopDragging() { _field.StopDragging(); _dragging=false; _originals.Clear(); }
        }
        private void ChangedPropertyIndicator(VisualElement row, Label caption, ShaderProperty property, IReadOnlyList<KeyValuePair<ShaderProperty, string>> related = null)
        {
            // Keep indicators beside TextElements; children suppress their text rendering.
            caption.AddToClassList("thry-caption-has-changed-indicator");
            var dot = new VisualElement { name = "changed-property-" + property.MaterialProperty.name };
            dot.AddToClassList("thry-property-changed-dot"); row.Add(dot);
            dot.RegisterCallback<TooltipEvent>(e => { e.tooltip = ChangedDetails(property, related); e.rect = dot.worldBound; e.StopImmediatePropagation(); });
            bool relatedChanged = false;
            Action position = () =>
            {
                if (dot.style.display == DisplayStyle.None || caption.panel == null || caption.contentRect.width <= 0) return;
                Rect bounds = caption.ChangeCoordinatesTo(row, caption.contentRect);
                float measured = caption.MeasureTextSize(caption.text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).x;
                if (float.IsNaN(measured) || float.IsNaN(bounds.x)) return;
                dot.style.left = bounds.x + Mathf.Min(measured, bounds.width) + 4;
                dot.style.top = bounds.center.y - 2.5f;
            };
            caption.RegisterCallback<GeometryChangedEvent>(e => position());
            row.RegisterCallback<GeometryChangedEvent>(e => position());
            TrackVisible(dot, () =>
            {
                bool show = false;
                if (Config.Instance.showStarNextToNonDefaultProperties)
                {
                    if (related != null && !Model.DeferSummaryRefresh) relatedChanged = RetainedPropertyDefaults.HasChangedSection(Model.Shader, related);
                    show = relatedChanged || RetainedMaterialBody.HasChangedValue(property) || RetainedMaterialBody.HasChangedTextureTransform(property);
                }
                dot.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                dot.style.backgroundColor = caption.resolvedStyle.color;
                position();
            }, row);
        }
        private string ChangedDetails(ShaderProperty property, IReadOnlyList<KeyValuePair<ShaderProperty, string>> related)
        {
            string details = RetainedValueDetails.Describe(property);
            var changed = (related ?? Array.Empty<KeyValuePair<ShaderProperty, string>>()).Select(r => r.Key)
                .Where(r => RetainedMaterialBody.HasChangedValue(r) || RetainedMaterialBody.HasChangedTextureTransform(r))
                .Select(r => RetainedText.PropertyCaption(r).Split('|')[0].Trim()).Where(c => c.Length > 0).Distinct().ToArray();
            if (changed.Length == 0) return details;
            bool own = RetainedMaterialBody.HasChangedValue(property) || RetainedMaterialBody.HasChangedTextureTransform(property);
            return RetainedMaterialBody.Hover(own ? details : null,
                RetainedText.Get(Model.Shader, "changed_options", "Changed options") + ": " + string.Join(", ", changed));
        }
        internal void Toggle(VisualElement parent, ShaderProperty property)
        {
            var toggle = new Toggle(); MixedDash(toggle); Bind(toggle, property, p => Mathf.Abs(p.GetNumber()) > .001f, (p,v) => p.SetNumber(v ? 1 : 0)); TrackVisible(toggle,()=>toggle.SetEnabled(Model.CanEdit(property))); parent.Add(toggle);
        }
        // Property checkboxes replace Unity's checkmark art, which also hides Unity's mixed-value dash.
        // This dash is shown only while Unity marks the checkmark as mixed.
        internal static void MixedDash(Toggle toggle)
        {
            toggle.AddToClassList("thry-toggle-dash");
            var dash = new VisualElement { pickingMode = PickingMode.Ignore }; dash.AddToClassList("thry-toggle-mixed-dash");
            toggle.Q(className: UnityEngine.UIElements.Toggle.checkmarkUssClassName).Add(dash);
        }
        internal void Vector(VisualElement parent, ShaderProperty property, string[] labels, int start = 0, bool texture = false, bool link = false)
        {
            var vector = new VisualElement(); vector.AddToClassList("thry-components"); parent.Add(vector);
            BindProperty(vector, property);
            bool linked = false;
            var linkBaselines = new Dictionary<Material, Vector4>();
            Toggle linkToggle = null;
            if (link)
            {
                string key = "vector-link:" + property.MaterialProperty.name + ":" + start + ":" + labels.Length + ":" + texture;
                linked = RetainedUiState.Get(SectionLock.GetSourceShader(property.MyShader).name, key);
                linkToggle = new Toggle { name = "vector-link-" + property.MaterialProperty.name, value = linked, focusable = true, tabIndex = 0 };
                linkToggle.AddToClassList("thry-vector-link");
                var icon = new Image { scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
                icon.AddToClassList("thry-vector-link-icon"); linkToggle.Add(icon);
                Action synchronizeLink = () =>
                {
                    linkToggle.EnableInClassList("thry-vector-linked", linked);
                    vector.EnableInClassList("thry-vector-components-linked", linked);
                    icon.image = Resources.Load<Texture2D>(linked ? "thryEditor_vectorLinkRatio" : "thryEditor_vectorLinkOff");
                    linkToggle.tooltip = linked ? "Linked: changing any component preserves each material's proportions. Zero values without a ratio use the same change on each axis. Click to edit independently."
                        : "Independent: edit each component separately. Click to link proportions.";
                };
                linkToggle.RegisterValueChangedCallback(e =>
                {
                    linked = e.newValue; linkBaselines.Clear();
                    RetainedUiState.Set(SectionLock.GetSourceShader(property.MyShader).name, key, linked); synchronizeLink();
                });
                synchronizeLink();
                TrackVisible(linkToggle, () => { linkToggle.SetEnabled(Model.CanEdit(property)); icon.tintColor = EditorGUIUtility.isProSkin ? Color.white : new Color(.35f, .35f, .35f); });
            }
            for (int i = 0; i < labels.Length; i++)
            {
                int index = start + i; var field = new FloatField(labels[i]); field.AddToClassList("thry-component"); field.name = "component-" + index;
                if (labels[i] == "X" || labels[i] == "Y" || labels[i] == "Z" || labels[i] == "W") field.AddToClassList("thry-component-axis");
                if (i > 0) field.AddToClassList("thry-component-spaced");
                TrackVisible(field, () => {
                    var p = property.MaterialProperty; var v = texture ? p.textureScaleAndOffset : p.vectorValue;
                    bool mixed = p.targets.Length > 1 && p.targets.OfType<Material>().Where(m => m.HasProperty(p.name)).Select(m => texture ? new Vector4(m.GetTextureScale(p.name).x, m.GetTextureScale(p.name).y, m.GetTextureOffset(p.name).x, m.GetTextureOffset(p.name).y)[index] : m.GetVector(p.name)[index]).Distinct().Skip(1).Any();
                    SynchronizeValue(field, v[index], mixed);
                });
                var gesture = new RetainedPropertyGesture(Model, property);
                var originalBaselines = new Dictionary<Material, Vector4>();
                gesture.Attach(field, () => linked ? ((1 << labels.Length) - 1) << start : 1 << index, texture,
                    () => { linkBaselines.Clear(); foreach (var entry in originalBaselines) linkBaselines[entry.Key] = entry.Value; },
                    () => { originalBaselines.Clear(); foreach (var entry in linkBaselines) originalBaselines[entry.Key] = entry.Value; });
                field.RegisterValueChangedCallback(e => {
                    if (gesture.Cancelling) return;
                    if (!linked) Model.VectorComponent(property, index, e.newValue, texture);
                    else Model.Edit(property, p =>
                    {
                        var value = texture ? p.textureScaleAndOffset : p.vectorValue;
                        var owner = p.targets.OfType<Material>().FirstOrDefault();
                        var baseline = value;
                        bool allZero = true;
                        for (int j = start; j < start + labels.Length; j++) allZero &= Mathf.Abs(value[j]) <= .000001f;
                        // Keep the last nonzero shape when a uniform scale passes through zero.
                        // A partially zero or externally edited vector uses its current shape.
                        if (allZero && owner != null && linkBaselines.TryGetValue(owner, out var previous)) baseline = previous;
                        double denominator = baseline[index];
                        bool ratio = Math.Abs(denominator) > .000001d;
                        var result = value;
                        for (int j = start; j < start + labels.Length; j++)
                        {
                            double component = ratio ? baseline[j] * (double)e.newValue / denominator : value[j] + (double)e.newValue - value[index];
                            if (double.IsNaN(component) || double.IsInfinity(component) || Math.Abs(component) > float.MaxValue) return;
                            result[j] = (float)component;
                        }
                        result[index] = e.newValue;
                        if (owner != null)
                        {
                            bool nonzero = false;
                            for (int j = start; j < start + labels.Length; j++) nonzero |= Mathf.Abs(result[j]) > .000001f;
                            linkBaselines[owner] = nonzero ? result : baseline;
                        }
                        if (texture) p.textureScaleAndOffset = result; else p.vectorValue = result;
                    }, true);
                }); vector.Add(field);
            }
            if (linkToggle != null) vector.Add(linkToggle);
        }
        internal static bool ButtonsFit(IReadOnlyList<string> names, int most = 4) => names.Count >= 2 && names.Count <= most && names.Sum(n => n.Length) <= 22;
        internal void Enumeration(VisualElement parent, ShaderProperty property, DrawerAttribute attribute, bool buttons = false, bool chip = false)
        {
            string[] names; float[] values;
            // ThryWideEnum also accepts (enumType, unusedInteger). Do not confuse
            // it with the equally valid one-choice (label, value) overload.
            Type enumType = null;
            if (attribute.Args.Length == 1 || (attribute.Name == "ThryWideEnum" && attribute.Args.Length == 2))
                enumType = ResolveEnumType(attribute.Args[0]);
            if (attribute.Name == "KeywordEnum") { names = attribute.Args; values = Enumerable.Range(0,names.Length).Select(i=>(float)i).ToArray(); }
            else if (enumType != null || attribute.Args.Length == 1)
            {
                if (enumType == null) throw new InvalidOperationException("Unknown shader enum " + attribute.Args[0]);
                names = Enum.GetNames(enumType); values = Enum.GetValues(enumType).Cast<object>().Select(Convert.ToSingle).ToArray();
            }
            else { names = attribute.Args.Where((s,i)=>i%2==0).ToArray(); values = attribute.Args.Where((s,i)=>i%2==1).Select(DrawerAttribute.Number).ToArray(); }
            if (property.MaterialProperty.name == "_PathSourceDirR" || property.MaterialProperty.name == "_PathSourceDirG"
                || property.MaterialProperty.name == "_PathSourceDirB" || property.MaterialProperty.name == "_PathSourceDirA")
                names = names.Select(n => n == "UV X Axis" ? "X axis" : n == "UV Y Axis" ? "Y axis" : n).ToArray();
            int white = Array.IndexOf(names, "White");
            names = names.Select(n => Model.Shader.Locale.Get(n,EnumLabels.Shown(property.MaterialProperty.name,n))).ToArray();
            bool waves = property.MaterialProperty.name == "_ContinuousDissolveWave" &&
                values.Length == 4 && values[0] == 0 && values[1] == 1 && values[2] == 2 && values[3] == 3;
            bool channels = new[] { "R", "G", "B", "A" }.All(channel => names.Contains(channel));
            if ((waves || buttons && ButtonsFit(names, channels ? 6 : 4)) && !(property.Options.on_value_actions?.Length > 0)
                && EnumLabels.Resolve(property.MaterialProperty.name, property.MaterialProperty.targets) == null)
            {
                var group = new VisualElement { name = "value-" + property.MaterialProperty.name }; group.AddToClassList("thry-enum-buttons");
                group.EnableInClassList("thry-channel-buttons", channels);
                if (waves) group.AddToClassList("thry-wave-choices");
                BindProperty(group, property);
                var choices = new Button[names.Length];
                bool[] clipped = new bool[names.Length], partial = new bool[names.Length];
                Action<int> hover = i =>
                {
                    string tooltip = partial[i] ? choices[i].text + "\n" + RetainedText.Get("enum_mixed_choice", "Used by some of the selected materials. Click to set it on all of them.") : clipped[i] ? choices[i].text : null;
                };
                for (int i = 0; i < names.Length; i++)
                {
                    float value = values[i]; int index = i;
                    var choice = choices[i] = new Button(() => { if (Model.CanEdit(property)) Model.Number(property, value); }) { text = names[i] };
                    if (waves)
                    {
                        WaveIcon(choice, i);
                        choice.tooltip = names[i];
                    }
                    choice.RegisterCallback<GeometryChangedEvent>(e =>
                    {
                        clipped[index] = choice.MeasureTextSize(choice.text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).x > choice.contentRect.width + .5f;
                        hover(index);
                    });
                    if (channels && names[i].Length == 1 && "RGBA".Contains(names[i])) choices[i].AddToClassList("thry-channel-" + names[i].ToLowerInvariant());
                    group.Add(choices[i]);
                }
                if (waves)
                {
                    string shortSaw = CompactText("saw", "Saw");
                    for (int i = 0; i < 2; i++)
                    {
                        var pair = new VisualElement();
                        pair.AddToClassList("thry-enum-buttons");
                        pair.AddToClassList("thry-wave-pair");
                        pair.Add(choices[2 * i]);
                        pair.Add(choices[2 * i + 1]);
                        group.Add(pair);
                    }
                    group.RegisterCallback<GeometryChangedEvent>(_ =>
                    {
                        bool stacked = group.contentRect.width < 196;
                        group.EnableInClassList("thry-wave-stack", stacked);
                        choices[2].text = !stacked && group.contentRect.width < 252 ? shortSaw : names[2];
                    });
                }
                TrackVisible(group, () =>
                {
                    bool editable = Model.CanEdit(property), mixed = property.MaterialProperty.hasMixedValue;
                    int selected = Array.IndexOf(values, property.MaterialProperty.GetNumber());
                    // Materials that disagree on each other pick no choice; the choices they use are marked instead.
                    var used = mixed ? new HashSet<float>(Model.Owners(property).Select(m => m.GetNumber(property.MaterialProperty))) : null;
                    for (int i = 0; i < choices.Length; i++)
                    {
                        choices[i].SetEnabled(editable);
                        choices[i].EnableInClassList("thry-selected", !mixed && i == selected);
                        bool split = mixed && used.Contains(values[i]);
                        choices[i].EnableInClassList("thry-enum-mixed", split);
                        if (partial[i] != split) { partial[i] = split; hover(i); }
                    }
                });
                parent.Add(group); return;
            }
            if (chip && channels && names.Length <= 6) { ChannelChip(parent, property, names, values, white); return; }
            var labels = new EnumLabels.Source(property.MaterialProperty.name, names);
            var field = new DropdownField(names.ToList(), 0); field.AddToClassList("thry-input"); field.name = "value-" + property.MaterialProperty.name;
            BindProperty(field, property);
            _view.UseInspectorMenu(field, property.Options.on_value_actions?.Length > 0, () => labels.Actions(property.MaterialProperty.GetNumber()));
            TrackVisible(field, () => {
                if (labels.Update(property.MaterialProperty.targets, Model.Renderers)) { names = labels.Labels; field.choices = names.ToList(); }
                int selected = Array.IndexOf(values, property.MaterialProperty.GetNumber()); SynchronizeValue(field, selected < 0 ? "—" : names[selected], property.MaterialProperty.hasMixedValue);
            });
            field.RegisterValueChangedCallback(e => { int index = Array.IndexOf(names, e.newValue); if(index >= 0) Model.Number(property, values[index]); }); parent.Add(field);
            if (chip && values.Length == 13 && property.MaterialProperty.name.EndsWith("ThemeIndex", StringComparison.Ordinal)) ThemeChip(field, property);
        }
        private void EnumHelp(VisualElement input, ShaderProperty property, ButtonData data)
        {
            DefineableAction Resolve()
            {
                var p = property.MaterialProperty;
                var choice = p.hasMixedValue ? null : data.values?.FirstOrDefault(v => v.value == p.GetNumber());
                if (choice == null) return data.action;
                var type = data.action == null || data.action.type == DefineableActionType.NONE ? DefineableActionType.URL : data.action.type;
                return new DefineableAction { type = type, data = choice.data };
            }
            var help = RetainedMaterialBody.HeaderAction("help", data.hover, () => Resolve()?.Perform(Model.Shader.Materials));
            help.AddToClassList("thry-enum-help");
            var box = input.Q(className: BasePopupField<string, string>.inputUssClassName) ?? input.Q(className: "thry-enum-buttons")?.Q<Button>();
            // Rounded so pixel snapping at fractional display scales can't resize the button every layout pass.
            box?.RegisterCallback<GeometryChangedEvent>(e => { float size = Mathf.Round(e.newRect.height); help.style.width = size; help.style.height = size; });
            input.AddToClassList("thry-with-enum-help");
            input.Add(help);
            TrackVisible(help, () =>
            {
                var action = Resolve();
                bool shown = action != null && action.type != DefineableActionType.NONE && !string.IsNullOrEmpty(action.data) && (data.condition_show == null || data.condition_show.Test());
                help.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
            }, input);
        }
        // A mask channel beside another control: the picked channel's letter in its color, opening the channel list.
        // A choice that reads no channel is drawn instead: a dot for White, a cross for any other.
        private void ChannelChip(VisualElement parent, ShaderProperty property, string[] names, float[] values, int white)
        {
            var group = new VisualElement { name = "value-" + property.MaterialProperty.name };
            group.AddToClassList("thry-enum-buttons"); group.AddToClassList("thry-channel-chip");
            BindProperty(group, property);
            Func<string, string> channelClass = n => n.Length == 1 && "RGBA".Contains(n) ? "thry-channel-" + n.ToLowerInvariant() : null;
            var button = new Button();
            var caption = new Label { pickingMode = PickingMode.Ignore }; caption.AddToClassList("thry-channel-chip-caption"); button.Add(caption);
            var off = new VisualElement { pickingMode = PickingMode.Ignore }; off.AddToClassList("thry-channel-chip-off"); button.Add(off);
            bool dot = false;
            off.generateVisualContent += context =>
            {
                var painter = context.painter2D; var center = off.contentRect.center; const float r = 3.5f;
                painter.strokeColor = off.resolvedStyle.color; painter.lineWidth = 1.5f; painter.lineCap = LineCap.Round;
                if (dot)
                {
                    painter.fillColor = Color.white; painter.lineWidth = 1;
                    painter.BeginPath(); painter.Arc(center, r + .5f, 0, 360); painter.Fill(); painter.Stroke();
                    return;
                }
                painter.BeginPath(); painter.MoveTo(center + new Vector2(-r, -r)); painter.LineTo(center + new Vector2(r, r)); painter.Stroke();
                painter.BeginPath(); painter.MoveTo(center + new Vector2(r, -r)); painter.LineTo(center + new Vector2(-r, r)); painter.Stroke();
            };
            var arrow = new VisualElement { pickingMode = PickingMode.Ignore }; arrow.AddToClassList(BasePopupField<string, string>.arrowUssClassName); button.Add(arrow);
            button.clicked += () =>
            {
                if (!Model.CanEdit(property)) return;
                var p = property.MaterialProperty; float current = p.GetNumber();
                RetainedMenu.Open(button.worldBound, button, names.Select((n, i) => new RetainedMenu.Item
                {
                    Text = n, ClassName = channelClass(n), Checked = !p.hasMixedValue && values[i] == current,
                    Action = () => { if (Model.CanEdit(property)) Model.Number(property, values[i]); }
                }));
            };
            string shown = null;
            TrackVisible(button, () =>
            {
                var p = property.MaterialProperty;
                int selected = Array.IndexOf(values, p.GetNumber());
                string text = p.hasMixedValue ? "—" : selected < 0 ? "?" : names[selected];
                if (text != shown)
                {
                    if (shown != null && channelClass(shown) != null) caption.RemoveFromClassList(channelClass(shown));
                    if (channelClass(text) != null) caption.AddToClassList(channelClass(text));
                    caption.text = shown = text;
                    bool none = !p.hasMixedValue && selected >= 0 && channelClass(text) == null;
                    caption.style.display = none ? DisplayStyle.None : DisplayStyle.Flex;
                    off.style.display = none ? DisplayStyle.Flex : DisplayStyle.None;
                    button.tooltip = none ? text : null;
                    dot = none && selected == white; off.MarkDirtyRepaint();
                }
                button.SetEnabled(Model.CanEdit(property));
            });
            group.Add(button); parent.Add(group);
        }
        private static readonly Dictionary<string,Type> EnumTypes = new Dictionary<string,Type>();
        private static Type ResolveEnumType(string name)
        {
            Type type;
            if(!EnumTypes.TryGetValue(name,out type))
            {
                type=AppDomain.CurrentDomain.GetAssemblies().SelectMany(a=>{try{return a.GetTypes();}catch(System.Reflection.ReflectionTypeLoadException e){return e.Types.Where(t=>t!=null).ToArray();}}).FirstOrDefault(t=>t.IsEnum&&(t.Name==name||t.FullName==name));
                EnumTypes[name]=type;
            }
            return type;
        }
        private void Texture(VisualElement root, ShaderTextureProperty property, DrawerAttribute[] attributes)
        {
            root.AddToClassList("thry-texture-property");
            VisualElement value; var row = Row("", out value); root.Add(row);
            row.AddToClassList("thry-texture-heading-row");
            value.AddToClassList("thry-texture-value");
            var caption = row.Q<Label>(); caption.RemoveFromHierarchy();
            var foldout = new Button();
            foldout.AddToClassList("thry-property-label"); foldout.AddToClassList("thry-texture-label"); row.Insert(0,foldout);
            var foldIcon = new Image { scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
            foldIcon.AddToClassList("thry-header-icon"); foldIcon.AddToClassList("thry-texture-caret"); foldout.Add(foldIcon);
            // The caption shows its full text on hover only when it is clipped. The label's
            // own hover text is the shader's help and the user's note, not the visible caption.
            var foldCaption = new Label(RetainedText.PropertyCaption(property));
            foldCaption.AddToClassList("thry-texture-caption"); foldout.Add(foldCaption);
            TrackVisible(foldCaption, () => { foldCaption.text = RetainedText.PropertyCaption(property);
            foldout.EnableInClassList("thry-readonly-texture-foldout", !Model.CanEdit(property));
            foldout.tooltip = RetainedMaterialBody.Hover(property.TooltipText, property.Note); });
            ChangedPropertyIndicator(row, foldCaption, property, property.Options.reference_properties == null ? null
                : RetainedMaterialBody.ChangeScope(Model.Shader, property, Enumerable.Empty<ShaderPart>(), property.Options.reference_properties));
            var dimension = property.MaterialProperty.textureDimension;
            // Use the asset type for native picker filtering; assignment is still dimension-checked below.
            bool cube = dimension == UnityEngine.Rendering.TextureDimension.Cube;
            var objectField = new ObjectField { name = "value-" + property.MaterialProperty.name, objectType = cube ? typeof(Cubemap) : typeof(Texture), allowSceneObjects = false };
            objectField.AddToClassList("thry-input");
            Action<MaterialProperty, Texture2DArray, float> updateArrayReferences = null;
            TrackVisible(objectField, () => { objectField.SetValueWithoutNotify(property.MaterialProperty.textureValue); objectField.showMixedValue = property.MaterialProperty.hasMixedValue; });
            objectField.RegisterValueChangedCallback(e => {
                var texture = e.newValue as Texture;
                if (texture != null && dimension != UnityEngine.Rendering.TextureDimension.Any && texture.dimension != dimension)
                { objectField.SetValueWithoutNotify(property.MaterialProperty.textureValue); e.StopImmediatePropagation(); return; }
                Model.Edit(property, p => { p.textureValue = texture; Drawers.ThryRGBAPackerDrawer.ClearPendingPreview(p, texture); updateArrayReferences?.Invoke(p, texture as Texture2DArray, 0); });
            });
            // As in Unity's material inspector, the texture square and its picker come before the label.
            foldout.Insert(foldout.IndexOf(foldCaption), objectField);
            TrackVisible(objectField, () => objectField.SetEnabled(Model.CanEdit(property)));
            if (cube)
            {
                // RenderTexture is not a Cubemap subclass, but cube render targets remain valid drops.
                // Handle them before ObjectField's CLR-type drag validation.
                objectField.RegisterCallback<DragUpdatedEvent>(e =>
                {
                    var render = DragAndDrop.objectReferences.OfType<RenderTexture>().FirstOrDefault();
                    if (render == null) return;
                    DragAndDrop.visualMode = objectField.enabledInHierarchy && Model.CanEdit(property)
                        && EditorUtility.IsPersistent(render) && render.dimension == dimension
                        ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
                    e.PreventDefaultHandling(); e.StopImmediatePropagation();
                }, TrickleDown.TrickleDown);
                objectField.RegisterCallback<DragPerformEvent>(e =>
                {
                    var render = DragAndDrop.objectReferences.OfType<RenderTexture>().FirstOrDefault();
                    if (render == null) return;
                    if (objectField.enabledInHierarchy && Model.CanEdit(property)
                        && EditorUtility.IsPersistent(render) && render.dimension == dimension)
                    { DragAndDrop.AcceptDrag(); objectField.value = render; }
                    e.PreventDefaultHandling(); e.StopImmediatePropagation();
                }, TrickleDown.TrickleDown);
            }
            var assetDetails = new VisualElement(); assetDetails.AddToClassList("thry-texture-meta"); value.Add(assetDetails);
            TextureAssetDisplay(objectField, property, assetDetails);
            if (attributes.Any(a => a.Name == "Curve")) value.Add(CurveCreatorButton(property, root));
            NormalMapImportWarning(root, property);
            // Keep import warnings directly below the texture assignment row.
            var colorSpaceWarning = root.Q("colorspace-warning-" + property.MaterialProperty.name);
            if (colorSpaceWarning != null) colorSpaceWarning.PlaceInFront(row);
            var array = attributes.FirstOrDefault(a => a.Name == "TextureArray");
            if (array != null)
            {
                if (!Model.Shader.TextureArrayProperties.Contains(property)) Model.Shader.TextureArrayProperties.Add(property);
                objectField.tooltip = "Assign a texture array, or drop image frames or a GIF to create one.";
                updateArrayReferences = (owner, texture, fps) =>
                {
                    if (texture == null) return;
                    string framesId = array.Args.Length > 0 ? array.Args[0] : property.Options.reference_property;
                    string fpsId = array.Args.Length > 1 ? array.Args[1] : property.Options.fps_property;
                    Action<string, float> assign = (id, number) =>
                    {
                        ShaderProperty target;
                        if (id == null || !Model.Shader.PropertyDictionary.TryGetValue(id, out target) || !Model.CanEdit(target)) return;
                        var targets = owner.targets.OfType<Material>().Where(m => Model.Shader.Materials.Contains(m)
                            && target.MaterialProperty.targets.Contains(m) && m.HasProperty(id)).Cast<UnityEngine.Object>().ToArray();
                        if (targets.Length > 0) MaterialEditor.GetMaterialProperty(targets, id).SetNumber(number);
                    };
                    assign(framesId, texture.depth);
                    if (fps > 0) assign(fpsId, fps);
                };
                objectField.RegisterCallback<DragUpdatedEvent>(e =>
                {
                    if (DragAndDrop.paths.Length == 0 || DragAndDrop.objectReferences.OfType<Texture2DArray>().Any()) return;
                    DragAndDrop.visualMode = Model.CanEdit(property) && RetainedTextureCard.CanConvertFrames(DragAndDrop.paths)
                        ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected; e.StopImmediatePropagation();
                }, TrickleDown.TrickleDown);
                objectField.RegisterCallback<DragPerformEvent>(e =>
                {
                    if (DragAndDrop.paths.Length == 0 || DragAndDrop.objectReferences.OfType<Texture2DArray>().Any()) return;
                    if (!Model.CanEdit(property) || !RetainedTextureCard.CanConvertFrames(DragAndDrop.paths)) { e.StopImmediatePropagation(); return; }
                    DragAndDrop.AcceptDrag();
                    float fps;
                    var texture = Thry.ThryEditor.Helpers.Converter.PathsToTexture2DArray(DragAndDrop.paths, out fps);
                    if (texture != null) Model.Edit(property, p => { p.textureValue = texture; updateArrayReferences(p, texture, fps); });
                    e.StopImmediatePropagation();
                }, TrickleDown.TrickleDown);
            }
            // Unity accepts a texture dropped anywhere on the row, not only on the small square.
            RetainedTextureCard.InstallDropTarget(row, objectField, objectField, dimension,
                () => objectField.enabledInHierarchy && Model.CanEdit(property), array != null);
            var details = new VisualElement(); details.AddToClassList("thry-texture-details"); root.Add(details);
            string foldoutKey = "texture-details-" + property.MaterialProperty.name;
            if (!property.showFoldoutProperties) property.showFoldoutProperties = RetainedUiState.Get(SectionLock.GetSourceShader(property.MyShader).name, foldoutKey);
            bool built = false;
            var expandedCaret = Resources.Load<Texture2D>("ThryToolbar/header-caret-down");
            var collapsedCaret = Resources.Load<Texture2D>("ThryToolbar/header-caret-right");
            Action expand = () => {
                root.EnableInClassList("thry-texture-expanded", property.showFoldoutProperties);
                details.style.display = property.showFoldoutProperties ? DisplayStyle.Flex : DisplayStyle.None;
                foldIcon.image = property.showFoldoutProperties ? expandedCaret : collapsedCaret;
                if (!property.showFoldoutProperties || built) return; built = true;
                var card = new RetainedTextureCard(Model, property, objectField, array != null);
                if (dimension == UnityEngine.Rendering.TextureDimension.Tex2D)
                {
                    var scenePreview = new Button(() =>
                    {
                        var owners = Model.Owners(property).ToArray();
                        SceneTexturePreview.Toggle(owners, property.MaterialProperty.name, RetainedText.PropertyCaption(property), card.PreviewChannel);
                    }) { name = "scene-preview-" + property.MaterialProperty.name };
                    scenePreview.style.width = 24; scenePreview.style.minWidth = 24; scenePreview.style.height = 22; scenePreview.style.minHeight = 22;
                    scenePreview.style.marginLeft = scenePreview.style.marginRight = scenePreview.style.marginTop = scenePreview.style.marginBottom = 0;
                    scenePreview.style.marginRight = 4;
                    scenePreview.style.paddingLeft = scenePreview.style.paddingRight = scenePreview.style.paddingTop = scenePreview.style.paddingBottom = 0;
                    scenePreview.style.alignItems = Align.Center; scenePreview.style.justifyContent = Justify.Center;
                    scenePreview.style.flexShrink = 0;
                    scenePreview.Add(new Image { image = EditorGUIUtility.IconContent("scenevis_visible_hover").image,
                        scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore, style = { width = 16, height = 16, flexShrink = 0 } });
                    scenePreview.AddToClassList("thry-scene-preview");
                    card.Q(className: "thry-texture-channels").Insert(0, scenePreview);
                    TrackVisible(scenePreview, () =>
                    {
                        var owners = Model.Owners(property).ToArray();
                        string name = property.MaterialProperty.name;
                        bool hasTexture = owners.Any(m => m.HasProperty(name) && m.GetTexture(name) != null);
                        scenePreview.style.display = hasTexture ? DisplayStyle.Flex : DisplayStyle.None;
                        int activeCount = owners.Count(m => SceneTexturePreview.IsActive(m, name));
                        bool active = owners.Length > 0 && activeCount == owners.Length;
                        string reason = owners.Select(m => SceneTexturePreview.UnavailableReason(m, name)).FirstOrDefault(r => r != null);
                        scenePreview.SetEnabled(owners.Length > 0 && (active || reason == null)
                            && !EditorApplication.isPlayingOrWillChangePlaymode);
                        scenePreview.tooltip = active ? "Stop previewing this texture on the selected materials"
                            : reason ?? (activeCount > 0 ? "Some materials are previewing this texture. Preview it on all selected materials."
                            : "Preview each selected material's texture on meshes in Scene View");
                        scenePreview.EnableInClassList("thry-scene-preview-partial", activeCount > 0 && !active);
                        scenePreview.EnableInClassList("thry-scene-preview-active", active);
                    }, card);
                }
                var gradient = attributes.FirstOrDefault(a => a.Name == "Gradient");
                if (gradient != null) card.SetGradientAction(() => OpenGradientCreator(property, gradient, card));
                details.Add(card); TrackVisible(card, card.Synchronize);
                _viewport?.WatchPreview(card.PreviewArea, card.VisibilityChanged);
                VisualElement transformEnd = card;
                if (property.hasScaleOffset)
                {
                    VisualElement tiling, offset;
                    var tilingRow = Row("Tiling", out tiling); details.Add(tilingRow); Vector(tiling, property, new[] { "X", "Y" }, 0, true);
                    var offsetRow = Row("Offset", out offset); details.Add(offsetRow); Vector(offset, property, new[] { "X", "Y" }, 2, true);
                    transformEnd = offsetRow;
                    DecorateTransformAnimation(tilingRow, property, "tiling");
                    DecorateTransformAnimation(offsetRow, property, "offset");
                    TrackVisible(tiling, () => tiling.SetEnabled(Model.CanEdit(property)));
                    TrackVisible(offset, () => offset.SetEnabled(Model.CanEdit(property)));
                }
                var maskLevels = attributes.FirstOrDefault(a => a.Name == "ThryMaskLevels");
                if(maskLevels != null) MaskLevels(details,property,maskLevels);
                if (property.Options.reference_properties != null)
                    foreach (var name in property.Options.reference_properties)
                        foreach (var reference in ScopedReferences(property, name))
                        {
                            var levels = maskLevels;
                            if(levels != null && ((levels.Args.Length > 1 && name == levels.Args[1])
                                || MaskLevelsData.Suffixes.Any(s => name == property.MaterialProperty.name + "ML" + s))) continue;
                            details.Add(Field(reference));
                        }
                if (maskLevels != null)
                    RetainedMaskLayout.Arrange(details, attributes.FirstOrDefault(a => a.Name == "ThryMaskLayout"),
                        details.Q("mask-levels-" + property.MaterialProperty.name));
                ArrangeTextureCoordinates(details, card, transformEnd, property, attributes);
                var textureTools = new VisualElement(); details.Add(textureTools);
                TextureTools(textureTools, card, property, attributes);
                TrackVisible(textureTools, () => textureTools.SetEnabled(Model.CanEdit(property)));
            };
            foldout.clicked += () => {
                property.showFoldoutProperties = !property.showFoldoutProperties;
                RetainedUiState.Set(SectionLock.GetSourceShader(property.MyShader).name, foldoutKey, property.showFoldoutProperties); expand();
            };
            Track(root, expand);
            if (property.Options.reference_property != null)
            {
                foreach (var reference in ScopedReferences(property, property.Options.reference_property))
                {
                    value.AddToClassList("thry-texture-has-reference");
                    var inlineReference = Field(reference, true);
                    inlineReference.AddToClassList("thry-texture-reference"); value.Insert(value.IndexOf(assetDetails), inlineReference);
                }
            }
            var extension = TextureExtensions.Create(property.MaterialProperty.name, Model, this);
            if (extension != null) value.Add(extension);
            // Preserve the adjacent strength/control even in narrow inspectors;
            // secondary asset metadata gives up its space before the control does.
            value.RegisterCallback<GeometryChangedEvent>(e =>
            {
                bool reference = value.ClassListContains("thry-texture-has-reference");
                value.EnableInClassList("thry-texture-value-compact", e.newRect.width < (reference ? 320 : 150));
                value.EnableInClassList("thry-texture-value-short", e.newRect.width < 232);
                value.EnableInClassList("thry-texture-hide-resolution", e.newRect.width < (reference ? 168 : 104));
            });
        }
        private void ArrangeTextureCoordinates(VisualElement details, VisualElement card, VisualElement transformEnd,
            ShaderTextureProperty property, DrawerAttribute[] attributes)
        {
            var bindings = attributes.FirstOrDefault(a => a.Name == "ThryMaskLayout");
            // Use explicit mask bindings where supplied. Other textures use the shader's
            // UV/Pan reference convention, including numbered textures and module instances.
            string FindReference(string suffix, int slot)
            {
                if (bindings != null && bindings.Args.Length == 4) return bindings.Args[slot];
                return property.Options.reference_properties?.FirstOrDefault(name =>
                    System.Text.RegularExpressions.Regex.IsMatch(name, suffix + @"\d*(?:__\d+)?$"));
            }
            VisualElement FindRow(string name) => details.Children().FirstOrDefault(row => row.name == "property-" + name);
            var uv = FindRow(FindReference("UV", 0));
            var pan = FindRow(FindReference("Pan", 2));
            if (uv != null) { uv.RemoveFromHierarchy(); details.Insert(details.IndexOf(card) + 1, uv); }
            if (pan != null)
            {
                pan.RemoveFromHierarchy();
                var anchor = transformEnd == card && uv != null ? uv : transformEnd;
                details.Insert(details.IndexOf(anchor) + 1, pan);
            }
        }
        // Property identity and actions are part of binding, including custom widgets.
        // Extensions append widget-specific actions without replacing the standard menu.
        internal void BindProperty(VisualElement element, ShaderProperty property, Action<GenericMenu> extendMenu = null)
        {
            element.userData = property;
            RetainedMenu.RegisterContext(element, position => ShowPropertyMenu(element, property, position, extendMenu));
        }

        internal void BindPropertyGroup(VisualElement element, ShaderProperty[] properties, string[] captions, Action<GenericMenu> extendMenu = null)
        {
            element.userData = properties;
            RetainedMenu.RegisterContext(element, position => {
                Model.Shader.ActivateRetained();
                var menu = new GenericMenu();
                var animatable = properties.Where(property => property.IsAnimatable).ToArray();
                if (animatable.Length > 0 && !Model.Shader.IsLockedMaterial)
                {
                    bool animated = animatable.All(property => property.IsAnimated);
                    bool renamed = animatable.All(property => property.IsAnimated && property.IsRenaming);
                    menu.AddItem(new GUIContent("Animated (when locked)", ShaderPart.MenuIconAnimated), animated, () => {
                        foreach (var property in animatable) property.SetAnimated(!animated, false);
                    });
                    menu.AddItem(new GUIContent("Renamed (when locked)", ShaderPart.MenuIconRenamed), renamed, () => {
                        foreach (var property in animatable) property.SetAnimated(true, !renamed);
                    });
                    menu.AddSeparator("");
                }
                for (int i = 0; i < properties.Length; i++)
                {
                    var property = properties[i];
                    menu.AddItem(new GUIContent(captions[i] + "…"), false,
                        () => ShowPropertyMenu(element, property, position));
                }
                extendMenu?.Invoke(menu);
                _view.ShowLegacyMenu(menu, element, new Rect(position, Vector2.zero));
            });
        }

        private void ShowPropertyMenu(VisualElement element, ShaderProperty property, Vector2 position, Action<GenericMenu> extendMenu = null)
        {
            Model.Shader.ActivateRetained();
            var menu = property.RetainedContextMenu(clipboard => RetainedPropertyClipboard.AddMenu(clipboard, Model, property),
                favorite => favorite.AddItem(new GUIContent(RetainedText.Get(Model.Shader, "favorite", "Favorite"), ShaderPart.MenuIconFavorite), _view.IsFavorite(property), () => _view.ToggleFavorite(property)));
            extendMenu?.Invoke(menu);
            _view.ShowLegacyMenu(menu, element, new Rect(position, Vector2.zero));
        }
        private void TextureAssetDisplay(ObjectField field, ShaderTextureProperty property, VisualElement details)
        {
            TextureAssetDisplay(field, () => property.MaterialProperty.textureValue, () => property.MaterialProperty.hasMixedValue,
                () => Model.CanEdit(property), () => Model.Edit(property, p => { p.textureValue = null; Drawers.ThryRGBAPackerDrawer.ClearPendingPreview(p, null); }), details,
                !string.IsNullOrEmpty(property.Options.fps_property));
        }

        /// <summary>
        /// Shows a texture's thumbnail, estimated size and clear action in its field. With details, the field is
        /// instead a small texture square followed by its picker, and the name, size and clear action go in details.
        /// </summary>
        internal void TextureAssetDisplay(ObjectField field, Func<Texture> getTexture, Func<bool> isMixed, Func<bool> canEdit, Action clearTexture, VisualElement details = null, bool flipbook = false)
        {
            bool square = details != null;
            Action clearValue = () => { if (field.enabledInHierarchy && canEdit()) clearTexture(); };
            field.AddToClassList(square ? "thry-texture-slot" : "thry-texture-asset");
            var display = field.Q(className: "unity-object-field-display");
            var selector = field.Q(className: "unity-object-field__selector");
            if (square)
            {
                // The square keeps the field's own ping, picker, drop and Delete handling.
                // Those clicks must not also toggle a disclosure that contains the field.
                field.RegisterCallback<MouseDownEvent>(e => { if (e.button == 0) e.StopPropagation(); });
                field.RegisterCallback<MouseUpEvent>(e => { if (e.button == 0) e.StopPropagation(); });
                field.RegisterCallback<PointerDownEvent>(e => { if (e.button == 0) e.StopPropagation(); });
                field.RegisterCallback<PointerUpEvent>(e => { if (e.button == 0) e.StopPropagation(); });
                field.RegisterCallback<ClickEvent>(e => e.StopPropagation());
                field.RegisterCallback<NavigationSubmitEvent>(e => e.StopPropagation());
                selector.tooltip = "Select a texture";
            }
            display.RegisterCallback<MouseDownEvent>(e => {
                if (e.target is VisualElement target && (target == selector || selector.Contains(target))) return;
                if (e.button != 0 || getTexture() != null || isMixed()
                    || !field.enabledInHierarchy || !canEdit()) return;
                // Use the field's native selector so picking preserves its type filter,
                // change callback, material Undo, and animation recording behavior.
                e.PreventDefaultHandling(); e.StopImmediatePropagation();
                display.Focus();
                // Native keyboard activation is independent of mouse capture from
                // the click which opened this field.
                using (var submit = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return }))
                { submit.target = display; display.SendEvent(submit); }
            }, TrickleDown.TrickleDown);
            var nativeIcon = display.Q<Image>();
            var assetName = display.Q<Label>();
            var metadata = square ? details : display;
            if (square)
            {
                assetName = new Label { name = "texture-asset-name" }; assetName.AddToClassList("thry-texture-asset-name"); details.Add(assetName);
                assetName.RegisterCallback<ClickEvent>(e => { var texture = getTexture(); if (texture != null && !isMixed()) EditorGUIUtility.PingObject(texture); });
            }
            Label resolution = null;
            if (square)
            {
                resolution = new Label { name = "texture-asset-resolution" };
                resolution.AddToClassList("thry-asset-resolution");
                if (flipbook) metadata.AddToClassList("thry-flipbook-texture");
                metadata.Add(resolution);
            }
            var size = new Label { name = "texture-asset-size" }; size.AddToClassList("thry-asset-size"); metadata.Add(size);
            var clear = new Button(clearValue) { name = "clear-texture-asset", tooltip = "Clear texture" };
            clear.AddToClassList("thry-asset-clear"); metadata.Add(clear);
            var clearIcon = new Image { image = Resources.Load<Texture2D>("ThryToolbar/texture-clear"), scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
            clearIcon.AddToClassList("thry-texture-clear-icon"); clear.Add(clearIcon);
            clear.RegisterCallback<PointerDownEvent>(e => e.StopPropagation());
            clear.RegisterCallback<PointerUpEvent>(e => e.StopPropagation());
            clear.RegisterCallback<NavigationSubmitEvent>(e => { e.PreventDefaultHandling(); e.StopImmediatePropagation(); clearValue(); }, TrickleDown.TrickleDown);
            Texture measuredTexture = null; int measuredVersion = -1, measuredProjectVersion = -1;
            nativeIcon.style.display = DisplayStyle.None;
            var tile = new VisualElement { pickingMode = PickingMode.Ignore };
            tile.AddToClassList("thry-asset-tile"); display.Insert(0, tile);
            var preview = new Image { name = "texture-asset-thumbnail", scaleMode = ScaleMode.StretchToFill, pickingMode = PickingMode.Ignore };
            tile.Add(preview);
            var mixedIcon = RetainedTextureCard.CreateMixedIcon(); tile.Add(mixedIcon);
            VisualElement empty = null;
            if (square)
            {
                // Empty slots use the shared surface color; clicking opens the picker.
                empty = new VisualElement { name = "texture-slot-empty", pickingMode = PickingMode.Ignore };
                empty.AddToClassList("thry-texture-slot-empty"); tile.Add(empty);
            }
            var normalPreview = new RetainedTexturePreview();
            bool normalMap = false, observingNormal = false;
            Action releaseNormalPreview = () => { preview.image = null; normalPreview.Dispose(); };
            field.RegisterCallback<DetachFromPanelEvent>(_ => releaseNormalPreview());
            // Keep Unity's native picker beside the thumbnail, with metadata and
            // the separate clear action at the trailing edge of the field.
            // A square already has the picker right after it.
            if (!square) display.Insert(1, selector);
            TrackVisible(field, () => {
                var texture = getTexture();
                bool mixed = isMixed();
                bool assigned = texture != null && !mixed;
                tile.style.display = square || assigned || mixed ? DisplayStyle.Flex : DisplayStyle.None;
                mixedIcon.style.display = mixed ? DisplayStyle.Flex : DisplayStyle.None;
                if (empty != null) empty.style.display = texture == null && !mixed ? DisplayStyle.Flex : DisplayStyle.None;
                clear.style.display = texture != null || mixed ? DisplayStyle.Flex : DisplayStyle.None;
                clear.SetEnabled(canEdit());
                if (assigned) size.style.display = StyleKeyword.Null;
                else size.style.display = DisplayStyle.None;
                if (square)
                {
                    if (assigned) resolution.style.display = StyleKeyword.Null;
                    else resolution.style.display = DisplayStyle.None;
                }
                if (assigned && (measuredTexture != texture || measuredVersion != EditorUtility.GetDirtyCount(texture) || measuredProjectVersion != RetainedTextureRevision.Version))
                {
                    measuredTexture = texture; measuredVersion = EditorUtility.GetDirtyCount(texture);
                    measuredProjectVersion = RetainedTextureRevision.Version;
                    normalMap = RetainedTexturePreview.IsNormalMap(texture);
                    releaseNormalPreview();
                    if (normalMap && !observingNormal && _viewport != null)
                    {
                        observingNormal = true;
                        _viewport.WatchPreview(field, showing =>
                        {
                            if (!normalMap) return;
                            if (!showing) releaseNormalPreview();
                            else if (measuredTexture != null && measuredTexture == getTexture() && !isMixed())
                                preview.image = normalPreview.Target ?? normalPreview.Render(measuredTexture, 0, 0) ?? measuredTexture;
                        });
                    }
                    long bytes = RetainedTexturePreview.EstimateMemory(texture);
                    size.text = Helpers.TextureHelper.VRAM.ToByteString(bytes);
                    size.tooltip = "Estimated VRAM usage";
                    if (square)
                    {
                        resolution.text = ResolutionCaption(texture, flipbook);
                        resolution.tooltip = $"{texture.width} × {texture.height} px" +
                            (texture is Texture2DArray layers ? $" · {layers.depth} slices" :
                             texture is Texture3D volume ? $" · {volume.depth} slices" : "") +
                            $"\n{size.text} estimated VRAM";
                    }
                }
                if (!assigned) releaseNormalPreview();
                // Unattached fields may be discarded without a detach event to release a target.
                // Normal maps need decoding before UI Toolkit can display them as colors.
                bool needsPreview = normalMap || (assigned && texture.dimension != UnityEngine.Rendering.TextureDimension.Tex2D);
                preview.image = !assigned || field.panel == null || (needsPreview && _viewport != null && !RetainedViewport.OnScreen(field))
                    ? null : texture.dimension == UnityEngine.Rendering.TextureDimension.Tex2D
                    ? normalMap ? normalPreview.Target ?? normalPreview.Render(texture, 0, 0) ?? texture : texture
                    : AssetPreview.GetAssetPreview(texture) ?? AssetPreview.GetMiniThumbnail(texture);
                preview.style.display = assigned ? DisplayStyle.Flex : DisplayStyle.None;
                // Leave the empty label to Unity so native refreshes cannot alternate
                // between its None label and a custom picker prompt.
                if (mixed) assetName.text = RetainedText.Get(Model.Shader,"multiple_textures","Multiple textures");
                else if (assigned) assetName.text = RetainedText.TextureCaption(texture);
                else if (square) assetName.text = "";
                assetName.tooltip = assigned ? AssetDatabase.GetAssetPath(texture) + (square ? "\n" + resolution.tooltip : "") : "Click to choose a texture, or drag one here";
                if (square) display.tooltip = mixed ? assetName.text : assigned || string.IsNullOrEmpty(field.tooltip) ? assetName.tooltip : field.tooltip;
                field.EnableInClassList("thry-asset-unassigned", !assigned);
            });
        }
        internal static string ResolutionCaption(Texture texture, bool flipbook)
        {
            int w = texture.width, h = texture.height;
            string resolution = w != h ? $"{w}×{h}" : w >= 1024 && w % 1024 == 0 ? $"{w / 1024}K" : $"{w}²";
            if (texture is Texture2DArray array)
                return flipbook ? $"{resolution} · {array.depth} " + RetainedText.Get("flipbook_frames", "frames")
                    : $"{resolution} × {array.depth}";
            if (texture is Texture3D volume) return $"{w}×{h}×{volume.depth}";
            return resolution;
        }
        partial void TextureTools(VisualElement parent, RetainedTextureCard card, ShaderTextureProperty property, DrawerAttribute[] attributes);
        private bool Special(VisualElement parent, ShaderProperty property, DrawerAttribute[] attributes) { bool handled = false; SpecialFields(parent,property,attributes,ref handled); return handled; }
        partial void SpecialFields(VisualElement parent, ShaderProperty property, DrawerAttribute[] attributes, ref bool handled);
    }
}
