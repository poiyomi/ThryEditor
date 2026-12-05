using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Thry.ThryEditor.Helpers;
using UnityEditor;
using UnityEngine;

namespace Thry.ThryEditor
{
    // What the text field knows about a font texture: the character in each of its 16 x 16 cells, and how far each
    // one moves the pen, in 64ths of a cell. A font image can carry both in a text chunk. Without one the cells are
    // taken to hold Latin-1 and the advances are measured from the ink.
    public sealed class ThryTextFont
    {
        public const int Lines = 4;
        public const string Keyword = "PoiyomiFont", FieldKeyword = "PoiyomiFontField";

        public readonly float[] Advances = new float[256];
        public int[] Characters;
        public float Origin, Range;
        // Set when the font's alpha holds a distance field for wide shadows: the margin around each letter there, in 64ths of a cell.
        public float Field;
        Dictionary<int, int> cells;

        static readonly Dictionary<int, (Hash128 Hash, ThryTextFont Font)> Cache = new Dictionary<int, (Hash128, ThryTextFont)>();
        static readonly Dictionary<int, ThryTextFont> Registered = new Dictionary<int, ThryTextFont>();
        static ThryTextFont none;

        public static ThryTextFont Get(Texture texture)
        {
            if (texture == null)
            {
                if (none == null)
                {
                    none = new ThryTextFont();
                    for (int code = 0; code < 256; code++) none.Advances[code] = 45;
                }
                return none;
            }
            int id = texture.GetObjectId();
            if (Registered.TryGetValue(id, out var font)) return font;
            if (Cache.TryGetValue(id, out var cached) && cached.Hash == texture.imageContentsHash) return cached.Font;
            font = FromFile(texture, out float field) ?? Measure(texture);
            font.Field = field;
            Cache[id] = (texture.imageContentsHash, font);
            return font;
        }

        public static float FieldOf(Texture texture)
        {
            if (texture != null && Registered.TryGetValue(texture.GetObjectId(), out var font)) return font.Field;
            FromFile(texture, out float field);
            return field;
        }

        // For a font texture that is not an asset, such as a preview.
        public static void Register(Texture texture, ThryTextFont font) { if (texture != null && font != null) Registered[texture.GetObjectId()] = font; }

        public static void Unregister(Texture texture) { if (texture != null) Registered.Remove(texture.GetObjectId()); }

        public static ThryTextFont Parse(string text)
        {
            var parts = (text ?? "").Split(' ');
            if (parts.Length < 3 || parts[0] != "1") return null;
            var font = new ThryTextFont { Characters = new int[256] };
            float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out font.Range);
            float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out font.Origin);
            for (int i = 3; i < parts.Length; i++)
            {
                var entry = parts[i].Split(':');
                if (entry.Length != 3 || !int.TryParse(entry[0], out int cell) || cell < 1 || cell > 255) continue;
                if (!int.TryParse(entry[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int character) || !int.TryParse(entry[2], out int advance)) continue;
                font.Characters[cell] = character;
                font.Advances[cell] = advance;
            }
            float space = font.Advances[' '] > 0 ? font.Advances[' '] : 20;
            for (int cell = 0; cell < 256; cell++) if (font.Advances[cell] <= 0) font.Advances[cell] = space;
            return font;
        }

        static ThryTextFont FromFile(Texture texture, out float field)
        {
            field = 0;
            string path = AssetDatabase.GetAssetPath(texture);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return null;
            string described = null;
            try
            {
                using (var stream = File.OpenRead(path))
                {
                    var head = new byte[8];
                    if (stream.Read(head, 0, 8) < 8) return null;
                    while (stream.Read(head, 0, 8) == 8)
                    {
                        int length = head[0] << 24 | head[1] << 16 | head[2] << 8 | head[3];
                        string type = Encoding.ASCII.GetString(head, 4, 4);
                        if (type == "IDAT" || type == "IEND" || length < 0) break;
                        if (type != "tEXt" || length > 1 << 20) { stream.Seek(length + 4L, SeekOrigin.Current); continue; }
                        var body = new byte[length];
                        if (stream.Read(body, 0, length) < length) break;
                        stream.Seek(4, SeekOrigin.Current);
                        string text = Encoding.ASCII.GetString(body);
                        if (text.StartsWith(Keyword + "\0", StringComparison.Ordinal)) described = text.Substring(Keyword.Length + 1);
                        else if (text.StartsWith(FieldKeyword + "\0", StringComparison.Ordinal)) float.TryParse(text.Substring(FieldKeyword.Length + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out field);
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return described != null ? Parse(described) : null;
        }

        // A font draws its letters after the same empty margin, so a line is set from the origin, just inside that
        // margin. A letter's advance runs from the origin to where its ink ends, plus the gap it starts with.
        static ThryTextFont Measure(Texture texture)
        {
            const int cell = 64, size = cell * 16, gap = 4;
            var font = new ThryTextFont();
            var advances = font.Advances;
            var target = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var previous = RenderTexture.active;
            var pixels = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            Graphics.Blit(texture, target);
            RenderTexture.active = target;
            pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
            var colors = pixels.GetPixels32();
            UnityEngine.Object.DestroyImmediate(pixels);
            var left = new int[256];
            var right = new int[256];
            for (int code = 1; code < 256; code++)
            {
                left[code] = cell; right[code] = -1;
                int x0 = (code - 1) % 16 * cell, y0 = size - cell - (code - 1) / 16 * cell;
                for (int y = 0; y < cell; y++)
                    for (int x = 0; x < cell; x++)
                    {
                        var c = colors[(y0 + y) * size + x0 + x];
                        if (Mathf.Max(Mathf.Min(c.r, c.g), Mathf.Min(Mathf.Max(c.r, c.g), c.b)) < 128) continue;
                        if (x < left[code]) left[code] = x;
                        if (x > right[code]) right[code] = x;
                    }
            }
            // A few letters, such as j, hang into the margin, so the lowest tenth is skipped.
            var margins = Enumerable.Range('0', 'z' - '0' + 1).Where(code => char.IsLetterOrDigit((char)code) && right[code] >= 0).Select(code => left[code]).OrderBy(x => x).ToArray();
            int margin = margins.Length > 0 ? margins[margins.Length / 10] : 0;
            font.Origin = Mathf.Max(margin - gap / 2, 0);
            for (int code = 1; code < 256; code++)
                if (right[code] >= 0) advances[code] = Mathf.Clamp(right[code] + 1 - font.Origin + Mathf.Max(left[code] - margin, 0) + gap / 2, 1, cell - font.Origin);
            // A space has no ink. Fonts that give every letter one advance use it for the space too.
            float space = advances['i'] > 0 && advances['M'] - advances['i'] < 3 ? advances['M'] : advances['n'] * .5f;
            if (space <= 0) space = 20;
            for (int code = 0; code < 256; code++) if (advances[code] == 0) advances[code] = space;
            return font;
        }

        public int Cell(int character)
        {
            if (Characters == null) return character < ' ' || character > 255 || (character >= 127 && character < 160) ? 0 : character;
            if (character == ' ') return ' ';
            if (cells == null)
            {
                cells = new Dictionary<int, int>();
                for (int cell = 255; cell > 0; cell--) if (Characters[cell] != 0) cells[Characters[cell]] = cell;
            }
            return cells.TryGetValue(character, out int found) ? found : 0;
        }

        public string Character(int cell)
        {
            if (cell < 1 || cell > 255) return " ";
            int character = Characters == null ? cell : Characters[cell];
            return character < ' ' || (character >= 0xD800 && character < 0xE000) || character > 0x10FFFF ? " " : char.ConvertFromUtf32(character);
        }

        // Live text gives every letter the widest letter's advance, so any text fits its slots.
        public int LiveAdvance()
        {
            float widest = 0;
            for (int code = '0'; code <= 'z'; code++) if (char.IsLetterOrDigit((char)code)) widest = Mathf.Max(widest, Advances[code]);
            return Mathf.Clamp(Mathf.RoundToInt(widest), 1, 64);
        }

        // Each component is one letter: its cell, plus 256 times its place. The place is the line times 4096 plus
        // the letter's start along the line in 64ths of a font cell. Widths are in the same 64ths. Live text
        // stores the bare cell, because every letter is the same live advance wide.
        public void Pack(string text, Vector4[] packed, out Vector4 widths, int live = 0)
        {
            widths = new Vector4(0, -1, -1, -1);
            int line = 0, count = 0, pen = 0;
            text = text ?? "";
            for (int i = 0; i < text.Length; i++)
            {
                int character = text[i];
                if (character == '\n')
                {
                    if (line == Lines - 1) break;
                    widths[++line] = 0; pen = 0; continue;
                }
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) character = char.ConvertToUtf32(text[i], text[++i]);
                if (character < ' ' || count == packed.Length * 4) continue;
                int cell = Cell(character);
                if (cell == 0) cell = Cell('?');
                if (cell == 0) cell = '?';
                int advance = live > 0 ? live : Mathf.Clamp(Mathf.RoundToInt(Advances[cell]), 1, 64);
                if (pen + advance > 4032) continue;
                packed[count >> 2][count & 3] = live > 0 ? cell : cell + 256 * (line * 4096 + pen);
                pen += advance; count++; widths[line] = pen;
            }
        }

        public string Unpack(Vector4[] packed, Vector4 widths, int live = 0)
        {
            var text = new StringBuilder();
            int line = 0;
            if (live > 0)
            {
                int slot = 0;
                for (; line < Lines && widths[line] >= 0; line++)
                {
                    if (line > 0) text.Append('\n');
                    for (int end = Mathf.Min(slot + Mathf.RoundToInt(widths[line] / live), packed.Length * 4); slot < end; slot++)
                        text.Append(Character(Mathf.RoundToInt(packed[slot >> 2][slot & 3])));
                }
                return text.ToString();
            }
            for (int index = 0; index < packed.Length * 4; index++)
            {
                int letter = Mathf.RoundToInt(packed[index >> 2][index & 3]);
                if (letter <= 0) break;
                for (; line < Mathf.Min(letter >> 20, Lines - 1); line++) text.Append('\n');
                text.Append(Character(letter & 255));
            }
            for (; line < Lines - 1 && widths[line + 1] >= 0; line++) text.Append('\n');
            return text.ToString();
        }

        public static string Read(Material material, Texture texture, string[] vectors, string lines, string advance)
        {
            var packed = vectors.Select(v => material.HasProperty(v) ? material.GetVector(v) : Vector4.zero).ToArray();
            var widths = material.HasProperty(lines) ? material.GetVector(lines) : new Vector4(0, -1, -1, -1);
            return Get(texture).Unpack(packed, widths, material.HasProperty(advance) ? Mathf.RoundToInt(material.GetFloat(advance)) : 0);
        }

        public static void Write(Material material, Texture texture, string text, string[] vectors, string lines, string inset, string advance, bool live)
        {
            var font = Get(texture);
            var packed = new Vector4[vectors.Length];
            int liveAdvance = live ? font.LiveAdvance() : 0;
            font.Pack(text, packed, out Vector4 widths, liveAdvance);
            for (int i = 0; i < vectors.Length; i++) if (material.HasProperty(vectors[i])) material.SetVector(vectors[i], packed[i]);
            if (material.HasProperty(lines)) material.SetVector(lines, widths);
            if (material.HasProperty(inset)) material.SetFloat(inset, font.Origin);
            if (material.HasProperty(advance)) material.SetFloat(advance, liveAdvance);
        }
    }
}
