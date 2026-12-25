using UnityEngine;

namespace Thry.ThryEditor
{
    /// <summary>Interpolate the color keys in EvenLab. Opacity follows the gradient's own alpha keys.</summary>
    public sealed class EvenLabGradient
    {
        readonly Gradient _gradient;
        readonly GradientColorKey[] _keys;
        readonly Vector3[] _lab;
        readonly bool _linear;

        // Convert once per key, even when a large texture samples the ramp many times.
        // The material editor uses linear keys. Unity's default GradientField uses sRGB keys.
        public EvenLabGradient(Gradient gradient, bool linearKeys)
        {
            _gradient = gradient;
            _linear = linearKeys;
            _keys = gradient.colorKeys;
            _lab = new Vector3[_keys.Length];
            for (int i = 0; i < _keys.Length; ++i)
                _lab[i] = FromLinear(_linear ? _keys[i].color : _keys[i].color.linear);
        }

        internal int KeyCount => _keys.Length;

        public Color Evaluate(float time)
        {
            int left = 0;
            while (left + 1 < _keys.Length && time >= _keys[left + 1].time) ++left;
            Color color = _keys[left].color;
            if (time > _keys[left].time && left + 1 < _keys.Length)
            {
                float t = Mathf.InverseLerp(_keys[left].time, _keys[left + 1].time, time);
                color = ToLinear(Vector3.LerpUnclamped(_lab[left], _lab[left + 1], t));
                if (!_linear) color = color.gamma;
            }
            color.a = _gradient.Evaluate(time).a;
            return color;
        }

        // Evenlab 0.1, https://meetevenlab.vercel.app/ (MIT, see notice below).
        static float Curve(float cone, float threshold, float shift, float slope)
        {
            float above = Mathf.Max(cone, threshold);
            return Mathf.Pow(above, 1f / 3f) * Mathf.Pow(2f, shift) + slope * (cone - above);
        }

        static Vector3 FromLinear(Color rgb)
        {
            float x = Curve(rgb.r + 1.232229225f * rgb.g + 0.1204288298f * rgb.b, 0.02083620238f, 1.564933086f, 13.02441325f);
            float y = Curve(rgb.r + 3.363299578f * rgb.g + 0.3395064565f * rgb.b, 0.0416501744f, -0.5303824713f, 1.920760265f);
            float z = Curve(rgb.r + 3.725147433f * rgb.g + 9.250384824f * rgb.b, 0.1237736261f, -1.991839998f, 0.3374347068f);
            var ab = new Vector2(x - 3.914310345f * y + z, 0.05118170267f * x + 1.447931034f * y - 3.106010568f * z);
            ab *= 1.3f / (1f + 1.5f * ab.magnitude);
            return new Vector3(y - 0.16f, ab.x, ab.y);
        }

        // Sweep a theme slider in perceived hue, using the same EvenLCh correction as the shader.
        // The source hue is constant for the whole track, so solve it just once.
        internal static System.Func<float, Color> HueSamples(Color rgb)
        {
            Vector3 lab = FromLinear(rgb);
            float chroma = new Vector2(lab.y, lab.z).magnitude;
            if (chroma <= 1e-6f) return t => rgb.gamma;
            float open = chroma / Mathf.Max(1.3f - 1.5f * chroma, 0.1f);
            var k = (open / (1 + open)) * new Vector4(-0.0292f, -0.1398f, -0.0754f, -0.5594f)
                + (lab.x - 0.5f) * new Vector4(0.0557f, -0.0988f, -0.2376f, 0.1603f);
            float Angle(float hue, out float derivative)
            {
                float s = Mathf.Sin(hue), c = Mathf.Cos(hue);
                float blue = k.w * Mathf.Exp(-4f - 4f * s);
                derivative = 1 + k.y * s - k.z * c + 4 * c * blue;
                return hue - k.x - k.y * c - k.z * s - blue;
            }
            float angle = Mathf.Atan2(lab.z, lab.y), source = angle;
            for (int i = 0; i < 4; ++i)
                source -= (Angle(source, out float derivative) - angle) / derivative;

            return t =>
            {
                float target = Angle(source + t * (2 * Mathf.PI), out _);
                return ToLinear(new Vector3(lab.x, chroma * Mathf.Cos(target), chroma * Mathf.Sin(target))).gamma;
            };
        }

        static float Uncurve(float root)
        {
            float above = Mathf.Max(root, 0.5773502692f);
            return above * (above * above - 1f) + root;
        }

        static Color ToLinear(Vector3 lab)
        {
            float lightness = lab.x * 2.405626122f + 0.3849001795f;
            var ab = new Vector2(lab.y, lab.z);
            ab /= Mathf.Max(1.3f - 1.5f * ab.magnitude, 0.1f);
            float x = Uncurve(lightness + 0.6976591292f * ab.x + 0.224615826f * ab.y);
            float y = Uncurve(lightness);
            float z = Uncurve(lightness + 0.07469885627f * ab.x - 1.459483612f * ab.y);
            return new Color(
                Mathf.Max(0, 0.1708838829f * x - 0.1253171376f * y + 0.0004527275536f * z),
                Mathf.Max(0, -0.05101752945f * x + 0.1044878637f * y - 0.007450861374f * z),
                Mathf.Max(0, 0.002071690675f * x - 0.02853022491f * y + 0.07247800709f * z));
        }
    }
}

/*
MIT License

Copyright (c) 2026 The Evenlab authors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/
