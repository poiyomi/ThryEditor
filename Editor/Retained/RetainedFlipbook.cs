using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    // Compose only a complete Poiyomi flipbook. Search, older shaders and custom
    // modules with additional controls keep their ordinary property drawers.
    internal sealed class RetainedFlipbook
    {
        readonly RetainedFields _fields;
        readonly ShaderProperty _array, _manual, _offset, _current, _loop, _start, _end;
        readonly ShaderProperty _audio, _chrono, _audioFrames;
        readonly ShaderGroup _manualGroup;
        internal readonly ShaderGroup Range;
        internal readonly ShaderProperty Speed;

        internal static RetainedFlipbook Create(ShaderGroup group, RetainedFields fields)
        {
            const string prefix = "m_start_flipBook";
            string name = group.MaterialProperty?.name;
            if (name == null || !name.StartsWith(prefix, StringComparison.Ordinal)) return null;
            string suffix = name.Substring(prefix.Length);
            if (!suffix.All(char.IsDigit)) return null;
            var timing = new RetainedFlipbook(group, fields, suffix);
            return timing.Complete ? timing : null;
        }

        RetainedFlipbook(ShaderGroup group, RetainedFields fields, string suffix)
        {
            _fields = fields;
            ShaderProperty Find(ShaderGroup owner, string key) => owner?.Children.OfType<ShaderProperty>()
                .FirstOrDefault(p => p.MaterialProperty?.name == "_Flipbook" + key + suffix);
            ShaderGroup Section(string key) => group.Children.OfType<ShaderGroup>()
                .FirstOrDefault(g => g.MaterialProperty?.name == "s_start_Flipbook" + key + suffix
                    && g.Options.reference_property == "_Flipbook" + key + suffix);
            ShaderProperty Lookup(string id) => fields.Model.Shader.PropertyDictionary.TryGetValue(id, out var p) ? p : null;

            _array = Find(group, "TexArray");
            Speed = Find(group, "FPS");
            _offset = Find(group, "FrameOffset");
            _manualGroup = Section("ManualFrameControl");
            _manual = Lookup("_FlipbookManualFrameControl" + suffix);
            _current = Find(_manualGroup, "CurrentFrame");
            Range = Section("StartAndEnd");
            _loop = Lookup("_FlipbookStartAndEnd" + suffix);
            _start = Find(Range, "StartFrame");
            _end = Find(Range, "EndFrame");
            _audio = Lookup("_EnableAudioLink");
            _chrono = Lookup("_FlipbookChronotensityEnabled" + suffix);
            _audioFrames = Lookup("_AudioLinkFlipbookFrame" + suffix);
        }

        bool Complete => _manualGroup?.Children.Count == 1 && Range?.Children.Count == 2 &&
            new[] { _array, Speed, _offset, _manual, _current, _loop, _start, _end }.All(RetainedFields.CanRenderProperty);
        internal bool Owns(ShaderPart p) => p == Speed || p == _offset || p == _manualGroup || p == Range;
        string Text(string key, string fallback) => RetainedText.Get(_fields.Model.Shader, "flipbook_" + key, fallback);
        internal string RangeTitle(string caption) => caption == "Start/End Frame Loop" ? Text("range", "Frame range") : caption;

        static float Value(ShaderProperty p) => p?.MaterialProperty?.GetNumber() ?? 0;
        static bool Mixed(ShaderProperty p) => p?.MaterialProperty?.hasMixedValue == true;
        bool IsManual => Value(_manual) >= .5f;
        bool IsLoop => Value(_loop) >= .5f;

        internal void AddPlayback(VisualElement parent)
        {
            var playback = new VisualElement { name = "flipbook-playback" };
            parent.Add(playback);
            playback.Add(_fields.BuildField(_manual, captionOverride: Text("mode", "Playback"), customInput: input =>
            {
                input.AddToClassList("thry-flipbook-timing");
                var choices = new System.Collections.Generic.List<string> { Text("auto", "Auto"), Text("manual", "Manual") };
                var mode = new DropdownField(choices, 0) { name = "value-" + _manual.MaterialProperty.name };
                mode.AddToClassList("thry-input");
                _fields.BindProperty(mode, _manual);
                _fields.View.UseInspectorMenu(mode);
                input.Add(mode);
                mode.RegisterValueChangedCallback(e =>
                {
                    int index = choices.IndexOf(e.newValue);
                    if (index >= 0) _fields.Model.Number(_manual, index);
                });
                _fields.TrackVisible(mode, () => RetainedFields.SynchronizeValue(mode, choices[IsManual ? 1 : 0], Mixed(_manual)));
                AddReadout(input, false);
            }));
            var automatic = Pair(Speed, _offset, "Frame Offset", Text("offset", "Offset"));
            var current = _fields.BuildField(_current, captionOverride: _current.UnmarkedLabel == "Current Frame"
                ? Text("index", "Frame index") : null);
            var manual = new VisualElement();
            manual.Add(current);
            playback.Add(automatic);
            playback.Add(manual);
            _fields.Track(playback, () =>
            {
                bool mixed = Mixed(_manual);
                automatic.style.display = mixed || !IsManual ? DisplayStyle.Flex : DisplayStyle.None;
                manual.style.display = mixed || IsManual ? DisplayStyle.Flex : DisplayStyle.None;
            });
        }

        internal void AddBounds(VisualElement parent) =>
            parent.Add(Pair(_start, _end, "End Frame", Text("stop", "Stop before")));

        VisualElement Pair(ShaderProperty first, ShaderProperty second, string original, string shortName)
        {
            var pair = new VisualElement();
            var a = _fields.Field(first);
            var b = _fields.BuildField(second, captionOverride: second.UnmarkedLabel == original ? shortName : null);
            pair.Add(a);
            pair.Add(b);
            var caption = b.Q<Label>(className: "thry-property-label");
            pair.RegisterCallback<GeometryChangedEvent>(e =>
            {
                float labelWidth = caption.MeasureTextSize(caption.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined).x + 14;
                bool compact = e.newRect.width * .32f >= labelWidth + 52;
                pair.EnableInClassList("thry-flipbook-pair", compact);
                b.EnableInClassList("thry-flipbook-second", compact);
                // The normal row alignment points at the inspector's first value
                // column, which is already to the left of the second field.
                caption.style.minWidth = compact ? new StyleLength(labelWidth) : StyleKeyword.Null;
                caption.style.maxWidth = compact ? new StyleLength(labelWidth) : StyleKeyword.Null;
            });
            return pair;
        }

        internal void AddRangeSummary(VisualElement header) => AddReadout(header, true);

        void AddReadout(VisualElement parent, bool bounds)
        {
            var label = new Label { name = bounds ? "flipbook-frames" : "flipbook-duration", pickingMode = PickingMode.Ignore };
            label.AddToClassList("thry-flipbook-readout");
            parent.Add(label);
            _fields.TrackVisible(label, () =>
            {
                string next = Summary(bounds);
                if (label.text != next) label.text = next;
            }, parent);
        }

        string Summary(bool bounds)
        {
            if (Mixed(_array) || Mixed(_loop) || IsLoop && (Mixed(_start) || Mixed(_end))) return "";
            if (!(_array.MaterialProperty.textureValue is Texture2DArray array)) return "";
            float first = IsLoop ? Value(_start) : 0, stop = IsLoop ? Value(_end) : array.depth;
            if (first < 0 || first >= array.depth || first != Mathf.Floor(first) || stop != Mathf.Floor(stop)) return "";
            int count = Mathf.Max(1, Mathf.Min((int)stop, array.depth) - (int)first);
            if (bounds) return !IsLoop ? "" : count == 1 ? $"{first}" : $"{first}–{first + count - 1}";

            if (Mixed(_manual) || Mixed(_audio)) return "";
            if (Value(_audio) > 0)
            {
                if (Mixed(_chrono) || Mixed(_audioFrames)) return "";
                var span = _audioFrames?.MaterialProperty?.vectorValue ?? Vector4.zero;
                if (Value(_chrono) > 0 || span.x != 0 || span.y != 0) return "AudioLink";
            }
            if (IsManual ? Mixed(_current) : Mixed(Speed)) return "";
            float speed = Value(Speed);
            if (!IsManual && speed != 0)
            {
                float duration = count / Mathf.Abs(speed);
                string seconds = duration < .01f ? "<0.01" : duration.ToString("0.##");
                return (speed < 0 ? "← " : "") + seconds + " " + Text("seconds", "s / loop");
            }
            if (!IsManual && Mixed(_offset)) return "";
            float position = IsManual ? Mathf.Max(0, Value(_current)) + .001f : Value(_offset);
            int frame = (int)first + Mathf.FloorToInt(Mathf.Repeat(position, count));
            return Text("frame", "Shows frame") + " " + frame;
        }
    }
}
