using System;
using System.Collections.Generic;
using System.Linq;
using Thry.ThryEditor.Helpers;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    internal sealed partial class RetainedFields
    {
        private bool TryBlendPasses(VisualElement parent, IReadOnlyList<ShaderPart> parts, bool alpha,
            Action<VisualElement, ShaderPart> add)
        {
            string[] keys = { "BlendOp", "SrcBlend", "DstBlend" };
            if (parts.Count != (alpha ? 6 : 7) || (!alpha && (!(parts[6] is ShaderGroup) ||
                parts[6].MaterialProperty?.name != "m_start_alphaBlending"))) return false;
            for (int i = 0; i < 6; i++)
                if (!(parts[i] is ShaderProperty p) || !CanRenderProperty(p) ||
                    p.MaterialProperty.name != "_" + (i < 3 ? "" : "Add") + keys[i % 3] + (alpha ? "Alpha" : "")) return false;

            var table = new VisualElement { name = alpha ? "blend-alpha" : "blend-rgb" };
            table.AddToClassList("thry-blend-passes");
            parent.Add(table);
            string[] labels = { CompactText("operation", "Operation"), CompactText("source", "Source"),
                CompactText("destination", "Destination") };
            string[] passes = { CompactText("base_pass", "Base Pass"), CompactText("add_pass", "Add Pass") };
            var heading = TableRow(table, "thry-table-head");
            TableLabel(heading, alpha ? CompactText("alpha", "Alpha") : "RGB", "thry-blend-label");
            var tabs = TableRow(table, "thry-enum-buttons");
            var buttons = new Button[2];
            var columns = new VisualElement[6];
            bool narrow = false;
            int active = 0;
            void SelectPass(int pass)
            {
                active = pass;
                tabs.style.display = narrow ? DisplayStyle.Flex : DisplayStyle.None;
                heading.style.display = narrow ? DisplayStyle.None : DisplayStyle.Flex;
                for (int i = 0; i < 2; i++) buttons[i].EnableInClassList("thry-selected", i == pass);
                for (int i = 0; i < 6; i++)
                    columns[i].style.display = !narrow || i / 3 == pass ? DisplayStyle.Flex : DisplayStyle.None;
            }
            for (int i = 0; i < 2; i++)
            {
                int pass = i;
                TableLabel(heading, passes[i]);
                buttons[i] = new Button(() => SelectPass(pass)) { text = passes[i], name = "pass-" + pass };
                tabs.Add(buttons[i]);
            }
            for (int i = 0; i < 3; i++)
            {
                var row = TableRow(table);
                TableLabel(row, labels[i], "thry-blend-label");
                for (int j = 0; j < 2; j++)
                {
                    int pass = j, index = i + j * 3;
                    var col = columns[index] = new VisualElement { userData = (Action)(() => SelectPass(pass)) };
                    col.AddToClassList("thry-table-cell");
                    row.Add(col);
                    var field = Field((ShaderProperty)parts[index], true);
                    col.Add(field);
                    var dropdown = field.Q<DropdownField>();
                    if (dropdown == null || i == 0) continue;
                    // Preserve the enum values and the full names in the popup.
                    dropdown.formatSelectedValueCallback = v => v?.Replace("OneMinus", "1−").Replace("Alpha", "α");
                    TrackVisible(dropdown, () => dropdown.tooltip = dropdown.showMixedValue ? MixedDropdownText : dropdown.value);
                }
            }
            table.RegisterCallback<GeometryChangedEvent>(e =>
            {
                narrow = e.newRect.width < 205;
                SelectPass(active);
            });
            SelectPass(0);
            if (!alpha) add(parent, parts[6]);
            return true;
        }

        private void ForceChannels(VisualElement parent, ShaderProperty[] properties)
        {
            var grid = new VisualElement { name = "force-channels" };
            grid.AddToClassList("thry-face-table");
            parent.Add(grid);
            var header = TableRow(grid, "thry-table-head");
            TableLabel(header, "", "thry-pack-index");
            for (int c = 0; c < 4; c++) TableLabel(header, "RGBA"[c].ToString(), "thry-pack-" + c);
            string[] states = { CompactText("auto", "Auto"), CompactText("on", "On"),
                CompactText("off", "Off"), CompactText("both", "Both"), "—" };
            var cells = new Button[16];
            var editors = new VisualElement[16];
            int selected = 0;
            int State(int channel)
            {
                var on = properties[channel].MaterialProperty;
                var off = properties[channel + 16].MaterialProperty;
                if (on.hasMixedValue || off.hasMixedValue) return 4;
                return (on.GetNumber() >= .5f ? 1 : 0) | (off.GetNumber() >= .5f ? 2 : 0);
            }
            for (int i = 0; i < 16; ++i)
                if (State(i) != 0) { selected = i; break; }
            void SelectChannel(int index)
            {
                selected = index;
                for (int j = 0; j < 16; j++)
                {
                    cells[j].EnableInClassList("thry-selected", j == selected);
                    editors[j].style.display = j == selected ? DisplayStyle.Flex : DisplayStyle.None;
                }
            }
            var controls = new VisualElement();
            for (int pack = 0; pack < 4; pack++)
            {
                var row = TableRow(grid);
                TableLabel(row, (pack + 1).ToString(), "thry-pack-index");
                var options = new VisualElement();
                options.AddToClassList("thry-enum-buttons");
                row.Add(options);
                for (int c = 0; c < 4; c++)
                {
                    int channel = 4 * pack + c;
                    string id = (pack + 1).ToString() + "RGBA"[c];
                    var on = properties[channel];
                    var off = properties[channel + 16];
                    var cell = cells[channel] = new Button(() => SelectChannel(channel)) { name = "force-" + id };
                    options.Add(cell);
                    var editor = editors[channel] = new VisualElement { userData = (Action)(() => SelectChannel(channel)) };
                    controls.Add(editor);
                    var line = TableRow(editor);
                    TableLabel(line, id, "thry-force-name");
                    var reset = ChoiceButton(line, states[0], () => Set(0));
                    reset.name = "auto-" + id;
                    Button BoundChoice(ShaderProperty property, int flag)
                    {
                        Button b = null;
                        var input = BuildField(property, inline: true, customInput: holder =>
                            b = ChoiceButton(holder, states[flag], () => Set(flag)));
                        input.AddToClassList("thry-table-cell");
                        line.Add(input);
                        return b;
                    }
                    var yes = BoundChoice(on, 1);
                    var no = BoundChoice(off, 2);
                    var warning = new Label(CompactText("force_conflict", "Both set. Off wins."));
                    warning.AddToClassList("thry-force-conflict");
                    editor.Add(warning);
                    void Set(int next)
                    {
                        if (!Model.CanEdit(on) || !Model.CanEdit(off)) return;
                        // Clear the opposite flag first. A conflict is never repaired just by opening the UI.
                        void Write(ShaderProperty p, int value)
                        {
                            if (p.MaterialProperty.hasMixedValue || p.MaterialProperty.GetNumber() != value) Model.Number(p, value);
                        }
                        if (next != 1) Write(on, 0);
                        if (next != 2) Write(off, 0);
                        if (next != 0) Write(next == 1 ? on : off, 1);
                    }
                    int previous = -1;
                    TrackVisible(cell, () =>
                    {
                        int state = State(channel);
                        bool editable = Model.CanEdit(on) && Model.CanEdit(off);
                        reset.SetEnabled(editable);
                        yes.SetEnabled(editable);
                        no.SetEnabled(editable);
                        if (previous == state) return;
                        previous = state;
                        cell.text = states[state];
                        cell.tooltip = id + " · " + states[state];
                        cell.EnableInClassList("thry-force-set", state != 0);
                        cell.EnableInClassList("thry-force-conflict", state == 3);
                        reset.EnableInClassList("thry-selected", state == 0);
                        yes.EnableInClassList("thry-selected", state == 1 || state == 3);
                        no.EnableInClassList("thry-selected", state == 2 || state == 3);
                        warning.style.display = state == 3 ? DisplayStyle.Flex : DisplayStyle.None;
                    }, grid);
                }
            }
            grid.Add(controls);
            SelectChannel(selected);
        }

        private static Button ChoiceButton(VisualElement parent, string text, Action click)
        {
            var group = new VisualElement();
            group.AddToClassList("thry-enum-buttons");
            var button = new Button(click) { text = text, tooltip = text };
            group.Add(button);
            parent.Add(group);
            return button;
        }
    }
}
