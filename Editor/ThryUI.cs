using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    public static class ThryUI
    {
        public sealed class MenuItem
        {
            public string Text;
            public Action Action;
            public bool Checked;
            public bool Separator;

            public MenuItem() { }
            public MenuItem(string text, Action action, bool isChecked = false) { Text = text; Action = action; Checked = isChecked; }
            public static MenuItem Divider() => new MenuItem { Separator = true };
        }
        public static void Style(VisualElement root) => RetainedWindow.Style(root);
        public static void Dropdown(DropdownField field) => RetainedWindow.Dropdown(field);
        public static void DropdownIcons(DropdownField field, Func<int, UnityEngine.Texture2D> icons) => RetainedWindow.DropdownIcons(field, icons);
        public static VisualElement Row(string label, out VisualElement value) => RetainedFields.Row(label, out value);
        // The inspector's enum control: buttons for a few short choices, otherwise a dropdown. Show picks a choice without calling set.
        public static VisualElement Choice(string label, List<string> names, Action<int> set, out Action<int> show, IReadOnlyList<string> tooltips = null)
        {
            if (!RetainedFields.ButtonsFit(names))
            {
                var field = new DropdownField(label, names, 0);
                Dropdown(field);
                field.RegisterValueChangedCallback(e => set(Math.Max(names.IndexOf(e.newValue), 0)));
                show = i => field.SetValueWithoutNotify(names[i]);
                return field;
            }
            var row = new VisualElement();
            row.AddToClassList(BaseField<string>.ussClassName);
            if (!string.IsNullOrEmpty(label))
            {
                var caption = new Label(label);
                caption.AddToClassList(BaseField<string>.labelUssClassName);
                row.Add(caption);
            }
            var group = new VisualElement();
            group.AddToClassList("thry-enum-buttons");
            row.Add(group);
            void Pick(int picked) { for (int i = 0; i < names.Count; i++) group[i].EnableInClassList("thry-selected", i == picked); }
            for (int i = 0; i < names.Count; i++)
            {
                int index = i;
                group.Add(new Button(() => { Pick(index); set(index); }) { text = names[i], tooltip = tooltips?[i] });
            }
            Pick(0);
            show = Pick;
            return row;
        }
        // The inspector's range slider. Write is told which ends moved: 1 the start, 2 the end, 3 both. Refresh re-reads the values.
        public static VisualElement RangeSlider(Func<UnityEngine.Vector2> read, Func<UnityEngine.Vector2> limits, Action<UnityEngine.Vector2, int> write, Action begin, Action end, out Action refresh)
        {
            var slider = new RetainedRangeSlider(read, limits, write, ends => begin?.Invoke(), null, end);
            refresh = slider.Refresh;
            return slider;
        }
        public static void Prompt(string title, string value, System.Action<string> save) => RetainedTextPrompt.Open(title, value, save);
        public static ToolbarSearchField Search(string placeholder) => RetainedWindow.Search(placeholder);
        // Compact RGB control for tools that open the inspector's color wheel directly.
        public static BaseField<UnityEngine.Color> ColorSwatch(string title, UnityEngine.Color value, Action<UnityEngine.Color> write)
        {
            var field = new ThryColorField(title) { Format = Helpers.ThryColorFormat.Ldr(false), ShowEyeDropper = false };
            field.labelElement.style.display = DisplayStyle.None;
            field.SetValueWithoutNotify(value);
            field.RegisterValueChangedCallback(e => write(e.newValue));
            RetainedColorPicker.Attach(field, write, forceThry: true);
            return field;
        }
        public static void Menu(VisualElement anchor, IEnumerable<MenuItem> items)
        {
            var converted = Convert(items);
            if (converted.Count > 0) RetainedMenu.Open(anchor.worldBound, anchor, converted);
        }
        public static void ContextMenu(VisualElement element, Func<IEnumerable<MenuItem>> items)
        {
            RetainedMenu.RegisterContext(element, position =>
            {
                var converted = Convert(items?.Invoke());
                if (converted.Count > 0) RetainedMenu.OpenContext(position, element, converted);
            });
        }
        public static void Remember(Foldout foldout, string scope, string key, bool defaultValue = false) => RetainedUiState.Bind(foldout, scope, key, defaultValue);

        static List<RetainedMenu.Item> Convert(IEnumerable<MenuItem> items) => (items ?? Enumerable.Empty<MenuItem>()).Where(item => item != null).Select(item => new RetainedMenu.Item { Text = item.Text, Action = item.Action, Checked = item.Checked, Separator = item.Separator }).ToList();
    }
}
