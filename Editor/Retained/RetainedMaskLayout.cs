using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    // Composes existing property drawers. Callers supply the controls explicitly;
    // the layout does not infer shader semantics or own material values.
    internal static class RetainedMaskLayout
    {
        // ThryMaskLayout(uv, channel, panning, strength). Explicit property names survive module instance expansion and localization.
        internal static void Arrange(VisualElement details, DrawerAttribute bindings, VisualElement levels)
        {
            if (bindings == null || bindings.Args.Length != 4 || levels == null) return;
            VisualElement Find(int slot) => details.Children().FirstOrDefault(row => row.name == "property-" + bindings.Args[slot]);
            var uv = Find(0);
            var channel = Find(1);
            var strength = Find(3);
            if (uv != null)
            {
                var values = uv.Q(className: "thry-property-value");
                if (channel != null && values != null)
                {
                    values.style.flexDirection = FlexDirection.Row;
                    foreach (var child in values.Children())
                    { child.style.flexGrow = 1; child.style.flexBasis = 0; }
                    channel.RemoveFromHierarchy();
                    channel.style.flexGrow = 1; channel.style.flexBasis = 0;
                    channel.style.minWidth = 0; channel.style.marginLeft = 6;
                    var label = channel.Q(className: "thry-property-label");
                    if (label != null) { label.style.width = 58; label.style.minWidth = 58; }
                    values.Add(channel);
                    var buttons = channel.Q(className: "thry-channel-buttons");
                    if (buttons != null)
                    {
                        // Keep the UV picker usable and give every channel a full button.
                        // The label and its change indicator stay with the original field.
                        float minimum = 58 + buttons.childCount * 19;
                        values.RegisterCallback<GeometryChangedEvent>(e =>
                        {
                            if (e.newRect.width <= 0) return;
                            bool stacked = e.newRect.width < minimum + 68;
                            float width = Mathf.Max(minimum, (e.newRect.width - 6) * .5f);
                            channel.style.marginLeft = stacked ? 0 : 6;
                            channel.style.flexGrow = 0;
                            channel.style.flexBasis = stacked ? new StyleLength(StyleKeyword.Auto) : new StyleLength(width);
                            var target = stacked ? uv : values;
                            if (channel.parent != target) target.Add(channel);
                        });
                    }
                }
            }
            if (strength != null) { strength.RemoveFromHierarchy(); details.Add(strength); }

            // A reference drawn inline (such as Global Mask's blend selector)
            // should not also appear as a second standalone row.
            var nestedNames = new HashSet<string>();
            foreach (var row in details.Children())
                foreach (var nested in row.Query<VisualElement>(className: "thry-property").ToList())
                    if (nested != row && !string.IsNullOrEmpty(nested.name)) nestedNames.Add(nested.name);
            foreach (var row in details.Children().ToArray())
                if (!string.IsNullOrEmpty(row.name) && nestedNames.Contains(row.name)) row.RemoveFromHierarchy();
        }
    }
}
