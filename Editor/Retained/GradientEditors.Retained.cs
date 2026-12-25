using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    public partial class GradientEditor2
    {
        public void CreateGUI()
        {
            if (_gradient == null) return;
            _stops?.Dispose();
            ReleaseGradientLibrary(_gradientLibary);
            var root = rootVisualElement; root.Clear(); RetainedWindow.Style(root);
            root.AddToClassList("thry-dialog"); root.AddToClassList("thry-gradient-editor");
            minSize = new Vector2(320, _fixedOutput ? 370 : 450);
            var title = new Label(RetainedText.Get("create_gradient_texture", "Create gradient texture")); title.AddToClassList("thry-title"); root.Add(title);
            var content = new ScrollView(ScrollViewMode.Vertical) { name = "gradient-content" };
            content.style.flexGrow = 1; content.style.flexShrink = 1; root.Add(content);
            content.Add(CreateGradientSurface());
            var direction = new DropdownField(RetainedText.Get("direction", "Direction"), new[] { RetainedText.Get("horizontal", "Horizontal"), RetainedText.Get("vertical_up", "Vertical up"), RetainedText.Get("vertical_down", "Vertical down") }.ToList(), _outputDirection) { name = "gradient-direction" };
            direction.tooltip = RetainedText.Get("gradient_direction_hint", "Direction from the first color stop to the last. Editable dimensions rotate with the gradient; shader-fixed dimensions stay unchanged.");
            RetainedWindow.Dropdown(direction); content.Add(direction);
            direction.RegisterValueChangedCallback(e =>
            {
                bool rotated = (_outputDirection == 0) != (direction.index == 0);
                _outputDirection = direction.index;
                if (rotated && _allowSizeSelection)
                {
                    _textureSize = new Vector2Int(_textureSize.y, _textureSize.x);
                    root.Q<Vector2IntField>("gradient-size")?.SetValueWithoutNotify(_textureSize);
                }
            });
            if (_allowSizeSelection)
            {
                var size = new Vector2IntField(RetainedText.Get("texture_size", "Texture size")) { name = "gradient-size", value = _textureSize }; content.Add(size);
                size.RegisterValueChangedCallback(e => { _textureSize = new Vector2Int(Mathf.Clamp(e.newValue.x, Mathf.Max(1, _textureSizeMin.x), Mathf.Max(1, _textureSizeMax.x)), Mathf.Clamp(e.newValue.y, Mathf.Max(1, _textureSizeMin.y), Mathf.Max(1, _textureSizeMax.y))); size.SetValueWithoutNotify(_textureSize); });
            }
            if (_fixedOutput)
            {
                var summary = new Label(_textureSize.x + " × " + _textureSize.y + " · " + _outputSettings.filterMode + " · " + _outputSettings.wrapMode);
                summary.name = "gradient-fixed-settings"; summary.AddToClassList("thry-muted"); content.Add(summary);
                var hint = new Label(RetainedText.Get("gradient_fixed_settings", "Texture settings are fixed by this shader.")); hint.AddToClassList("thry-muted"); content.Add(hint);
            }
            else
            {
                var filter = new DropdownField(RetainedText.Get("filtering", "Filtering"), Enum.GetNames(typeof(FilterMode)).Select(name => RetainedText.EnumCaption(typeof(FilterMode), name)).ToList(), (int)_outputSettings.filterMode) { name = "gradient-filter" };
                RetainedWindow.Dropdown(filter); content.Add(filter);
                filter.RegisterValueChangedCallback(e => _outputSettings.filterMode = (FilterMode)filter.index);
                var wrap = new DropdownField(RetainedText.Get("wrap", "Wrap"), Enum.GetNames(typeof(TextureWrapMode)).Select(name => RetainedText.EnumCaption(typeof(TextureWrapMode), name)).ToList(), (int)_outputSettings.wrapMode) { name = "gradient-wrap" };
                RetainedWindow.Dropdown(wrap); content.Add(wrap);
                wrap.RegisterValueChangedCallback(e => _outputSettings.wrapMode = (TextureWrapMode)wrap.index);
                var aniso = new SliderInt(RetainedText.Get("anisotropy", "Anisotropy"), 0, 16) { name = "gradient-anisotropy", value = _outputSettings.ansioLevel, showInputField = true };
                aniso.tooltip = RetainedText.Get("anisotropy_help", "Texture filtering quality at oblique viewing angles."); content.Add(aniso);
                aniso.RegisterValueChangedCallback(e => _outputSettings.ansioLevel = e.newValue);
            }
            bool missingTarget = _onTextureApply == null;
            if (missingTarget)
            {
                var hint = new Label(RetainedText.Get("gradient_reopen", "Scripts reloaded. Reopen Gradient from the texture card to create its texture."));
                hint.style.whiteSpace = WhiteSpace.Normal; hint.AddToClassList("thry-muted"); root.Add(hint);
            }
            var error = new HelpBox("", HelpBoxMessageType.Error) { name = "gradient-error" };
            error.style.display = DisplayStyle.None; root.Add(error);
            var actions = new VisualElement(); actions.AddToClassList("thry-components"); actions.AddToClassList("thry-dialog-actions"); root.Add(actions);
            var apply = new Button { text = RetainedText.Get("create_texture", "Create texture"), name = "apply-gradient" }; apply.AddToClassList("thry-primary-action"); actions.Add(apply);
            apply.clicked += () =>
            {
                if (_canApply != null && !_canApply()) return;
                try { Apply(); Close(); }
                catch (Exception exception)
                {
                    error.text = RetainedText.Get("gradient_save_failed", "Could not save the gradient. Your draft is still available.") + "\n" + exception.Message;
                    error.style.display = DisplayStyle.Flex;
                    apply.text = RetainedText.Get("retry", "Retry");
                }
            };
            apply.SetEnabled(!missingTarget);
            if (_canApply != null)
            {
                apply.SetEnabled(_canApply());
                var availability = apply.schedule.Execute(() => apply.SetEnabled(_canApply())).Every(200);
                apply.RegisterCallback<DetachFromPanelEvent>(e => availability.Pause());
                apply.RegisterCallback<AttachToPanelEvent>(e => availability.Resume());
            }
            actions.Add(new Button(Close) { text = RetainedText.Get("cancel", "Cancel"), name = "cancel-gradient" });
            RetainedWindow.Shortcuts(root, Close);
        }

        VisualElement CreateGradientSurface()
        {
            try
            {
                _gradientEditor = GetGradientEditor(_gradient);
                _gradientLibary = GetGradientLibary((index, preset) =>
                {
                    var selected = preset as Gradient;
                    if (selected == null) return;
                    _gradient.SetKeys(selected.colorKeys, selected.alphaKeys); _gradient.mode = selected.mode;
                    SetGradient(_gradientEditor, _gradient);
                    _stops?.Sync(_outputSettings.evenLabGradient);
                    Repaint();
                });
                if (GradientEditorGUI != null && PresetLibraryOnGUI != null)
                {
                    var surface = new VisualElement { name = "gradient-creation-surface" };
                    // Unity owns the stop handles, color/opacity editing and preset
                    // library. Keep these inside the same window as output settings.
                    _stops = new GradientStops(surface, _gradientEditor, _gradient, true, _outputSettings.evenLabGradient,
                        () => _outputSettings.evenLabGradient = _stops.EvenLab);
                    var library = new Foldout { text = RetainedText.Get("presets", "Presets"), name = "gradient-presets", value = false };
                    RetainedUiState.Bind(library, "GradientEditor", "presets"); surface.Add(library);
                    var presets = new IMGUIContainer(() => DrawNativeGradient(PresetLibraryOnGUI, _gradientLibary,
                        GUILayoutUtility.GetRect(0, 10000, 150, 150), _gradient)) { name = "gradient-preset-library" };
                    presets.style.height = 150; presets.style.flexShrink = 0; library.Add(presets);
                    return surface;
                }
            }
            catch (Exception e) when (e is MemberAccessException || e is ArgumentException || e is TargetInvocationException || e is NullReferenceException)
            {
                // Unity's internal editor can vary by version. The supported field
                // remains available if that editor cannot be embedded.
                _gradientEditor = null; _gradientLibary = null;
            }
            var field = new ThryGradientField { value = _gradient, colorSpace = ColorSpace.Linear, EvenLab = _outputSettings.evenLabGradient };
            field.AddToClassList("thry-gradient-preview");
            field.tooltip = RetainedText.Get("gradient_edit_hint", "Click to edit gradient colors and opacity.");
            field.RegisterValueChangedCallback(e => { _gradient = e.newValue; _outputSettings.evenLabGradient = field.EvenLab; });
            return field;
        }

        static void DrawNativeGradient(MethodInfo method, object editor, Rect rect, Gradient gradient = null)
        {
            try { method.Invoke(editor, gradient == null ? new object[] { rect } : new object[] { rect, gradient }); }
            catch (TargetInvocationException e) when (e.InnerException is ExitGUIException) { throw e.InnerException; }
        }
    }
}
