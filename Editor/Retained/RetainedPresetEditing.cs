using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    internal sealed partial class RetainedFields
    {
        internal void DecoratePreset(VisualElement root, ShaderPart part, bool header = false)
        {
            if (!Model.Shader.IsPresetEditor || part == null) return;
            Label indicator = null;
            TrackVisible(root, () =>
            {
                if (indicator == null)
                {
                    var row = header || root.ClassListContains("thry-property-row") ? root
                        : root.Children().FirstOrDefault(e => e.ClassListContains("thry-property-row"));
                    if (row == null) return;
                    indicator = new Label("P")
                    {
                        name = "preset-indicator-" + (part.MaterialProperty?.name ?? part.CustomStringTagID ?? part.PropertyIdentifier),
                        tooltip = "Is part of preset"
                    };
                    indicator.AddToClassList("thry-preset-indicator");
                    // Section headers have their own marker (DecorateSectionPreset).
                    indicator.EnableInClassList("thry-preset-indicator-header", header);
                    row.Insert(0, indicator);
                }
                // Read the persisted flag so reloads and external tag edits agree
                // with the preset contents, without relying on cached IsPreset.
                // Property rows keep the marker gutter when unmarked, so toggling inclusion
                // does not move labels or controls; header-style markers collapse instead.
                var mode = Presets.GetPropertyMode(Model.Shader.Materials[0], part);
                bool animationOnly = mode == Presets.PropertyMode.AnimationOnly;
                indicator.text = animationOnly ? "PA" : "P";
                indicator.EnableInClassList("thry-preset-animation-only", animationOnly);
                indicator.tooltip = animationOnly
                    ? "Preset: animation only. Keeps each material's value." : "Is part of preset";
                bool included = mode != Presets.PropertyMode.Excluded;
                if (header) indicator.style.display = included ? DisplayStyle.Flex : DisplayStyle.None;
                else indicator.style.visibility = included ? Visibility.Visible : Visibility.Hidden;
            });
        }

        // Section headers have no marker gutter, so one marker after the title stands for the section and its header toggles. A toggle in the preset outlines its checkbox in the marker color, which says which of a header's toggles the marker means and tells a toggle alone from the whole section.
        internal void DecorateSectionPreset(VisualElement titleArea, ShaderGroup group, IList<KeyValuePair<VisualElement, ShaderProperty>> toggles)
        {
            if (!Model.Shader.IsPresetEditor || group == null) return;
            var indicator = new Label("P")
            {
                name = "preset-indicator-" + (group.MaterialProperty?.name ?? group.CustomStringTagID ?? group.PropertyIdentifier)
            };
            indicator.AddToClassList("thry-preset-indicator");
            indicator.AddToClassList("thry-preset-indicator-header");
            titleArea.Insert(titleArea.IndexOf(titleArea.Q(className: "thry-section-title")) + 1, indicator);
            var tooltip = new StringBuilder();
            TrackVisible(titleArea, () =>
            {
                // Read the persisted flags, as DecoratePreset does, so external tag edits show too.
                var preset = Model.Shader.Materials[0];
                bool values = Presets.IsPreset(preset, group);
                tooltip.Length = 0;
                if (values) tooltip.Append("Section is part of preset");
                for (int i = 0; i < toggles.Count; i++)
                {
                    var holder = toggles[i].Key;
                    var mode = Presets.GetPropertyMode(preset, toggles[i].Value);
                    bool included = mode != Presets.PropertyMode.Excluded;
                    bool animationOnly = mode == Presets.PropertyMode.AnimationOnly;
                    holder.EnableInClassList("thry-preset-included", included && !animationOnly);
                    holder.EnableInClassList("thry-preset-included-animation-only", animationOnly);
                    holder.tooltip = !included ? null : animationOnly ? "Preset: Animation only. Keeps each material's value." : "Is part of preset";
                    if (!included) continue;
                    values |= !animationOnly;
                    if (tooltip.Length > 0) tooltip.Append('\n');
                    // Header toggles are usually captioned just "Enable"; name them by position instead.
                    tooltip.Append(toggles.Count == 1 ? "Toggle" : "Toggle " + (i + 1));
                    tooltip.Append(animationOnly ? ": Animation only. Keeps each material's value." : " is part of preset");
                }
                bool shown = tooltip.Length > 0;
                indicator.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
                if (!shown) return;
                indicator.text = values ? "P" : "PA";
                indicator.EnableInClassList("thry-preset-animation-only", !values);
                indicator.tooltip = tooltip.ToString();
            });
        }
    }

    public partial class Presets
    {
        internal static VisualElement CreateEditorControls(RetainedMaterialModel model, RetainedFields fields)
        {
            var root = new VisualElement();
            var shader = model.Shader;
            if (shader.IsPresetEditor)
            {
                root.Add(new HelpBox(RetainedText.Get("preset_material_notify", "Editing a preset material. Use property actions to choose which settings it contains."), HelpBoxMessageType.Info));
                var sectioned = new Toggle(RetainedText.Get("preset_section_preset", "Section preset")) { value = IsMaterialSectionedPreset(shader.Materials[0]) };
                root.Add(sectioned);
                sectioned.RegisterValueChangedCallback(e => { model.Mutate("Preset type", m => SetMaterialSectionedPreset(m, e.newValue)); shader.Reload(); model.Notify(); });
                if (!sectioned.value)
                {
                    var name = new TextField(RetainedText.Get("preset_name", "Preset name")) { value = shader.Materials[0].GetTag(TAG_MATERIAL_PRESET_NAME, false, ""), isDelayed = true };
                    root.Add(name);
                    name.RegisterValueChangedCallback(e =>
                    {
                        InitializeDataStructures();
                        model.Mutate("Preset name", m =>
                        {
                            m.SetOverrideTag(TAG_MATERIAL_PRESET_NAME, e.newValue);
                            FullPresets.AddOrUpdate(e.newValue, AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(m)));
                        });
                        Save();
                    });
                }
            }
            var applied = new VisualElement(); applied.AddToClassList("thry-components"); root.Add(applied);
            var revert = new Button(() => { Revert(shader); model.Notify(); });
            var dismiss = new Button(() => { Dismiss(shader); model.Notify(); }) { text = RetainedText.Get("keep_changes", "Keep changes") };
            applied.Add(revert); applied.Add(dismiss);
            fields.Track(applied, () =>
            {
                AppliedPreset preset;
                bool pending = s_appliedPresets.TryGetValue(shader.Materials[0], out preset);
                applied.style.display = pending ? DisplayStyle.Flex : DisplayStyle.None;
                if (pending) revert.text = RetainedText.Get("preset_revert", "Revert ") + preset.name;
            });
            return root;
        }
    }
}
