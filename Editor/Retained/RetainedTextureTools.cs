using System;
using System.Linq;
using Thry.ThryEditor.Helpers;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    internal sealed partial class RetainedFields
    {
        void OpenGradientCreator(ShaderTextureProperty property, DrawerAttribute attribute, VisualElement owner)
        {
            Func<bool> canApply = () => owner.panel != null && Model.Editor != null && Model.Editor.target != null && Model.CanEdit(property);
            if (!canApply()) return;
            var settings = JsonUtility.FromJson<TextureData>(JsonUtility.ToJson(property.Options.texture ?? new TextureData()));
            string settingsKey = "gradient_texture_options_" + property.MaterialProperty.name;
            int direction;
            int.TryParse(FileHelper.LoadValueFromFile(settingsKey + "_direction", PATH.PERSISTENT_DATA), out direction);
            if (!property.Options.force_texture_options)
            {
                string saved = FileHelper.LoadValueFromFile(settingsKey, PATH.PERSISTENT_DATA);
                if (!string.IsNullOrEmpty(saved)) settings = Parser.Deserialize<TextureData>(saved) ?? settings;
            }
            var assignedSettings = RetainedGradientOutput.Load(property.MaterialProperty.textureValue);
            // Interpolation follows the saved ramp, even when the shader fixes its texture dimensions.
            settings.evenLabGradient = assignedSettings?.settings?.evenLabGradient ?? false;
            if (assignedSettings != null)
            {
                direction = Mathf.Clamp(assignedSettings.direction, 0, 2);
                if (!property.Options.force_texture_options && assignedSettings.settings != null) settings = assignedSettings.settings;
            }
            // Keep drafts inside the tool. Opening, changing settings, and cancelling
            // must not create assets or alter any of the selected materials.
            GradientEditor2.OpenTexture(TextureHelper.GetGradient(property.MaterialProperty.textureValue, false), settings,
                property.Options.force_texture_options, (gradient, output, outputDirection) =>
                {
                    if (!canApply()) return;
                    bool gammaColorSpace = attribute.Args.Any(a => a.Equals("gamma", StringComparison.OrdinalIgnoreCase));
                    var target = Model.Editor.target as Material;
                    string path = RetainedToolTexture.Path(PATH.TEXTURES_DIR + "/Gradients", target, property.MaterialProperty.name);
                    bool colorSlot = target != null && MaskLevelsBaker.ExpectsSrgb(target.shader, property.MaterialProperty.name);
                    var asset = RetainedGradientOutput.Save(gradient, output, outputDirection, gammaColorSpace, colorSlot, path);
                    RetainedToolTexture.Claim(asset, target, property.MaterialProperty.name);
                    if (!property.Options.force_texture_options) FileHelper.SaveValueToFile(settingsKey, Parser.Serialize(output), PATH.PERSISTENT_DATA);
                    FileHelper.SaveValueToFile(settingsKey + "_direction", outputDirection.ToString(), PATH.PERSISTENT_DATA);
                    Model.Edit(property, p => p.textureValue = asset);
                }, canApply, direction);
        }

        void OpenCurveCreator(ShaderTextureProperty property, VisualElement owner)
        {
            var targets = Model.Owners(property).ToArray();
            if (targets.Length == 0 || owner.panel == null || !Model.CanEdit(property)) return;
            string id = property.MaterialProperty.name;
            Func<string> signature = () => string.Join("|", targets.Select(m => m == null ? "missing" :
                m.GetObjectId() + ":" + SectionLock.GetSourceShader(m.shader).GetObjectId() + ":" + (m.GetTexture(id) == null ? 0 : m.GetTexture(id).GetObjectId())
                + ":" + m.GetTag(id + "_curve", false, "")));
            string initial = signature();
            Func<bool> canApply = () => owner.panel != null && Model.Editor != null && Model.Editor.target != null
                && Model.CanEdit(property) && Model.Owners(property).SequenceEqual(targets) && signature() == initial;
            AnimationCurve curve = null;
            bool vertical = false;
            string saved = targets[0].GetTag(id + "_curve", false, "");
            try
            {
                if (!string.IsNullOrEmpty(saved))
                {
                    var data = JsonUtility.FromJson<CurveData>(saved);
                    curve = data?.curve; vertical = data != null && data.vertical;
                }
            }
            catch (ArgumentException) { }
            string notice = targets.Length > 1 ? "Applying assigns the same curve to all " + targets.Length + " selected materials." : "";
            if (curve == null && targets[0].GetTexture(id) != null)
                notice += " This texture has no saved curve points. Start a new curve; the existing texture changes only when you apply.";
            var settings = JsonUtility.FromJson<TextureData>(JsonUtility.ToJson(property.Options.texture ?? new TextureData()));
            settings.width = settings.height = 256;
            settings.wrapMode = TextureWrapMode.Clamp; settings.filterMode = FilterMode.Bilinear; settings.ansioLevel = 0;
            CurveTextureEditor window = null;
            window = CurveTextureEditor.Open(curve, settings, RetainedText.PropertyCaption(property), targets[0].GetTexture(id) != null, notice.Trim(), result =>
            {
                if (!canApply()) throw new InvalidOperationException("The source material changed. Reopen the curve editor.");
                var texture = Converter.CurveToTexture(result, settings, window.Vertical);
                try
                {
                    var asset = TextureHelper.SaveTextureAsPNG(texture, RetainedToolTexture.Path(PATH.TEXTURES_DIR + "/curves", targets[0], id), settings);
                    var importer = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(asset));
                    importer.textureType = TextureImporterType.Default;
                    importer.sRGBTexture = false; importer.mipmapEnabled = false;
                    importer.textureCompression = TextureImporterCompression.Uncompressed;
                    importer.alphaSource = TextureImporterAlphaSource.FromInput; importer.alphaIsTransparency = false;
                    importer.npotScale = TextureImporterNPOTScale.None; importer.maxTextureSize = 256;
                    importer.isReadable = false;
                    importer.SaveAndReimport();
                    asset = AssetDatabase.LoadAssetAtPath<Texture>(importer.assetPath);
                    RetainedToolTexture.Claim(asset, targets[0], id);
                    string json = JsonUtility.ToJson(new CurveData { curve = result, vertical = window.Vertical });
                    Undo.IncrementCurrentGroup(); int group = Undo.GetCurrentGroup();
                    Model.Edit(property, p =>
                    {
                        var material = p.targets.OfType<Material>().FirstOrDefault();
                        if (material == null || !targets.Contains(material)) return;
                        Undo.RegisterCompleteObjectUndo(material, "Apply texture curve");
                        p.textureValue = asset; material.SetOverrideTag(id + "_curve", json);
                    }, true);
                    Undo.CollapseUndoOperations(group);
                }
                finally { UnityEngine.Object.DestroyImmediate(texture); }
            }, canApply);
            window.Vertical = vertical;
        }

        Button CurveCreatorButton(ShaderTextureProperty property, VisualElement owner)
        {
            var button = new Button(() => OpenCurveCreator(property, owner)) { name = "open-curve-editor" };
            button.tooltip = "Create or edit a curve, then assign its texture. The texture output is clamped to 0–1.";
            button.style.flexShrink = 0;
            TrackVisible(button, () =>
            {
                button.text = Model.Owners(property).Any(m => !string.IsNullOrEmpty(m.GetTag(property.MaterialProperty.name + "_curve", false, "")))
                    ? "Edit Curve…" : "Create Curve…";
                button.SetEnabled(Model.CanEdit(property));
            });
            return button;
        }

        partial void TextureTools(VisualElement parent, RetainedTextureCard card, ShaderTextureProperty property, DrawerAttribute[] attributes)
        {
            foreach(var attribute in attributes)
            {
                if (attribute.Name == "ThryExternalTextureTool")
                {
                    var tool = new RetainedExternalTextureTool(Model, property, attribute);
                    parent.Add(tool); TrackVisible(tool, tool.Synchronize);
                }
                if(attribute.Name=="ThryRGBAPacker")
                {
                    var args=attribute.Args;
                    var packer=args.Length==4?new Drawers.ThryRGBAPackerDrawer(args[0],args[1],args[2],args[3]):new Drawers.ThryRGBAPackerDrawer(args[0],args[1],args[2],args[3],args[4],args[5]);
                    var inputs = packer.CreateRetained(this,property,_view);
                    card.AddToClassList("thry-texture-card-with-inputs");
                    card.Add(inputs);
                    var animationHint = new Label(RetainedText.Get(Model.Shader, "packer_animation_hint", "Exit Animation mode to edit texture channels. Temporary previews cannot be recorded in an animation."));
                    animationHint.style.whiteSpace = WhiteSpace.Normal; card.Add(animationHint);
                    Track(inputs, () => { bool recording = AnimationMode.InAnimationMode(); inputs.SetEnabled(Model.CanEdit(property) && !recording);
                        animationHint.style.display = recording ? DisplayStyle.Flex : DisplayStyle.None; });
                }
            }
        }
        [Serializable] private class CurveData { public AnimationCurve curve; public bool vertical; }
    }

    // Gradient and curve textures are named after their material and slot. Editing a slot again overwrites the file
    // made for it, so a material keeps one file per slot. A copy of the material is a different owner and gets its own.
    internal static class RetainedToolTexture
    {
        const string OwnerPrefix = "tool_texture_owner_";

        static string Owner(Material material, string property)
        {
            string guid = material == null ? "" : AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(material));
            return string.IsNullOrEmpty(guid) ? null : guid + "|" + property;
        }

        internal static string Path(string folder, Material material, string property)
        {
            string owner = Owner(material, property);
            string current = material == null ? "" : AssetDatabase.GetAssetPath(material.GetTexture(property));
            if (owner != null && current.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                && FileHelper.LoadValueFromFile(OwnerPrefix + AssetDatabase.AssetPathToGUID(current), PATH.PERSISTENT_DATA) == owner)
                return current;
            string name = (material != null ? material.name : "Material") + "_" + property.TrimStart('_');
            foreach (char invalid in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
            string path = folder + "/" + name + ".png";
            for (int i = 1; System.IO.File.Exists(path) || System.IO.File.Exists(path + ".meta"); i++) path = folder + "/" + name + " " + i + ".png";
            return path;
        }

        internal static void Claim(Texture texture, Material material, string property)
        {
            string owner = Owner(material, property);
            string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(texture));
            if (owner != null && !string.IsNullOrEmpty(guid)) FileHelper.SaveValueToFile(OwnerPrefix + guid, owner, PATH.PERSISTENT_DATA);
        }
    }
}

namespace Thry.ThryEditor.Drawers
{
    public partial class ThryRGBAPackerDrawer
    {
        internal VisualElement CreateRetained(RetainedFields fields,ShaderTextureProperty property,MaterialInspectorView view)
        {
            string Text(string key, string fallback) => RetainedText.Get(fields.Model.Shader, key, fallback);
            Action<int, Action<InlinePackerChannelConfig>> change = (index, mutation) => RunRetainedPackerAction(() => ChangeRetainedChannel(index, mutation));
            _prop=property.MaterialProperty;
            _current=new ThryRGBAPackerData(); fields.Model.Shader.ActivateRetained(); Init(); LoadLabels();
            InitializeRetainedPacker(fields.Model, property);
            var root=new VisualElement { name = "texture-channel-inputs" }; root.AddToClassList("thry-packer");
            var heading = new VisualElement(); heading.AddToClassList("thry-packer-heading"); root.Add(heading);
            var headingLabel = new Label(Text("packer_channel_inputs", "Channel inputs")); headingLabel.AddToClassList("thry-packer-heading-label"); heading.Add(headingLabel);
            _retainedPackerMessage = new Label { name = "packer-error" }; _retainedPackerMessage.style.whiteSpace = WhiteSpace.Normal;
            _retainedPackerMessage.style.display = DisplayStyle.None; root.Add(_retainedPackerMessage);
            var channels=new[]{_current._input_r,_current._input_g,_current._input_b,_current._input_a};
            Undo.UndoRedoCallback refreshAfterUndo = RefreshRetainedPacker;
            fields.TrackVisible(root, RefreshRetainedPackerIfChanged);
            // Subscriptions follow panel attachment so temporary removal can safely reattach.
            root.RegisterCallback<AttachToPanelEvent>(e =>
            {
                Undo.undoRedoPerformed -= refreshAfterUndo;
                Undo.undoRedoPerformed += refreshAfterUndo;
                refreshAfterUndo();
            });
            var labels=new[]{_label1,_label2,_label3,_label4};
            for(int i=0;i<4;i++)
            {
                int channelIndex = i;
                if(labels[i]==null)continue;var input=channels[i];VisualElement value;
                var sourceRow=RetainedFields.Row("",out value);sourceRow.AddToClassList("thry-packer-source-row");root.Add(sourceRow);
                var detail=new Foldout {text=labels[i]+" channel options",value=false,name="packer-options-"+i};detail.AddToClassList("thry-packer-channel-options");root.Add(detail);
                RetainedUiState.Bind(detail, SectionLock.GetSourceShader(fields.Model.Shader.Materials[0].shader).name, property.MaterialProperty.name + ".packer-channel-" + i);
                // The assignment's caption is the disclosure control. The options still
                // occupy the full inspector grid below it when expanded.
                sourceRow.Q<Label>(className:"thry-property-label").RemoveFromHierarchy();
                var disclosure=new Button(()=>detail.value=!detail.value) {name="packer-options-toggle-"+i,tooltip="Show or hide "+labels[i]+" channel options"};
                disclosure.AddToClassList("thry-property-label");disclosure.AddToClassList("thry-texture-label");
                var caret=new Image {image=Resources.Load<Texture2D>("ThryToolbar/header-caret-" + (detail.value ? "down" : "right")),scaleMode=ScaleMode.ScaleToFit,pickingMode=PickingMode.Ignore};
                caret.AddToClassList("thry-header-icon");caret.AddToClassList("thry-texture-caret");disclosure.Add(caret);
                int outputIndex = _firstTextureIsRGB && i == 1 ? 3 : i;
                bool rgbSource = _firstTextureIsRGB && i == 0;
                string outputChannel = rgbSource ? "RGB" : "RGBA"[outputIndex].ToString();
                var badge = new Label(outputChannel) { pickingMode = PickingMode.Ignore };
                badge.AddToClassList("thry-packer-channel-badge"); badge.AddToClassList("thry-packer-channel-" + outputChannel.ToLowerInvariant()); disclosure.Add(badge);
                string channelCaption = ChannelCaption(labels[i], outputChannel, outputIndex);
                var caption=new Label(channelCaption) {pickingMode=PickingMode.Ignore};caption.AddToClassList("thry-texture-caption");disclosure.Add(caption);
                disclosure.tooltip = labels[i] + " · " + outputChannel + " output. Click to edit fallback, inversion, and remapping.";
                sourceRow.Insert(0,disclosure);
                disclosure.RegisterCallback<NavigationSubmitEvent>(e=>{e.PreventDefaultHandling();e.StopImmediatePropagation();detail.value=!detail.value;},TrickleDown.TrickleDown);
                detail.RegisterValueChangedCallback(e=>{if(e.target==detail)caret.image=Resources.Load<Texture2D>("ThryToolbar/header-caret-"+(e.newValue?"down":"right"));});
                var texture=new ObjectField {objectType=typeof(Texture2D),allowSceneObjects=false,name="packer-source-"+i};value.Add(texture);
                value.AddToClassList("thry-packer-source-value");
                fields.TrackVisible(texture,()=>{ texture.SetValueWithoutNotify(input.Source.Texture); texture.showMixedValue = RetainedChannelMixed(channelIndex, c => c.Source.Texture); });
                texture.RegisterValueChangedCallback(e=>change(channelIndex, c => c.Source.SetInputTexture(e.newValue as Texture2D)));
                fields.TextureAssetDisplay(texture, () => input.Source.Texture, () => RetainedChannelMixed(channelIndex, c => c.Source.Texture),
                    () => fields.Model.CanEdit(property), () => texture.value = null);
                texture.RegisterCallback<GeometryChangedEvent>(e => texture.EnableInClassList("thry-packer-source-compact", e.newRect.width < 210));
                VisualElement invertInput;
                var channelValues = Enum.GetValues(typeof(TexturePacker.TextureChannelIn)).Cast<TexturePacker.TextureChannelIn>().ToArray();
                var channel=new DropdownField((rgbSource ? new[] { "RGB" } : channelValues.Select(item => RetainedText.EnumCaption(typeof(TexturePacker.TextureChannelIn), item.ToString())).ToArray()).ToList(),0)
                    { name = "packer-source-channel-" + i, tooltip = "Source channel to read into the " + outputChannel + " output" };
                channel.AddToClassList("thry-packer-source-channel"); view.UseInspectorMenu(channel); value.Add(channel);
                channel.SetEnabled(!rgbSource);
                fields.TrackVisible(channel,()=> {
                    RetainedFields.SynchronizeValue(channel, rgbSource ? "RGB" : RetainedText.EnumCaption(typeof(TexturePacker.TextureChannelIn), input.Channel.ToString()), !rgbSource && RetainedChannelMixed(channelIndex, c => c.Channel));
                    channel.style.display = input.Source.Texture != null ? DisplayStyle.Flex : DisplayStyle.None;
                }, value);
                channel.RegisterValueChangedCallback(e=>{ if (!rgbSource && channel.index >= 0 && channel.index < channelValues.Length) change(channelIndex, c => c.Channel=channelValues[channel.index]); });
                var fallback = new FloatField { name = "packer-source-fallback-" + i, isDelayed = true,
                    tooltip = "Fallback value (0–1) used for the " + outputChannel + " output when no texture is assigned" };
                fallback.AddToClassList("thry-packer-source-fallback"); value.Add(fallback);
                fields.TrackVisible(fallback, () => {
                    fallback.SetValueWithoutNotify(input.Fallback);
                    fallback.showMixedValue = RetainedChannelMixed(channelIndex, c => c.Fallback);
                    fallback.style.display = input.Source.Texture == null ? DisplayStyle.Flex : DisplayStyle.None;
                }, value);
                fallback.RegisterValueChangedCallback(e => {
                    float next = float.IsNaN(e.newValue) ? 0 : Mathf.Clamp01(e.newValue);
                    fallback.SetValueWithoutNotify(next);
                    if (!fields.Model.CanEdit(property) || (input.Fallback == next && !RetainedChannelMixed(channelIndex, c => c.Fallback))) return;
                    change(channelIndex, c => c.Fallback = next);
                });
                detail.Add(RetainedFields.Row(Text("packer_invert", "Invert"),out invertInput));
                var invert=new Toggle();invertInput.Add(invert);fields.TrackVisible(invert,()=>{invert.SetValueWithoutNotify(input.Invert);invert.showMixedValue=RetainedChannelMixed(channelIndex,c=>c.Invert);});invert.RegisterValueChangedCallback(e=>change(channelIndex,c=>c.Invert=e.newValue));
                string[] remapKeys = { "input_min", "input_max", "output_min", "output_max" };
                string[] remapHints = {
                    "Source value mapped to Output Min. Default: 0.",
                    "Source value mapped to Output Max. Default: 1.",
                    "Output value produced at Input Min. Default: 0.",
                    "Output value produced at Input Max. Default: 1."
                };
                VisualElement remapInput = null;
                for (int component = 0; component < 4; component++)
                {
                    int remapComponent = component;
                    if (component % 2 == 0)
                    {
                        detail.Add(RetainedFields.Row(component == 0
                            ? Text("packer_remap_input", "Remap Input")
                            : Text("packer_remap_output", "Remap Output"), out remapInput));
                        remapInput.AddToClassList("thry-components");
                    }
                    var remap = new FloatField(component % 2 == 0 ? Text("packer_remap_min", "Min") : Text("packer_remap_max", "Max")) {
                        // Delayed: each change packs a preview that Undo keeps alive.
                        name = "packer-remap-" + remapKeys[component] + "-" + channelIndex, isDelayed = true,
                        tooltip = Text("packer_remap_" + remapKeys[component] + "_hint", remapHints[component])
                    };
                    remap.AddToClassList("thry-component");
                    if (component % 2 != 0) remap.AddToClassList("thry-component-spaced");
                    remapInput.Add(remap);
                    fields.TrackVisible(remap, () => {
                        remap.SetValueWithoutNotify(input.Remapping[remapComponent]);
                        remap.showMixedValue = RetainedChannelMixed(channelIndex, c => c.Remapping[remapComponent]);
                    });
                    remap.RegisterValueChangedCallback(e => change(channelIndex, c => c.Remapping[remapComponent] = e.newValue));
                }
            }
            var actions=new VisualElement();actions.AddToClassList("thry-components");actions.AddToClassList("thry-packer-actions");root.Add(actions);
            string[] names={"Merge","Revert","Clear"};Action[] callbacks={MergeRetainedPacker,RevertRetainedPacker,ClearRetainedPacker};
            for(int i=0;i<names.Length;i++)
            {
                int index=i;var button=new Button(()=>RunRetainedPackerAction(callbacks[index])) {text=Text("packer_" + names[i].ToLowerInvariant(), names[i]),name="packer-"+names[i].ToLowerInvariant()};button.style.flexGrow=1;actions.Add(button);
                fields.TrackVisible(button,()=>button.SetEnabled(fields.Model.CanEdit(property) && (index == 0 ? _current._hasConfigChanged : index == 1 ? _current._hasTextureChanged
                    : RetainedTargets().Any(m=>m.GetTexture(property.MaterialProperty.name)!=null)||channels.Any(c=>c.Source.Texture!=null))));
            }
            var advanced = new Button(() =>
            {
                fields.Model.Shader.ActivateRetained();
                if (!fields.Model.CanEdit(property)) return;
                var studio = TexturePacker.NodeGUI.Open(RetainedStudioConfig());
                // Set by the pack that runs right before each save.
                TexturePacker.TexturePackerConfig studioConfig = null;
                studio.OnChange += (packed, config) => studioConfig = config;
                // Preview stays in the studio; only a saved asset is assigned to the material.
                studio.OnSave += texture =>
                {
                    if (root.panel == null || !fields.Model.CanEdit(property)) return;
                    if (texture == null) return;
                    var inputs = RetainedInputsFromStudio(studioConfig);
                    fields.Model.Edit(property, p =>
                    {
                        var material = p.targets.OfType<Material>().FirstOrDefault();
                        if (material == null) return;
                        Undo.RegisterCompleteObjectUndo(material, "Save texture channels");
                        p.textureValue = texture;
                        // Inputs must match the texture, or the next inline edit repacks over it.
                        if (inputs != null)
                        {
                            for (int i = 0; i < inputs.Length; i++) SaveRetainedChannel(material, i, inputs[i]);
                            material.SetOverrideTag(SavedInputsTag, RetainedInputSignature(material));
                        }
                        else material.SetOverrideTag(SavedInputsTag, StudioOnlyInputs);
                        material.SetOverrideTag(PreviewStateTag, "");
                    }, true);
                    RefreshRetainedPacker();
                };
            }) { text = "Texture Studio", name = "open-texture-studio", tooltip = "Open Texture Studio for advanced channel packing." };
            advanced.AddToClassList("thry-packer-studio-action");
            heading.Add(advanced);
            root.RegisterCallback<DetachFromPanelEvent>(e=>{
                Undo.undoRedoPerformed -= refreshAfterUndo;
            });
            return root;
        }

        // Never matches an input signature.
        const string StudioOnlyInputs = "texture-studio";

        InlinePackerChannelConfig[] RetainedInputsFromStudio(TexturePacker.TexturePackerConfig config)
        {
            if (config?.Sources == null || config.Targets == null || config.Targets.Length != 4 || config.Connections == null) return null;
            if (config.KernelPreset != TexturePacker.KernelPreset.None) return null;
            if (config.ImageAdjust != null && !config.ImageAdjust.Equals(new TexturePacker.ImageAdjust())) return null;
            var outputs = new InlinePackerChannelConfig[4];
            var sourceIndices = new int[4];
            for (int output = 0; output < 4; output++)
            {
                var target = config.Targets[output];
                var routes = config.Connections.Where(c => c.FromTextureIndex >= 0 && (int)c.ToChannel == output).ToArray();
                if (routes.Length > 1) return null;
                var input = new InlinePackerChannelConfig { Invert = target.Invert == TexturePacker.InvertMode.Invert, Fallback = target.Fallback };
                sourceIndices[output] = -1;
                if (routes.Length == 1)
                {
                    var route = routes[0];
                    if (route.FromTextureIndex >= config.Sources.Length) return null;
                    var source = config.Sources[route.FromTextureIndex];
                    if (source != null && source.InputType != TexturePacker.InputType.Texture) return null;
                    if (source != null && source.Fit != TexturePacker.SourceFit.Stretch) return null;
                    if (source != null) input.Source = source;
                    input.Channel = route.FromChannel;
                    input.Remapping = route.RemappingMode == TexturePacker.RemapMode.None ? s_RemappingDefault
                        : route.RemappingMode == TexturePacker.RemapMode.Invert ? new Vector4(0, 1, 1, 0) : route.Remapping;
                    sourceIndices[output] = route.FromTextureIndex;
                }
                outputs[output] = CopyChannel(input);
            }
            if (!_firstTextureIsRGB) return outputs;
            // RGB mode: one input feeds RGB, the second feeds alpha.
            for (int output = 0; output < 3; output++)
            {
                var channel = outputs[output];
                if (sourceIndices[output] != sourceIndices[0] || channel.Invert != outputs[0].Invert || channel.Fallback != outputs[0].Fallback
                    || channel.Remapping != outputs[0].Remapping) return null;
                if (sourceIndices[output] >= 0 && channel.Channel != (TexturePacker.TextureChannelIn)output) return null;
            }
            return new[] { outputs[0], outputs[3] };
        }

        static string ChannelCaption(string label, string channel, int index)
        {
            string caption = label.Trim();
            string fullName = new[] { "Red", "Green", "Blue", "Alpha" }[index];
            foreach (string prefix in new[] { channel, fullName })
            {
                if (caption.Equals(prefix, StringComparison.OrdinalIgnoreCase)) return "Source";
                if (caption.StartsWith(prefix + " ", StringComparison.OrdinalIgnoreCase)) return caption.Substring(prefix.Length).TrimStart();
            }
            return caption;
        }
    }
}
