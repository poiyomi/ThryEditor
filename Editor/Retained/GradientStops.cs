using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    // Unity's GradientMode cannot store custom interpolation. Keep the keys and presets native,
    // and store EvenLab alongside the gradient in the texture or packer settings.
    internal sealed class GradientStops : IDisposable
    {
        readonly Gradient _gradient;
        readonly object _editor;
        readonly Action _changed;
        readonly bool _linear;
        readonly DropdownField _mode;
        readonly IMGUIContainer _stops;
        readonly GradientPreview _preview = new GradientPreview();

        internal bool EvenLab { get; private set; }

        internal GradientStops(VisualElement parent, object editor, Gradient gradient, bool linear, bool evenLab, Action changed)
        {
            _gradient = gradient;
            _editor = editor;
            _linear = linear;
            _changed = changed;
            var choices = new List<string>
            {
                RetainedText.Get("gradient_blend", "Blend (Classic)"),
                RetainedText.Get("gradient_fixed", "Fixed"),
                RetainedText.Get("gradient_perceptual", "Perceptual Blend (OKLab)"),
                "EvenLab"
            };
            _mode = new DropdownField(RetainedText.Get("mode", "Mode"), choices, 0) { name = "gradient-mode" };
            RetainedWindow.Dropdown(_mode);
            parent.Add(_mode);
            _stops = new IMGUIContainer(Draw) { name = "gradient-stop-editor" };
            _stops.style.height = 106;
            _stops.style.flexShrink = 0;
            parent.Add(_stops);
            Sync(evenLab);
            _mode.RegisterValueChangedCallback(e =>
            {
                EvenLab = _mode.index == 3;
                GradientKeyColors.SetMode(_editor, _gradient, EvenLab ? GradientMode.Blend : (GradientMode)_mode.index);
                Changed();
            });
        }

        internal void Sync(bool evenLab)
        {
            EvenLab = evenLab;
            if (evenLab) GradientKeyColors.SetMode(_editor, _gradient, GradientMode.Blend);
            _mode.SetValueWithoutNotify(_mode.choices[evenLab ? 3 : (int)_gradient.mode]);
            _stops.MarkDirtyRepaint();
        }

        void Changed()
        {
            _stops.MarkDirtyRepaint();
            _changed?.Invoke();
        }

        void Draw()
        {
            // Clip Unity's 24-point mode row. The key handles and color picker keep their native layout.
            var bounds = GUILayoutUtility.GetRect(0, 10000, 106, 106);
            GUI.BeginGroup(bounds);
            try
            {
                // Unity initializes a new key from its own interpolation. Sample the visible ramp instead.
                var before = EvenLab && Event.current.type == EventType.MouseDown && Event.current.button == 0
                    ? new EvenLabGradient(_gradient, _linear) : null;
                EditorGUI.BeginChangeCheck();
                GradientKeyColors.OnGUI(_editor, new Rect(0, -24, bounds.width, 130), Changed);
                if (before != null && _gradient.colorKeys.Length > before.KeyCount)
                    GradientKeyColors.ColorNewKey(_editor, before);
                if (EditorGUI.EndChangeCheck()) Changed();
                if (EvenLab && Event.current.type == EventType.Repaint)
                    EditorGUI.DrawTextureTransparent(new Rect(1, 17, bounds.width - 2, 46),
                        _preview.Get(_gradient, _linear), ScaleMode.StretchToFill);
            }
            finally { GUI.EndGroup(); }
        }

        public void Dispose() => _preview.Dispose();
    }

    internal sealed class GradientPreview : IDisposable
    {
        Texture2D _texture;
        Gradient _last;

        internal Texture2D Get(Gradient gradient, bool linear)
        {
            if (_texture != null && gradient.Equals(_last)) return _texture;
            if (_texture == null)
                _texture = new Texture2D(512, 1, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp
                };
            _last = new Gradient { mode = gradient.mode, colorSpace = gradient.colorSpace };
            _last.SetKeys(gradient.colorKeys, gradient.alphaKeys);
            var ramp = new EvenLabGradient(gradient, linear);
            var pixels = new Color[_texture.width];
            for (int i = 0; i < pixels.Length; ++i)
            {
                var color = ramp.Evaluate((float)i / (pixels.Length - 1));
                pixels[i] = linear ? color.gamma : color;
            }
            _texture.SetPixels(pixels);
            _texture.Apply(false);
            return _texture;
        }

        public void Dispose()
        {
            if (_texture != null) UnityEngine.Object.DestroyImmediate(_texture);
        }
    }
}
