using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Thry.ThryEditor.Helpers
{
    /// <summary>
    /// Preserves a material's Rendering Preset when its shader is swapped.
    /// </summary>
    public static class RenderingPresets
    {
        const string TAG_PREFIX_PARKED_VALUE = "thry_rendering_preset_";
        // Identifies the shader the material's current preset value belongs to. See GetPresetIdentity.
        const string TAG_OWNER = "thry_rendering_preset_owner";
        // What a preset's actions can't bring back once the material has been on a shader with another preset
        // property: "queue|RenderType|VRCFallback|identity". See Park.
        const string TAG_PREFIX_PARKED_STATE = "thry_render_state_";
        static readonly string[] s_actionKeysWithoutProperty = { "render_queue", "render_type", "preview_type", "ignore_projector" };

        /// <summary>
        /// Property names treated as a shader's rendering preset, most specific first. Other packages can add their
        /// own names here if a shader calls its preset something else.
        /// </summary>
        public static readonly List<string> PresetPropertyNames = new List<string>
        {
            ShaderEditor.PROPERTY_NAME_IN_SHADER_PRESETS, "_GrabMode", "_ProjectionType"
        };

        /// <summary>
        /// Suffixes of the shader families that keep the render state their preset writes in properties of their own
        /// (_SrcBlendGrab on a grab pass shader). Other packages can add theirs here.
        /// </summary>
        public static readonly List<string> OwnStateSuffixes = new List<string> { "Grab", "Projection" };

        /// <summary>
        /// The name the shader keeps a render state property under: its family's own copy if it has one, the shared
        /// name otherwise.
        /// </summary>
        public static string GetStateName(Shader shader, string name)
        {
            if (shader == null || shader.FindPropertyIndex(name) >= 0) return name;
            foreach (string suffix in OwnStateSuffixes)
            {
                if (shader.FindPropertyIndex(name + suffix) >= 0) return name + suffix;
            }
            return name;
        }

        /// <summary>
        /// The preset property of the shader the editor currently has collected, or null if it has none.
        /// </summary>
        public static ShaderProperty FindPresetProperty(ShaderEditor editor)
        {
            if (editor == null || editor.PropertyDictionary == null) return null;

            foreach (string name in PresetPropertyNames)
            {
                if (editor.PropertyDictionary.TryGetValue(name, out ShaderProperty property) && property.MaterialProperty != null) return property;
            }
            return null;
        }

        /// <summary>
        /// Parks the preset value of the shader that is being swapped away from, so that swapping back to it can
        /// restore the value instead of leaving the user with whatever the detour left behind.
        /// Call this before the new shader is assigned, while the old shader's properties are still the live ones.
        /// A shader with another preset property (a grab pass's _GrabMode, a projection's _ProjectionType) keeps its render state in
        /// properties of its own, so the detour leaves this shader's untouched. The render queue, render type and
        /// fallback are shared by every shader, and are parked here for ApplyAfterSwap to put back.
        /// </summary>
        public static void Park(ShaderEditor editor, Material material, Shader shaderBeingLeft, Shader newShader = null)
        {
            if (material == null || shaderBeingLeft == null || ShaderOptimizer.IsMaterialLocked(material)) return;

            ShaderProperty preset = FindPresetProperty(editor);
            if (preset == null || !material.HasProperty(preset.MaterialProperty.name)) return;

            float value = material.GetNumber(preset.MaterialProperty);
            string identity = GetPresetIdentity(preset);
            material.SetOverrideTag(GetParkedValueTag(shaderBeingLeft), value.ToString(CultureInfo.InvariantCulture));
            material.SetOverrideTag(TAG_OWNER, identity);

            string name = preset.MaterialProperty.name;
            string nextName = GetPresetName(newShader);
            if (newShader == null || nextName == name) return;

            Dictionary<string, string> tags = MaterialHelper.GetOwnOverrideTags(material, "RenderType");
            tags.TryGetValue("RenderType", out string renderType);
            material.SetOverrideTag(TAG_PREFIX_PARKED_STATE + name, string.Join("|",
                MaterialHelper.GetRawRenderQueue(material).ToString(CultureInfo.InvariantCulture), renderType ?? string.Empty,
                material.GetTag("VRCFallback", false, string.Empty), identity));

            // What the next shader parked earlier is void if this shader's preset writes the same properties.
            if (nextName != null && WritesSameProperties(preset.Options?.on_value_actions, GetPresetActions(newShader, nextName)))
                material.SetOverrideTag(TAG_PREFIX_PARKED_STATE + nextName, string.Empty);
        }

        /// <summary>
        /// Applies the incoming shader's rendering preset after a swap, so the render state matches the shader the
        /// material is on now. Does nothing when the value carried over from a shader that means the same thing by
        /// it, so swapping between shaders that share a preset (Toon to Pro, say) leaves the user's choice alone.
        /// Call this once the editor has collected the new shader's properties.
        /// </summary>
        public static void ApplyAfterSwap(ShaderEditor editor, Material[] materials)
        {
            if (editor == null || materials == null || materials.Length == 0 || materials[0] == null) return;
            if (ShaderOptimizer.IsMaterialLocked(materials[0])) return;

            ShaderProperty preset = FindPresetProperty(editor);
            if (preset == null) return;

            string identity = GetPresetIdentity(preset);
            string owner = materials[0].GetTag(TAG_OWNER, false, string.Empty);

            // No owner means the material came from a shader without a preset at all - there is nothing to correct,
            // and a matching owner means this shader reads the inherited value the same way the old one wrote it.
            // Nothing is written in either case, so merely opening a material never dirties it.
            if (string.IsNullOrEmpty(owner) || owner == identity) return;

            List<float> declared = GetDeclaredValues(preset);
            if (declared.Count == 0) return; // No presets declared, nothing sensible to apply

            string parkedTag = GetParkedValueTag(editor.Shader);
            string stateTag = TAG_PREFIX_PARKED_STATE + preset.MaterialProperty.name;

            // Back from a shader with another preset property: this shader's own properties are as they were left,
            // hand-made changes included, so only the parked queue, render type and fallback are put back.
            Material[] restored = materials.Where(m => m != null && RestoreParkedState(m, stateTag, identity)).ToArray();
            Material[] others = materials.Where(m => m != null && !restored.Contains(m)).ToArray();
            if (others.Length > 0) ApplyPreset(editor, preset, declared, parkedTag, others);

            foreach (Material m in materials)
            {
                if (m == null) continue;
                m.SetOverrideTag(parkedTag, string.Empty); // Consumed
                m.SetOverrideTag(stateTag, string.Empty);
            }
            StampOwner(materials, identity);
        }

        static void ApplyPreset(ShaderEditor editor, ShaderProperty preset, List<float> declared, string parkedTag, Material[] materials)
        {
            // Parked values are read off the first material: the editor writes one value to the whole selection, so a
            // multi-selection that parked different values comes back on the first material's preset.
            float current = materials[0].GetNumber(preset.MaterialProperty);
            float target;

            if (TryParse(materials[0].GetTag(parkedTag, false, string.Empty), out float parked) && IsDeclared(declared, parked))
            {
                target = parked; // Back on a shader we swapped away from earlier: pick the user's setup back up
            }
            else if (IsDeclared(declared, current))
            {
                target = current; // The value means something here, it just was never applied
            }
            else
            {
                target = declared[0]; // Foreign value, fall back to this shader's first preset
            }

            // Assigning through the property runs the shader's on_value_actions, which is the point of all this -
            // even when the value is unchanged, the actions are what put the material into the right render state.
            if (materials.Length == editor.Materials.Count(m => m != null))
            {
                preset.FloatValue = target;
                return;
            }

            MaterialProperty property = MaterialEditor.GetMaterialProperty(materials, preset.MaterialProperty.name);
            property.SetNumber(target);
            foreach (PropertyValueAction action in preset.Options.on_value_actions)
                action?.Execute(property, materials);
            MatchFallback(materials);
            MaterialEditor.ApplyMaterialPropertyDrawers(materials);
        }

        static bool RestoreParkedState(Material material, string stateTag, string identity)
        {
            string[] state = material.GetTag(stateTag, false, string.Empty).Split('|');
            if (state.Length != 4 || state[3] != identity ||
                !int.TryParse(state[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int queue)) return false;

            material.renderQueue = queue;
            material.SetOverrideTag("RenderType", state[1]);
            string fallback = material.GetTag("VRCFallback", false, string.Empty);
            string matched = VRCFallbackProperty.WithRenderModeOf(fallback, state[2]);
            if (matched != fallback) material.SetOverrideTag("VRCFallback", matched);
            return true;
        }

        static string GetPresetName(Shader shader)
        {
            if (shader == null) return null;
            return PresetPropertyNames.FirstOrDefault(name => shader.FindPropertyIndex(name) >= 0);
        }

        // The preset actions of a shader the editor has not collected.
        static PropertyValueAction[] GetPresetActions(Shader shader, string presetName)
        {
            string description = shader.GetPropertyDescription(shader.FindPropertyIndex(presetName));
            return PropertyOptions.Deserialize(ShaderEditor.SplitOptionsFromDisplayName(ref description)).on_value_actions;
        }

        static bool WritesSameProperties(PropertyValueAction[] a, PropertyValueAction[] b)
        {
            HashSet<string> written = GetWrittenProperties(a);
            return GetWrittenProperties(b).Any(written.Contains);
        }

        static HashSet<string> GetWrittenProperties(PropertyValueAction[] actions)
        {
            HashSet<string> names = new HashSet<string>();
            if (actions == null) return names;

            foreach (PropertyValueAction action in actions)
            {
                if (action?.actions == null) continue;
                foreach (DefineableAction a in action.actions)
                {
                    if (a == null || a.data == null) continue;
                    if (a.type != DefineableActionType.SET_PROPERTY && a.type != DefineableActionType.SET_PROPERTY_IF_DEFAULT) continue;
                    string key = a.data.Split('=')[0].Trim();
                    if (System.Array.IndexOf(s_actionKeysWithoutProperty, key) < 0) names.Add(key);
                }
            }
            return names;
        }

        /// <summary>
        /// Matches the VRChat fallback of the materials a rendering preset was just applied to.
        /// Call this once a property's on_value_actions have run; properties that are not a preset are ignored.
        /// </summary>
        public static void MatchFallbackAfterPreset(ShaderPart property, Material[] materials)
        {
            if (property?.MaterialProperty == null || property.Options?.on_value_actions == null) return;
            if (PresetPropertyNames.Contains(property.MaterialProperty.name)) MatchFallback(materials);
        }

        /// <summary>
        /// Makes each material's VRChat fallback match how the material renders: Cutout, Fade or Transparent for its
        /// render type and blending, DoubleSided when culling is off. The fallback's shader type is kept, and a
        /// fallback that is not a shader type with those two parts (Hidden, say) is left as it is.
        /// </summary>
        public static void MatchFallback(params Material[] materials)
        {
            if (materials == null) return;

            foreach (Material m in materials)
            {
                if (m == null) continue;

                string current = m.GetTag("VRCFallback", false, string.Empty);
                bool doubleSided = GetNumber(m, "_Cull", (float)CullMode.Back) == (float)CullMode.Off;
                string matched = VRCFallbackProperty.WithRenderMode(current, GetFallbackRenderType(m), doubleSided);
                if (matched != current) m.SetOverrideTag("VRCFallback", matched);
            }
        }

        // A blended material falls back to Fade when it blends by source alpha and to Transparent otherwise.
        static string GetFallbackRenderType(Material material)
        {
            string renderType = material.GetTag("RenderType", false, string.Empty);
            float source = GetNumber(material, "_SrcBlend", (float)BlendMode.One);
            bool blends = source != (float)BlendMode.One || GetNumber(material, "_DstBlend", (float)BlendMode.Zero) != (float)BlendMode.Zero;

            if (renderType == "Transparent" || (renderType == "TransparentCutout" && blends))
                return source == (float)BlendMode.SrcAlpha ? "Fade" : "Transparent";
            return renderType == "TransparentCutout" ? "Cutout" : string.Empty;
        }

        static float GetNumber(Material material, string name, float fallback)
        {
            Shader shader = material.shader;
            name = GetStateName(shader, name);
            int index = shader == null ? -1 : shader.FindPropertyIndex(name);
            if (index < 0) return fallback;
            return shader.GetPropertyType(index) == ShaderPropertyType.Int ? material.GetInteger(name) : material.GetFloat(name);
        }

        /// <summary>
        /// What a preset value means is defined by the property it lives on plus the set of values that property
        /// declares. Two shaders that agree on both read an inherited value the same way.
        /// </summary>
        static string GetPresetIdentity(ShaderProperty preset)
        {
            if (preset == null || preset.MaterialProperty == null) return string.Empty;

            IEnumerable<string> values = GetDeclaredValues(preset).OrderBy(v => v).Select(v => v.ToString("0.###", CultureInfo.InvariantCulture));
            return preset.MaterialProperty.name + ":" + string.Join(",", values.ToArray());
        }

        /// <summary>
        /// The values the preset property declares actions for, in declaration order.
        /// </summary>
        static List<float> GetDeclaredValues(ShaderProperty preset)
        {
            List<float> values = new List<float>();
            PropertyValueAction[] actions = preset?.Options?.on_value_actions;
            if (actions == null) return values;

            foreach (PropertyValueAction action in actions)
            {
                // on_value_actions is public and comes out of shader source, which can hold anything.
                // So if there is a malformed preset block, null-check it!
                if (action == null) continue;
                if (TryParse(action.value, out float value)) values.Add(value);
            }

            return values;
        }

        static void StampOwner(Material[] materials, string identity)
        {
            foreach (Material m in materials)
            {
                if (m == null) continue;
                m.SetOverrideTag(TAG_OWNER, identity);
            }
        }

        static bool IsDeclared(List<float> declared, float value)
        {
            return declared.Any(v => Mathf.Approximately(v, value));
        }

        static bool TryParse(string s, out float value)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        static string GetParkedValueTag(Shader shader)
        {
            if (shader == null) return TAG_PREFIX_PARKED_VALUE;
            shader = SectionLock.GetSourceShader(shader) ?? shader;

            char[] name = shader.name.ToCharArray();
            for (int i = 0; i < name.Length; i++)
            {
                if (!char.IsLetterOrDigit(name[i])) name[i] = '_';
            }

            return TAG_PREFIX_PARKED_VALUE + new string(name);
        }
    }
}
