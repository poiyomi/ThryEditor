using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    internal sealed partial class RetainedFields
    {
        internal static bool HasDecalPositioning(ShaderProperty property) => property?.MaterialProperty != null
            && property.MyShader.GetPropertyAttributes(property.ShaderPropertyIndex)
                .Any(a => new DrawerAttribute(a).Name == "ThryDecalPositioning");

        private void AddDecalPositioning(VisualElement root, ShaderProperty property, string[] args)
        {
            var tools = new VisualElement { name = "decal-positioning-" + property.MaterialProperty.name };
            tools.AddToClassList("thry-positioning-tools"); root.Add(tools);
            var buttons = new VisualElement(); buttons.AddToClassList("thry-positioning-actions"); tools.Add(buttons);
            var status = new Label(); status.AddToClassList("thry-positioning-status"); tools.Add(status);
            DecalSceneTool tool = null;
            Renderer activeRenderer = null;
            Material activeMaterial = null;
            int activeUv = -1;
            Action update = null;
            bool text = args.Length > 0 && Model.Shader.PropertyDictionary.TryGetValue(args[0], out var content)
                && content.MaterialProperty.GetPropertyType() != ShaderPropertyType.Texture;
            string noun = text ? "text" : "decal";
            Func<Renderer> findRenderer = () =>
            {
                var material = Model.Shader.Materials.FirstOrDefault();
                var selected = Selection.activeTransform != null ? Selection.activeTransform.GetComponent<Renderer>() : null;
                if (selected != null && selected.sharedMaterials.Contains(material)) return selected;
                return Model.Renderers.FirstOrDefault(r => r != null && r.sharedMaterials.Contains(material));
            };
            Func<string> unavailable = () =>
            {
                if (!RetainedMaterialModel.HasValidTargets(Model.Editor)) return "Select a material to use positioning tools.";
                if (Model.Shader.Materials.Length != 1) return "Select one material to position it in the Scene view.";
                if (args.Length != 6 || args.Skip(1).Any(a => !Model.Shader.PropertyDictionary.ContainsKey(a))) return "Positioning properties are unavailable for this shader.";
                if (args.Skip(2).Any(a => !Model.CanEdit(Model.Shader.PropertyDictionary[a]))) return "Unlock the positioning properties to use scene tools.";
                var renderer = findRenderer();
                var filter = renderer is MeshRenderer ? renderer.GetComponent<MeshFilter>() : null;
                var mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh : filter != null ? filter.sharedMesh : null;
                if (mesh == null) return "Select a mesh using this material to use scene tools.";
                int uv = (int)Model.Shader.PropertyDictionary[args[1]].MaterialProperty.GetNumber();
                if (uv < 0 || uv > 3) return "Scene tools require mesh UV0–UV3; procedural coordinates are not supported.";
                if (!mesh.HasVertexAttribute((VertexAttribute)((int)VertexAttribute.TexCoord0 + uv)) && !MeshToolsBridge.WritesUV(renderer, uv))
                    return "The selected mesh does not contain this UV channel.";
                return null;
            };
            Func<string> canvasUnavailable = () =>
            {
                if (!RetainedMaterialModel.HasValidTargets(Model.Editor)) return "Select a material to use positioning tools.";
                if (Model.Shader.Materials.Length != 1) return "Select one material to position its " + noun + " on the canvas.";
                if (args.Length != 6 || args.Skip(1).Any(a => !Model.Shader.PropertyDictionary.ContainsKey(a))) return "Positioning properties are unavailable for this shader.";
                if (args.Skip(2).Any(a => !Model.CanEdit(Model.Shader.PropertyDictionary[a]))) return "Unlock the positioning properties to use the canvas.";
                return null;
            };
            Func<bool> canvasOpen = () => Model.Shader.Materials.Length == 1 && DecalCanvasWindow.IsOpen(Model.Shader.Materials[0], args[2]);
            Action<bool> stop = cancel =>
            {
                var previous = tool; tool = null; tools.userData = null;
                if (previous != null) previous.Deactivate(cancel);
                SceneView.RepaintAll();
            };
            Action<bool> begin = raycast =>
            {
                if (unavailable() != null) return;
                var mode = raycast ? DecalSceneTool.Mode.Raycast : DecalSceneTool.Mode.Handles;
                if (tool != null && tool.GetMode() == mode) { stop(raycast); Model.Notify(); update(); return; }
                stop(tool != null && tool.GetMode() == DecalSceneTool.Mode.Raycast);
                DecalCanvasWindow.CloseFor(Model.Shader.Materials[0], args[2]);
                Model.Shader.ActivateRetained();
                var properties = Model.Shader.PropertyDictionary;
                activeRenderer = findRenderer(); activeMaterial = Model.Shader.Materials[0];
                activeUv = (int)properties[args[1]].MaterialProperty.GetNumber();
                try
                {
                    tool = DecalSceneTool.Create(activeRenderer, activeMaterial, activeUv,
                        properties[args[2]].MaterialProperty, properties[args[3]].MaterialProperty,
                        properties[args[4]].MaterialProperty, properties[args[5]].MaterialProperty);
                }
                catch (InvalidOperationException e)
                {
                    EditorWindow.focusedWindow?.ShowNotification(new GUIContent(e.Message));
                    update(); return;
                }
                tools.userData = tool;
                if (raycast) tool.StartRaycastMode(); else tool.StartHandleMode();
                SceneView.RepaintAll(); update();
            };
            Action toggleCanvas = () =>
            {
                if (canvasUnavailable() != null) return;
                var material = Model.Shader.Materials[0];
                if (canvasOpen()) { DecalCanvasWindow.CloseFor(material, args[2]); update(); return; }
                stop(tool != null && tool.GetMode() == DecalSceneTool.Mode.Raycast);
                Model.Notify();
                var group = property.Parent?.Parent ?? property.Parent;
                DecalCanvasWindow.Open(material, args, group?.UnmarkedLabel.Trim() ?? property.UnmarkedLabel, findRenderer(),
                    name => Model.Shader.PropertyDictionary.TryGetValue(name, out var p) ? p.MaterialProperty : null);
                update();
            };
            var raycastButton = PositioningButton("Raycast", PositioningIcon.Raycast, () => begin(true));
            raycastButton.name = "decal-raycast-" + property.MaterialProperty.name; buttons.Add(raycastButton);
            var handlesButton = PositioningButton("Scene Tools", PositioningIcon.Handles, () => begin(false));
            handlesButton.AddToClassList("thry-positioning-secondary");
            handlesButton.name = "decal-handles-" + property.MaterialProperty.name; buttons.Add(handlesButton);
            var canvasButton = PositioningButton("Canvas", PositioningIcon.Canvas, toggleCanvas);
            canvasButton.AddToClassList("thry-positioning-secondary");
            canvasButton.name = "decal-canvas-" + property.MaterialProperty.name; buttons.Add(canvasButton);
            update = () =>
            {
                string reason = unavailable();
                if (tool != null && (tool.GetMode() == DecalSceneTool.Mode.None || reason != null
                    || activeRenderer != findRenderer() || activeMaterial != Model.Shader.Materials.FirstOrDefault()
                    || activeUv != (int)Model.Shader.PropertyDictionary[args[1]].MaterialProperty.GetNumber())) stop(tool.GetMode() == DecalSceneTool.Mode.Raycast);
                var mode = tool == null ? DecalSceneTool.Mode.None : tool.GetMode();
                string canvasReason = canvasUnavailable();
                bool canvas = canvasReason == null && canvasOpen();
                raycastButton.Q<Label>().text = mode == DecalSceneTool.Mode.Raycast ? "Cancel Raycast" : "Raycast";
                handlesButton.Q<Label>().text = mode == DecalSceneTool.Mode.Handles ? "Finish Scene Tools" : "Scene Tools";
                canvasButton.Q<Label>().text = canvas ? "Close Canvas" : "Canvas";
                raycastButton.EnableInClassList("thry-positioning-active", mode == DecalSceneTool.Mode.Raycast);
                handlesButton.EnableInClassList("thry-positioning-active", mode == DecalSceneTool.Mode.Handles);
                canvasButton.EnableInClassList("thry-positioning-active", canvas);
                raycastButton.SetEnabled(reason == null); handlesButton.SetEnabled(reason == null); canvasButton.SetEnabled(canvasReason == null);
                raycastButton.tooltip = reason ?? "Place the " + noun + " on the mesh in the Scene view. Click to apply; Escape cancels.";
                handlesButton.tooltip = reason ?? "Move, rotate, or scale the " + noun + " with scene handles. Use W, E, R, or T; Escape cancels.";
                canvasButton.tooltip = canvasReason ?? "Move, scale, and rotate the " + noun + " on a flat UV canvas.";
                status.text = mode == DecalSceneTool.Mode.Raycast ? "Click the mesh to place · Esc to cancel"
                    : mode == DecalSceneTool.Mode.Handles ? "W Move · E Rotate · R Scale · T Edges · Esc to cancel"
                    : canvas ? (text ? "Drag the text in the Text Canvas window." : "Drag the decal in the Decal Canvas window.")
                    : reason ?? "Place on the mesh or adjust the values below.";
                if (tool != null)
                {
                    var p = Model.Shader.PropertyDictionary;
                    tool.SetMaterialProperties(p[args[2]].MaterialProperty, p[args[3]].MaterialProperty, p[args[4]].MaterialProperty, p[args[5]].MaterialProperty);
                }
            };
            // An active scene tool still needs to see renderer and material changes.
            Track(tools, () => { if (tool != null) update(); });
            TrackVisible(tools, () => { if (tool == null) update(); });
            Action canvasChanged = () => update();
            tools.RegisterCallback<AttachToPanelEvent>(e => { if (e.target == tools) { DecalCanvasWindow.StateChanged -= canvasChanged; DecalCanvasWindow.StateChanged += canvasChanged; } });
            tools.RegisterCallback<DetachFromPanelEvent>(e => { if (e.target == tools) DecalCanvasWindow.StateChanged -= canvasChanged; });
            if (tools.panel != null) DecalCanvasWindow.StateChanged += canvasChanged;
            root.RegisterCallback<DetachFromPanelEvent>(e => { if (e.target == root) stop(tool != null && tool.GetMode() == DecalSceneTool.Mode.Raycast); });
            root.RegisterCallback<KeyDownEvent>(e => { if (e.keyCode == KeyCode.Escape && tool != null) { stop(true); Model.Notify(); update(); e.StopPropagation(); } });
        }

        internal void AddDecalBake(VisualElement root, ShaderGroup group)
        {
            if (!(group is ShaderHeader) || !(DecalBakeBridge.Available || DecalBakeBridge.TextAvailable)) return;
            var property = group.Children.OfType<ShaderGroup>()
                .SelectMany(section => section.Children.OfType<ShaderProperty>()).FirstOrDefault(HasDecalPositioning);
            if (property == null) return;
            var args = property.MyShader.GetPropertyAttributes(property.ShaderPropertyIndex)
                .Select(attribute => new DrawerAttribute(attribute)).First(attribute => attribute.Name == "ThryDecalPositioning").Args;
            if (DecalBakeBridge.Available && args.Length == 6 && args[0].StartsWith("_DecalTexture", StringComparison.Ordinal))
            {
                var bake = new Button(() =>
                {
                    if (!RetainedMaterialModel.HasValidTargets(Model.Editor) || Model.Shader.Materials.Length != 1 || !Model.CanEdit(property)) return;
                    var tool = root.Q<VisualElement>("decal-positioning-" + property.MaterialProperty.name)?.userData as DecalSceneTool;
                    if (tool != null) tool.Deactivate(tool.GetMode() == DecalSceneTool.Mode.Raycast);
                    var material = Model.Shader.Materials[0];
                    EditorApplication.delayCall += () => { if (material != null) DecalBakeBridge.Bake(material, args[0]); };
                }) { text = "Bake to Main Texture", name = "decal-bake-" + args[0],
                    tooltip = "Bake this decal into a new main texture and disable the decal. Uses the main image’s source resolution, which may reduce decal sharpness. Use Undo to restore it." };
                bake.AddToClassList("thry-action-button"); root.Add(bake);
                TrackVisible(bake, () => bake.SetEnabled(RetainedMaterialModel.HasValidTargets(Model.Editor)
                    && Model.Shader.Materials.Length == 1 && Model.CanEdit(property)));
            }
            else if (DecalBakeBridge.TextAvailable && args.Length == 6 && args[0] == "_TextCustomChars0")
            {
                var bake = new Button(() =>
                {
                    if (!RetainedMaterialModel.HasValidTargets(Model.Editor) || Model.Shader.Materials.Length != 1 || !Model.CanEdit(property)) return;
                    var tool = root.Q<VisualElement>("decal-positioning-" + property.MaterialProperty.name)?.userData as DecalSceneTool;
                    if (tool != null) tool.Deactivate(tool.GetMode() == DecalSceneTool.Mode.Raycast);
                    var material = Model.Shader.Materials[0];
                    EditorApplication.delayCall += () => { if (material != null) { DecalBakeBridge.BakeText(material); Model.Notify(); } };
                }) { text = "Bake to Main Texture", name = "text-bake",
                    tooltip = "Bake this text into a copy of the main texture, saved beside it, and turn Custom Text off. Uses the main image’s source resolution, so small text can come out softer. Animation, panning and emission are not baked. Use Undo to restore it." };
                bake.AddToClassList("thry-action-button"); root.Add(bake);
                TrackVisible(bake, () => bake.SetEnabled(RetainedMaterialModel.HasValidTargets(Model.Editor)
                    && Model.Shader.Materials.Length == 1 && Model.CanEdit(property) && DecalBakeBridge.CanBakeText(Model.Shader.Materials[0])));
            }
        }

        private void AddDecalBakeAll(VisualElement root, ShaderProperty property)
        {
            if (!DecalBakeBridge.BakeAllAvailable) return;
            var bake = new Button(() =>
            {
                if (!RetainedMaterialModel.HasValidTargets(Model.Editor) || Model.Shader.Materials.Length != 1 || !Model.CanEdit(property)) return;
                var material = Model.Shader.Materials[0];
                EditorApplication.delayCall += () => { if (material != null) { DecalBakeBridge.BakeAll(material); Model.Notify(); } };
            }) { text = "Bake Active Decals", name = "decal-bake-all",
                tooltip = "Bake the active decals into one new main texture and disable them. Decals with settings a bake can’t keep, such as emission or animation, stay active. Use Undo to restore them." };
            bake.AddToClassList("thry-action-button"); root.Add(bake);
            TrackVisible(bake, () => bake.SetEnabled(RetainedMaterialModel.HasValidTargets(Model.Editor) && Model.Shader.Materials.Length == 1
                && Model.CanEdit(property) && DecalBakeBridge.HasEnabledDecals(Model.Shader.Materials[0])));
        }

        private enum PositioningIcon { Raycast, Handles, Canvas }

        private static Button PositioningButton(string text, PositioningIcon kind, Action action)
        {
            var button = new Button(action); button.AddToClassList("thry-positioning-button"); button.AddToClassList("thry-action-button");
            var icon = new VisualElement { pickingMode = PickingMode.Ignore }; icon.AddToClassList("thry-positioning-icon"); button.Add(icon);
            icon.generateVisualContent += context =>
            {
                var p = context.painter2D; p.strokeColor = icon.resolvedStyle.color; p.lineWidth = 1.5f;
                p.BeginPath();
                if (kind == PositioningIcon.Canvas)
                {
                    p.MoveTo(new Vector2(3, 3)); p.LineTo(new Vector2(13, 3)); p.LineTo(new Vector2(13, 13)); p.LineTo(new Vector2(3, 13)); p.ClosePath(); p.Stroke();
                    p.fillColor = icon.resolvedStyle.color;
                    foreach (var corner in new[] { new Vector2(3, 3), new Vector2(13, 3), new Vector2(13, 13), new Vector2(3, 13) })
                    { p.BeginPath(); p.MoveTo(corner + new Vector2(-2, -2)); p.LineTo(corner + new Vector2(2, -2)); p.LineTo(corner + new Vector2(2, 2)); p.LineTo(corner + new Vector2(-2, 2)); p.ClosePath(); p.Fill(); }
                    return;
                }
                if (kind == PositioningIcon.Raycast) { p.Arc(new Vector2(8, 8), 4, 0, 360); p.Stroke(); p.BeginPath(); }
                p.MoveTo(new Vector2(8, 1)); p.LineTo(new Vector2(8, 15));
                p.MoveTo(new Vector2(1, 8)); p.LineTo(new Vector2(15, 8));
                if (kind == PositioningIcon.Handles)
                {
                    p.MoveTo(new Vector2(5, 4)); p.LineTo(new Vector2(8, 1)); p.LineTo(new Vector2(11, 4));
                    p.MoveTo(new Vector2(12, 5)); p.LineTo(new Vector2(15, 8)); p.LineTo(new Vector2(12, 11));
                    p.MoveTo(new Vector2(4, 5)); p.LineTo(new Vector2(1, 8)); p.LineTo(new Vector2(4, 11));
                    p.MoveTo(new Vector2(5, 12)); p.LineTo(new Vector2(8, 15)); p.LineTo(new Vector2(11, 12));
                }
                p.Stroke();
            };
            button.Add(new Label(text) { pickingMode = PickingMode.Ignore }); return button;
        }
    }
}
