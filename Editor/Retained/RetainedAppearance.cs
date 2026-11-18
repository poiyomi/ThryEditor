using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    // Use authored USS classes: no generated assets, private Unity APIs, or per-frame tree walks.
    internal static class RetainedAppearance
    {
        private sealed class Registration { }
        internal static event System.Action Changed;
        private static double nextSharedCheck;
        private static string lastSharedAppearance;

        static RetainedAppearance() { EditorApplication.update += CheckSharedAppearance; }

        private static void CheckSharedAppearance()
        {
            if (Attached.Count == 0 || EditorApplication.timeSinceStartup < nextSharedCheck) return;
            nextSharedCheck = EditorApplication.timeSinceStartup + 1;
            var appearance = InspectorAppearancePreferences.Shared.Get(Config.Instance);
            string signature = string.Join(":", Config.Instance.useSharedInspectorAppearance, appearance.inspectorDarkGray, appearance.inspectorMediumGray,
                appearance.inspectorLightGray, (int)appearance.inspectorTextSize,
                appearance.inspectorPropertyHeight, appearance.inspectorHeaderHeight, (int)appearance.defaultTexturePreview, appearance.inspectorTheme, appearance.inspectorHighContrast);
            if (signature == lastSharedAppearance) return;
            lastSharedAppearance = signature;
            Refresh();
        }
        private static readonly ConditionalWeakTable<VisualElement, Registration> Installed = new ConditionalWeakTable<VisualElement, Registration>();
        private static readonly HashSet<VisualElement> Attached = new HashSet<VisualElement>();

        internal static void Install(VisualElement root)
        {
            if (!Installed.TryGetValue(root, out _))
            {
                Installed.Add(root, new Registration());
                root.RegisterCallback<AttachToPanelEvent>(e => {
                    if (e.target != root) return;
                    Attached.Add(root); Apply(root);
                });
                root.RegisterCallback<DetachFromPanelEvent>(e => { if (e.target == root) Attached.Remove(root); });
            }
            if (root.panel != null) Attached.Add(root);
            Apply(root);
        }

        internal static void Refresh()
        {
            var appearance = InspectorAppearancePreferences.Shared.Get(Config.Instance);
            foreach (var root in Attached) Apply(root, appearance);
            Changed?.Invoke();
        }

        internal static void ToggleHighContrast()
        {
            var project = Config.Instance;
            bool enabled = !InspectorAppearancePreferences.Shared.Get(project).inspectorHighContrast;
            try
            {
                InspectorAppearancePreferences.Shared.SetValue(project, nameof(Config.inspectorHighContrast), enabled);
                if (!project.useSharedInspectorAppearance) project.Save();
            }
            catch (System.Exception e) when (e is System.IO.InvalidDataException || e is System.IO.IOException || e is System.UnauthorizedAccessException || e is System.ArgumentException)
            { Debug.LogError("[ThryEditor] Could not save inspector appearance. " + e.Message); }
            Refresh();
        }

        private static void Apply(VisualElement root, Config appearance = null)
        {
            root.EnableInClassList("thry-dark", !root.ClassListContains("thry-light"));
            var config = appearance ?? InspectorAppearancePreferences.Shared.Get(Config.Instance);
            for (int height = 18; height <= 22; height += 2)
                root.EnableInClassList("thry-property-height-" + height, config.inspectorPropertyHeight == height);
            for (int height = 18; height <= 24; height += 2)
                root.EnableInClassList("thry-header-height-" + height, config.inspectorHeaderHeight == height);
            SetShade(root, "thry-gray-dark-", config.inspectorDarkGray);
            SetShade(root, "thry-gray-medium-", config.inspectorMediumGray);
            SetShade(root, "thry-gray-light-", config.inspectorLightGray);
            for (int i = 1; i <= 3; i++) root.EnableInClassList("thry-text-size-" + i, (int)config.inspectorTextSize == i);
            root.EnableInClassList("thry-high-contrast", config.inspectorHighContrast);
        }

        private static void SetShade(VisualElement root, string prefix, int value)
        {
            value = Mathf.Clamp(value, -20, 20);
            for (int i = -20; i <= 20; i++)
            {
                if (i == 0) continue;
                root.EnableInClassList(prefix + (i < 0 ? "n" : "p") + Mathf.Abs(i), value == i);
            }
        }
    }
}
