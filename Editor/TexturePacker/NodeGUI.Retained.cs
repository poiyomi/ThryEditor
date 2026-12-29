using System;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor.TexturePacker
{
    public partial class NodeGUI
    {
        Image _retainedPreview;
        Label _retainedStatus;
        IVisualElementScheduledItem _pendingPack;
        RenderTexture _retainedChannelPreview;
        int _retainedPreviewChannel;
        string _retainedError;
        DropdownField _retainedPreviewSelector;
        string _shownConfig;

        void RememberShownConfig() => _shownConfig = _config == null ? null : JsonUtility.ToJson(_config);

        const string SettingsUndoName = "Change Texture Studio settings";

        public void CreateGUI()
        {
            if (_config == null)
            {
                var config = TexturePackerConfig.GetNewConfig();
                config.FileOutput.AlphaIsTransparency = false;
                InitilizeWithData(config);
                return;
            }
            if (_config.KernelSettings == null) _config.KernelSettings = new KernelSettings();
            _pendingPack?.Pause();
            _graph?.Dispose();
            rootVisualElement.Clear();
            RetainedWindow.Style(rootVisualElement);
            rootVisualElement.AddToClassList("thry-texture-workspace");
            rootVisualElement.AddToClassList("thry-studio-graph-window");
            minSize = new Vector2(600, 400);
            titleContent = new GUIContent(RetainedText.Get("studio_title", "Texture Studio"));
            BuildGraphWorkspace();
            UpdateRetainedPreview();
            if (_outputTexture == null) QueuePack();
            RememberShownConfig();
        }

        static Label StudioHint(VisualElement root, string key, string text)
        {
            var label = new Label(RetainedText.Get(key, text));
            label.AddToClassList("thry-studio-hint");
            root.Add(label);
            return label;
        }

        static Foldout Section(VisualElement root, string title, bool expanded)
        {
            var section = new Foldout { text = title, value = expanded };
            section.AddToClassList("thry-studio-section");
            root.Add(section);
            return section;
        }

        void BuildSource(VisualElement root, int index)
        {
            var source = _config.Sources[index];
            var card = new VisualElement(); card.AddToClassList("thry-studio-source"); root.Add(card);
            var heading = new VisualElement(); heading.AddToClassList("thry-components"); card.Add(heading);
            var title = new Label(RetainedText.Get("studio_source", "Source") + " " + (index + 1)); title.style.flexGrow = 1; heading.Add(title);
            var body = new VisualElement();
            AddEnum(heading, "", source.InputType, value =>
            {
                source.InputType = value;
                source.UpdateColorTexture();
                source.UpdateGradientTexture(_config.FileOutput.Resolution);
                body.Clear();
                BuildSourceValue(body, source);
            });
            card.Add(body);
            BuildSourceValue(body, source);
            var options = Section(card, RetainedText.Get("studio_source_options", "Source options"), false);
            AddEnum(options, RetainedText.Get("studio_filtering", "Filtering"), source.FilterMode, value => source.FilterMode = value);
        }

        void BuildSourceValue(VisualElement root, PackerSource source)
        {
            if (source.InputType == InputType.Texture)
            {
                var field = new ObjectField { objectType = typeof(Texture2D), allowSceneObjects = false, value = source.ImageTexture };
                field.RegisterValueChangedCallback(e => { Undo.RecordObject(this, "Choose texture source"); source.SetInputTexture(e.newValue as Texture2D); root.Clear(); BuildSourceValue(root, source); QueuePack(); });
                root.Add(field);
                AddEnum(root, RetainedText.Get("studio_fit", "Fit"), source.Fit, v => source.Fit = v)
                    .tooltip = RetainedText.Get("studio_fit_tip", "How a texture fills an output of another size. Tile and Center keep its pixels at their original size.");
                if (source.MissingImageReference)
                {
                    var hint = new Label(RetainedText.Get("studio_missing_source_hint", "Source missing. Reassign it, or clear it to use the fallback.")); hint.style.whiteSpace = WhiteSpace.Normal; root.Add(hint);
                    root.Add(new Button(() => { Undo.RecordObject(this, "Choose texture source"); source.SetInputTexture(null); root.Clear(); BuildSourceValue(root, source); QueuePack(); }) { text = RetainedText.Get("studio_clear_missing_source", "Clear missing source") });
                }
            }
            else if (source.InputType == InputType.Color)
            {
                var field = new ThryColorField(RetainedText.Get("studio_color", "Color")) { value = source.Color };
                Action<Color> write = color => { Undo.RecordObject(this, "Change source color"); source.Color = color; source.UpdateColorTexture(); QueuePack(); };
                field.RegisterValueChangedCallback(e => write(e.newValue));
                RetainedColorPicker.Attach(field, write);
                root.Add(field);
            }
            else
            {
                var field = new ThryGradientField(RetainedText.Get("studio_gradient", "Gradient")) { value = source.Gradient ?? new Gradient(), EvenLab = source.EvenLabGradient };
                Action update = () =>
                {
                    if (source.GradientTexture != null) DestroyImmediate(source.GradientTexture);
                    source.GradientTexture = null;
                    source.UpdateGradientTexture(_config.FileOutput.Resolution);
                };
                field.RegisterValueChangedCallback(e => { Undo.RecordObject(this, "Change source gradient"); source.Gradient = e.newValue; source.EvenLabGradient = field.EvenLab; update(); QueuePack(); });
                root.Add(field);
                var angle = new Slider(RetainedText.Get("studio_angle", "Angle"), 0, 360) { value = source.GradientAngle, showInputField = true };
                angle.SetEnabled(source.GradientDirection == GradientDirection.Angled);
                angle.RegisterValueChangedCallback(e =>
                {
                    Undo.RecordObject(this, SettingsUndoName);
                    source.GradientAngle = e.newValue;
                    // The delayed pack bakes it once the drag settles
                    if (source.GradientTexture != null) DestroyImmediate(source.GradientTexture);
                    source.GradientTexture = null;
                    QueuePack();
                });
                AddEnum(root, RetainedText.Get("studio_direction", "Direction"), source.GradientDirection, v => { source.GradientDirection = v; angle.SetEnabled(v == GradientDirection.Angled); update(); });
                root.Add(angle);
            }
        }

        void BuildAdvancedRouting(VisualElement root)
        {
            for (int i = 0; i < 4; i++)
            {
                int output = i;
                var channel = Section(root, "RGBA"[i] + " " + RetainedText.Get("studio_output", "Output"), true);
                var routes = new VisualElement();
                channel.Add(routes);
                Action rebuild = null;
                rebuild = () =>
                {
                    routes.Clear();
                    var layers = Enumerable.Range(0, _config.Connections.Count).Where(j => (int)_config.Connections[j].ToChannel == output).ToArray();
                    for (int layer = 0; layer < layers.Length; layer++)
                    {
                        int position = layer, routeIndex = layers[layer];
                        var route = new VisualElement();
                        route.AddToClassList("thry-studio-route");
                        routes.Add(route);
                        Action<Action<ConnectionBox>> change = edit =>
                        {
                            var box = new ConnectionBox { Value = _config.Connections[routeIndex] };
                            edit(box);
                            _config.Connections[routeIndex] = box.Value;
                        };
                        Action<string, Action> restructure = (undo, edit) => { Undo.RecordObject(this, undo); edit(); root.Clear(); BuildAdvancedRouting(root); QueuePack(); };
                        Action<int> swap = other => restructure("Reorder texture layers", () =>
                            (_config.Connections[routeIndex], _config.Connections[layers[other]]) = (_config.Connections[layers[other]], _config.Connections[routeIndex]));
                        var connection = _config.Connections[routeIndex];
                        var heading = new VisualElement(); heading.AddToClassList("thry-studio-layer-heading"); route.Add(heading);
                        heading.Add(new Label(position == 0 ? RetainedText.Get("studio_base_layer", "Base") : RetainedText.Get("studio_layer", "Layer") + " " + (position + 1)));
                        if (layers.Length > 1)
                        {
                            var up = new Button(() => swap(position - 1)) { text = "\u2191", tooltip = RetainedText.Get("studio_layer_earlier", "Move earlier") };
                            var down = new Button(() => swap(position + 1)) { text = "\u2193", tooltip = RetainedText.Get("studio_layer_later", "Move later") };
                            up.SetEnabled(position > 0); down.SetEnabled(position < layers.Length - 1);
                            heading.Add(up); heading.Add(down);
                        }
                        heading.Add(new Button(() => restructure("Disconnect texture channel", () => _config.Connections.RemoveAt(routeIndex))) { text = "\u00d7", tooltip = RetainedText.Get("studio_remove_source", "Remove source") });
                        if (position > 0) AddEnum(route, RetainedText.Get("studio_blend", "Blend"), connection.BlendMode, v => change(b => b.Value.BlendMode = v));
                        var source = new DropdownField(RetainedText.Get("studio_source", "Source"), Enumerable.Range(1, _config.Sources.Length).Select(n => RetainedText.Get("studio_source", "Source") + " " + n).ToList(), Mathf.Clamp(connection.FromTextureIndex, 0, _config.Sources.Length - 1));
                        RetainedWindow.Dropdown(source);
                        source.RegisterValueChangedCallback(e => { Undo.RecordObject(this, SettingsUndoName); change(b => b.Value.FromTextureIndex = source.index); QueuePack(); });
                        route.Add(source);
                        AddEnum(route, RetainedText.Get("studio_channel", "Channel"), connection.FromChannel, v => change(b => b.Value.FromChannel = v));
                        var range = new Vector4Field(RetainedText.Get("studio_range", "Input / output range")) { value = connection.Remapping };
                        range.SetEnabled(connection.RemappingMode == RemapMode.RangeToRange);
                        AddEnum(route, RetainedText.Get("studio_remap", "Remap"), connection.RemappingMode, v => { change(b => b.Value.RemappingMode = v); range.SetEnabled(v == RemapMode.RangeToRange); });
                        range.RegisterValueChangedCallback(e => { Undo.RecordObject(this, SettingsUndoName); change(b => b.Value.Remapping = e.newValue); QueuePack(); });
                        route.Add(range);
                    }
                };
                rebuild();
                channel.Add(new Button(() => { Undo.RecordObject(this, "Connect texture channel"); _config.Connections.Add(new Connection(Mathf.Min(output, _config.Sources.Length - 1), (TextureChannelIn)output, (TextureChannelOut)output, blendMode: _config.NewLayerBlend((TextureChannelOut)output))); root.Clear(); BuildAdvancedRouting(root); QueuePack(); }) { text = RetainedText.Get("studio_add_source", "Add source") });
                AddEnum(channel, RetainedText.Get("studio_invert", "Invert"), _config.Targets[i].Invert, v => _config.Targets[output].Invert = v);
                AddNumber(channel, RetainedText.Get("studio_when_empty", "When empty"), _config.Targets[i].Fallback, v => _config.Targets[output].Fallback = Mathf.Clamp01(v));
            }
        }

        sealed class ConnectionBox { public Connection Value; }

        void BuildAdjustments(VisualElement root)
        {
            var settings = _config.ImageAdjust;
            AddNumber(root, RetainedText.Get("studio_brightness", "Brightness"), settings.Brightness, v => settings.Brightness = v);
            AddNumber(root, RetainedText.Get("studio_hue", "Hue"), settings.Hue, v => settings.Hue = v);
            AddNumber(root, RetainedText.Get("studio_saturation", "Saturation"), settings.Saturation, v => settings.Saturation = v);
            AddNumber(root, RetainedText.Get("studio_rotation", "Rotation"), settings.Rotation, v => settings.Rotation = v);
            AddVector(root, RetainedText.Get("studio_scale", "Scale"), settings.Scale, v => settings.Scale = v);
            AddVector(root, RetainedText.Get("studio_offset", "Offset"), settings.Offset, v => settings.Offset = v);
            root.Add(new Button(() => { Undo.RecordObject(this, SettingsUndoName); _config.ImageAdjust = new ImageAdjust(); root.Clear(); BuildAdjustments(root); QueuePack(); }) { text = RetainedText.Get("studio_reset_adjustments", "Reset adjustments") });
        }

        void BuildFilter(VisualElement root)
        {
            var details = new VisualElement();
            Action rebuild = () =>
            {
                details.Clear();
                details.style.display = _config.KernelPreset == KernelPreset.None ? DisplayStyle.None : DisplayStyle.Flex;
                var settings = _config.KernelSettings;
                AddNumber(details, RetainedText.Get("studio_strength", "Strength"), settings.Strength, v => settings.Strength = v);
                AddNumber(details, RetainedText.Get("studio_passes", "Passes"), settings.Loops, v => settings.Loops = Mathf.Clamp(Mathf.RoundToInt(v), 1, 100));
                AddToggle(details, RetainedText.Get("studio_two_passes", "Two passes"), settings.TwoPass, v => settings.TwoPass = v);
                AddToggle(details, RetainedText.Get("studio_grayscale", "Grayscale"), settings.GrayScale, v => settings.GrayScale = v);
                AddToggle(details, RetainedText.Get("studio_separate_directions", "Separate directions"), settings.SplitVerticalHorizontal, v => settings.SplitVerticalHorizontal = v);
                for (int i = 0; i < 4; i++)
                {
                    int channel = i;
                    AddToggle(details, "RGBA"[i].ToString(), settings.Channels[i], v => settings.Channels[channel] = v);
                }
                if (_config.KernelPreset != KernelPreset.Custom) return;
                BuildKernel(Section(details, RetainedText.Get("studio_horizontal_kernel", "Horizontal kernel"), true), settings.X);
                BuildKernel(Section(details, RetainedText.Get("studio_vertical_kernel", "Vertical kernel"), false), settings.Y);
            };
            AddEnum(root, RetainedText.Get("studio_filter", "Filter"), _config.KernelPreset, v => { _config.KernelPreset = v; _config.KernelSettings.LoadPreset(v); rebuild(); });
            root.Add(details);
            rebuild();
        }

        void BuildKernel(VisualElement root, float[] values)
        {
            for (int y = 0; y < 5; y++)
            {
                var row = new VisualElement();
                row.AddToClassList("thry-components");
                root.Add(row);
                for (int x = 0; x < 5; x++)
                {
                    int index = y * 5 + x;
                    var field = new FloatField { value = values[index], isDelayed = true };
                    field.style.flexBasis = 0;
                    field.style.flexGrow = 1;
                    field.RegisterValueChangedCallback(e => { Undo.RecordObject(this, SettingsUndoName); values[index] = e.newValue; QueuePack(); });
                    row.Add(field);
                }
            }
        }

        void BuildOutput(VisualElement root)
        {
            var output = _config.FileOutput;
            var sizing = new DropdownField(RetainedText.Get("studio_sizing", "Sizing"), new[] { RetainedText.Get("automatic", "Automatic") }
                .Concat(Enumerable.Range(1, _config.Sources.Length).Select(n => RetainedText.Get("studio_same_as", "Same as source") + " " + n))
                .Append(RetainedText.Get("custom", "Custom")).ToList(), output.CustomResolution ? _config.Sources.Length + 1 : Mathf.Clamp(output.SizeSource, 0, _config.Sources.Length));
            RetainedWindow.Dropdown(sizing); root.Add(sizing);
            var size = new Vector2IntField(RetainedText.Get("studio_resolution", "Resolution")) { value = output.Resolution };
            sizing.tooltip = RetainedText.Get("studio_automatic_size_tip", "Automatic uses the largest source width and height, rounds each up to a power of two, and limits each to 4096. Same as source keeps that texture's exact size.");
            size.SetEnabled(output.CustomResolution);
            sizing.RegisterValueChangedCallback(e => { Undo.RecordObject(this, SettingsUndoName); output.CustomResolution = sizing.index == _config.Sources.Length + 1; output.SizeSource = output.CustomResolution ? 0 : sizing.index; size.SetEnabled(output.CustomResolution); QueuePack(); });
            size.Query<IntegerField>().ForEach(field => field.isDelayed = true);
            size.RegisterValueChangedCallback(e => { Undo.RecordObject(this, SettingsUndoName); output.CustomResolution = true; sizing.SetValueWithoutNotify(RetainedText.Get("custom", "Custom")); output.Resolution = new Vector2Int(Mathf.Clamp(e.newValue.x, 1, 8192), Mathf.Clamp(e.newValue.y, 1, 8192)); size.SetValueWithoutNotify(output.Resolution); QueuePack(); });
            root.Add(size);
            var filename = new TextField(RetainedText.Get("name", "Name")) { value = output.FileName, isDelayed = true };
            filename.RegisterValueChangedCallback(e => { Undo.RecordObject(this, SettingsUndoName); output.FileName = e.newValue; RememberShownConfig(); });
            root.Add(filename);
            if (PngOptimizer.IsAvailable)
            {
                var smaller = AddToggle(root, RetainedText.Get("studio_smaller_png", "Smaller PNG"), output.SmallerPng, v => output.SmallerPng = v, pack: false);
                smaller.tooltip = RetainedText.Get("studio_smaller_png_tip", "Shrinks the saved file without changing any pixels. Large textures take a few seconds longer to save.");
                smaller.SetEnabled(output.SaveType == SaveType.PNG);
            }

            var advice = new VisualElement(); root.Add(advice);
            Action updateAdvice = () =>
            {
                advice.Clear();
                if (output.SaveType == SaveType.JPG)
                    advice.Add(new HelpBox(RetainedText.Get("studio_jpeg_mask_warning", "JPEG loses the Alpha channel and adds compression artifacts. Use PNG to keep all four masks."), HelpBoxMessageType.Warning));
                bool keepsAlpha = output.SaveType == SaveType.PNG || output.SaveType == SaveType.TGA;
                if (keepsAlpha && output.ColorSpace == ColorSpace.Linear && !output.AlphaIsTransparency)
                {
                    var help = StudioHint(advice, "studio_mask_settings_help", "PNG keeps all four masks. Alpha is saved as mask data.");
                    help.text = help.text.Replace("PNG", output.SaveType.ToString());
                }
                else
                {
                    StudioHint(advice, "studio_mask_settings_recommendation", "For masks, use PNG, Linear color space, and turn off Alpha is transparency.");
                    advice.Add(new Button(() =>
                    {
                        Undo.RecordObject(this, SettingsUndoName);
                        output.SaveType = SaveType.PNG; output.ColorSpace = ColorSpace.Linear; output.AlphaIsTransparency = false;
                        root.Clear(); BuildOutput(root); QueuePack();
                    }) { name = "studio-use-mask-settings", text = RetainedText.Get("studio_use_mask_settings", "Use recommended mask settings") });
                }
            };
            var details = Section(root, RetainedText.Get("studio_file_options", "File options"), false);
            details.name = "studio-file-options";
            AddEnum(details, RetainedText.Get("studio_format", "Format"), output.SaveType, v =>
            {
                bool expanded = details.value;
                output.SaveType = v; root.Clear(); BuildOutput(root);
                root.Q<Foldout>("studio-file-options").value = expanded;
            });
            AddEnum(details, RetainedText.Get("studio_color_space", "Color space"), output.ColorSpace, v => { output.ColorSpace = v; updateAdvice(); });
            AddEnum(details, RetainedText.Get("studio_filtering", "Filtering"), output.FilterMode, v => output.FilterMode = v);
            AddToggle(details, RetainedText.Get("studio_alpha_transparency", "Alpha is transparency"), output.AlphaIsTransparency, v => { output.AlphaIsTransparency = v; updateAdvice(); });
            if (output.SaveType == SaveType.JPG)
                AddNumber(details, RetainedText.Get("studio_jpeg_quality", "JPEG quality"), output.SaveQuality, v => output.SaveQuality = Mathf.Clamp(Mathf.RoundToInt(v), 1, 100));
            updateAdvice();
        }

        DropdownField AddEnum<T>(VisualElement root, string label, T value, Action<T> set) where T : struct
        {
            var values = Enum.GetValues(typeof(T)).Cast<T>().ToArray();
            var field = new DropdownField(label, values.Select(item => RetainedText.EnumCaption(typeof(T), item.ToString())).ToList(), Array.IndexOf(values, value));
            RetainedWindow.Dropdown(field);
            field.RegisterValueChangedCallback(e => { if (field.index < 0 || field.index >= values.Length) return; Undo.RecordObject(this, SettingsUndoName); set(values[field.index]); QueuePack(); });
            root.Add(field);
            return field;
        }

        void AddNumber(VisualElement root, string label, float value, Action<float> set)
        {
            var field = new FloatField(label) { value = value, isDelayed = true };
            field.RegisterValueChangedCallback(e => { Undo.RecordObject(this, SettingsUndoName); set(e.newValue); QueuePack(); });
            root.Add(field);
        }

        Toggle AddToggle(VisualElement root, string label, bool value, Action<bool> set, bool pack = true)
        {
            var field = new Toggle(label) { value = value };
            field.RegisterValueChangedCallback(e => { Undo.RecordObject(this, SettingsUndoName); set(e.newValue); if (pack) QueuePack(); else RememberShownConfig(); });
            root.Add(field);
            return field;
        }

        void AddVector(VisualElement root, string label, Vector2 value, Action<Vector2> set)
        {
            var field = new Vector2Field(label) { value = value };
            field.RegisterValueChangedCallback(e => { Undo.RecordObject(this, SettingsUndoName); set(e.newValue); QueuePack(); });
            root.Add(field);
        }

        void QueuePack()
        {
            RememberShownConfig();
            _graph?.ScheduleConnectionsRefresh();
            _pendingPack?.Pause();
            _pendingPack = rootVisualElement.schedule.Execute(() => TryStudioAction(Pack)).StartingIn(120);
        }

        bool TryStudioAction(Action action)
        {
            try { action(); return true; }
            catch (ExitGUIException) { throw; }
            catch (Exception exception)
            {
                _retainedError = exception.Message;
                if (_retainedStatus != null) _retainedStatus.text = _retainedError;
                return false;
            }
        }

        void UpdateRetainedPreview()
        {
            // Packing can fill in the output resolution.
            RememberShownConfig();
            if (_retainedPreview == null) return;
            if (_retainedPreviewChannel > 0 && _outputTexture != null)
            {
                float scale = Mathf.Min(1, 512f / Mathf.Max(_outputTexture.width, _outputTexture.height));
                int width = Mathf.Max(1, Mathf.RoundToInt(_outputTexture.width * scale)), height = Mathf.Max(1, Mathf.RoundToInt(_outputTexture.height * scale));
                if (_retainedChannelPreview == null || _retainedChannelPreview.width != width || _retainedChannelPreview.height != height)
                {
                    if (_retainedChannelPreview != null) { _retainedChannelPreview.Release(); DestroyImmediate(_retainedChannelPreview); }
                    _retainedChannelPreview = new RenderTexture(width, height, 0) { hideFlags = HideFlags.HideAndDontSave };
                }
                ChannelPreviewMaterial.SetFloat("_Channel", _retainedPreviewChannel - 1);
                var previous = RenderTexture.active;
                try { Graphics.Blit(_outputTexture, _retainedChannelPreview, ChannelPreviewMaterial); }
                finally { RenderTexture.active = previous; }
                _retainedPreview.image = _retainedChannelPreview;
            }
            else _retainedPreview.image = _outputTexture;
            _retainedPreview.tintColor = Color.white;
            _graph?.RefreshPreviews();
            _retainedStatus.text = _retainedError ?? (_config.FileOutput.Resolution.x + " × " + _config.FileOutput.Resolution.y + " · " + _config.FileOutput.SaveType);
            rootVisualElement.Query<Vector2IntField>().ToList().FirstOrDefault(field => field.label == RetainedText.Get("studio_resolution", "Resolution"))?.SetValueWithoutNotify(_config.FileOutput.Resolution);
        }
    }
}
