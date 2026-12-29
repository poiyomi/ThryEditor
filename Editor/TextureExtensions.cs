using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    // Adds a control to the end of a texture property's row.
    public static class TextureExtensions
    {
        private static readonly Dictionary<string, Func<SectionExtensions.Context, VisualElement>> Extensions = new Dictionary<string, Func<SectionExtensions.Context, VisualElement>>();

        public static void Register(string property, Func<SectionExtensions.Context, VisualElement> create) { if (!string.IsNullOrEmpty(property) && create != null) Extensions[property] = create; }

        public static void Unregister(string property) { if (property != null) Extensions.Remove(property); }

        internal static VisualElement Create(string property, RetainedMaterialModel model, RetainedFields fields)
        {
            if (property == null || !Extensions.TryGetValue(property, out var create)) return null;
            try
            {
                var element = create(new SectionExtensions.Context(model, fields));
                element?.AddToClassList("thry-texture-extension");
                return element;
            }
            catch (Exception e) { Debug.LogException(e); return null; }
        }
    }
}
