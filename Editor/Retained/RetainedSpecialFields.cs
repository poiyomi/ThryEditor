using System;
using System.Linq;
using Thry.ThryEditor.Helpers;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    internal sealed partial class RetainedFields
    {
        static readonly (string Key, Vector4 Value)[] Curve4Presets = {
            ("Linear", new Vector4(0, 1f / 3, 2f / 3, 1)), ("Ease in", new Vector4(0, 0, 1f / 3, 1)),
            ("Ease out", new Vector4(0, 2f / 3, 1, 1)), ("Smooth", new Vector4(0, 0, 1, 1)),
            ("Reverse", new Vector4(1, 2f / 3, 1f / 3, 0)), ("Smooth reverse", new Vector4(1, 1, 0, 0)),
        };
        private static int ReadBitValue(Material material, ShaderProperty property)
        {
            if (property.MaterialProperty.GetPropertyType() == UnityEngine.Rendering.ShaderPropertyType.Int) return material.GetInteger(property.MaterialProperty.name);
            return (int)material.GetFloat(property.MaterialProperty.name);
        }
        private void TrackVectorPreview(VisualElement control, ShaderProperty property)
        {
            Vector4? previous = null;
            TrackVisible(control, () =>
            {
                control.SetEnabled(Model.CanEdit(property));
                var value = property.MaterialProperty.vectorValue;
                if (previous.HasValue && previous.Value.Equals(value)) return;
                previous = value;
                control.MarkDirtyRepaint();
            });
        }

        private void AddVectorSlider(VisualElement parent, ShaderProperty property, int component, float min, float max)
        {
            var slider = new Slider(min, max) { showInputField = true, name = "component-slider-" + component };
            parent.Add(slider);
            DefaultTick(slider, property, min, max, component: component);
            TrackVisible(slider, () => SynchronizeValue(slider, property.MaterialProperty.vectorValue[component],
                Model.Shader.Materials.Where(m => m.HasProperty(property.MaterialProperty.name))
                    .Select(m => m.GetVector(property.MaterialProperty.name)[component]).Distinct().Skip(1).Any()));
            slider.RegisterValueChangedCallback(e => Model.VectorComponent(property, component, e.newValue));
        }

        // The enclosing header already names this vector. Give its four
        // components the same label column as other properties at this depth.
        private VisualElement SectionSliders(ShaderProperty property, string[] args, bool bands)
        {
            var captions = bands ? new[] { CompactText("bass", args[0]), CompactText("low_mid", args[3]),
                CompactText("high_mid", args[6]), CompactText("treble", args[9]) } :
                new[] { CompactText("direction", "Direction (°)"), CompactText("amplitude", "Amplitude"),
                CompactText("wavelength", "Wavelength"), CompactText("speed_factor", "Speed ×") };
            return BuildField(property, captionOverride: captions[0], customInput: first =>
            {
                var root = first.parent.parent;
                if (bands) root.AddToClassList("thry-band-sliders");
                var labels = new Label[captions.Length];
                for (int i = 0; i < captions.Length; i++)
                {
                    var input = first;
                    if (i != 0) root.Add(Row(captions[i], out input));
                    labels[i] = input.parent.Q<Label>(className: "thry-property-label");
                    if (i != 0) labels[i].tooltip = args[3 * i];
                    AddVectorSlider(input, property, i, DrawerAttribute.Number(args[3 * i + 1]), DrawerAttribute.Number(args[3 * i + 2]));
                }
                root.RegisterCallback<GeometryChangedEvent>(_ =>
                {
                    float widest = 0;
                    foreach (var label in labels)
                        widest = Mathf.Max(widest, Measure(label, label.text) + label.resolvedStyle.paddingRight);
                    // Keep room for the numeric input and a draggable track on narrow inspectors.
                    bool compact = root.contentRect.width < widest + 104;
                    root.EnableInClassList("thry-wave-compact", compact);
                    float width = Mathf.Clamp(widest + 1, 0, Mathf.Max(0, root.contentRect.width - (compact ? 68 : 104)));
                    foreach (var label in labels) label.style.minWidth = width;
                });
            });
        }

        partial void SpecialFields(VisualElement parent, ShaderProperty property, DrawerAttribute[] attributes, ref bool handled)
        {
            if(property is InstancingProperty || property is DSGIProperty)
            {
                bool instancing=property is InstancingProperty;var field=new Toggle();MixedDash(field);parent.Add(field);
                Func<Material,bool> read=m=>instancing?m.enableInstancing:m.doubleSidedGI;
                TrackVisible(field,()=>SynchronizeValue(field,read(Model.Shader.Materials[0]),Model.Shader.Materials.Select(read).Distinct().Skip(1).Any()));
                field.RegisterValueChangedCallback(e=>Model.Mutate(property.Content.text,m=>{if(instancing)m.enableInstancing=e.newValue;else m.doubleSidedGI=e.newValue;}));handled=true;return;
            }
            if(property is GIProperty)
            {
                var field=new DropdownField(GIProperty.lightmapEmissiveStrings.Select(c=>c.text).ToList(),0);_view.UseInspectorMenu(field);parent.Add(field);
                TrackVisible(field,()=>{int value=(int)(Model.Shader.Materials[0].globalIlluminationFlags&MaterialGlobalIlluminationFlags.AnyEmissive);int index=Array.IndexOf(GIProperty.lightmapEmissiveValues,value);SynchronizeValue(field,index<0?"—":field.choices[index],Model.Shader.Materials.Select(m=>m.globalIlluminationFlags&MaterialGlobalIlluminationFlags.AnyEmissive).Distinct().Skip(1).Any());});
                field.RegisterValueChangedCallback(e=>{if(field.index>=0)Model.Mutate("Global Illumination",m=>{m.globalIlluminationFlags=(MaterialGlobalIlluminationFlags)GIProperty.lightmapEmissiveValues[field.index];GIProperty.FixupEmissiveFlag(m);});});handled=true;return;
            }
            foreach (var attribute in attributes)
            {
                switch(attribute.Name)
                {
                    case "Vector3Slider":
                        var vectorSliderLabels = property.Content.text.Split('|');
                        var vectorSliderLabel = parent.parent.Q<Label>(className: "thry-property-label");
                        TrackVisible(vectorSliderLabel, () => vectorSliderLabel.text = RetainedMaterialBody.SectionCaption(property).Split('|')[0]);
                        Vector(parent, property, new[] { "X", "Y", "Z" });
                        VisualElement lengthInput;
                        parent.parent.parent.Add(Row(vectorSliderLabels.Length > 1 ? vectorSliderLabels[1] : "Length", out lengthInput));
                        float lengthMin = attribute.Args.Length > 0 ? DrawerAttribute.Number(attribute.Args[0]) : 0;
                        float lengthMax = attribute.Args.Length > 1 ? DrawerAttribute.Number(attribute.Args[1]) : 1;
                        bool unboundedLength = attribute.Args.Length > 2 && DrawerAttribute.Number(attribute.Args[2]) == 1;
                        var lengthSlider = new Slider(lengthMin, lengthMax) { name = "value-" + property.MaterialProperty.name + "-length" };
                        DefaultTick(lengthSlider, property, lengthMin, lengthMax, component: 3);
                        lengthInput.style.flexDirection = FlexDirection.Row; lengthInput.style.alignItems = Align.Center;
                        lengthSlider.style.flexGrow = 1; lengthSlider.style.flexShrink = 1; lengthSlider.style.minWidth = 0;
                        var lengthNumber = new FloatField { name = "component-3" };
                        lengthNumber.AddToClassList("thry-vector-length-number");
                        lengthInput.Add(lengthSlider); lengthInput.Add(lengthNumber);
                        TrackVisible(lengthSlider, () =>
                        {
                            float length = property.MaterialProperty.vectorValue.w;
                            bool mixed = Model.Shader.Materials.Where(m => m.HasProperty(property.MaterialProperty.name)).Select(m => m.GetVector(property.MaterialProperty.name).w).Distinct().Skip(1).Any();
                            SynchronizeValue(lengthSlider, length, mixed); SynchronizeValue(lengthNumber, length, mixed);
                        });
                        lengthSlider.RegisterValueChangedCallback(e => Model.VectorComponent(property, 3, Mathf.Clamp(e.newValue, lengthMin, lengthMax)));
                        lengthNumber.RegisterValueChangedCallback(e => Model.VectorComponent(property, 3, unboundedLength ? e.newValue : Mathf.Clamp(e.newValue, lengthMin, lengthMax)));
                        handled = true; return;
                    case "Vector31":
                        var labels31 = property.Content.text.Split('|');
                        var label31 = parent.parent.Q<Label>(className: "thry-property-label");
                        if (label31 != null) label31.text = labels31[0];
                        Vector(parent, property, new[] { "X", "Y", "Z" });
                        VisualElement scalar31;
                        parent.parent.parent.Add(Row(labels31.Length > 1 ? labels31[1] : "W", out scalar31));
                        Vector(scalar31, property, new[] { "" }, 3);
                        handled = true; return;
                    case "MultiSlider":
                        MinMax(parent,property,0,0,1,true); handled=true; return;
                    case "VectorToSliders":
                        var args = attribute.Args; bool hasMode = args.Length % 3 == 1;
                        bool pairs = hasMode && DrawerAttribute.Number(args[0]) == 1; int offset = hasMode ? 1 : 0;
                        parent.parent.style.alignItems = Align.FlexStart;
                        parent.parent.Q<Label>(className: "thry-property-label").style.marginTop = 3;
                        for(int n=offset;n+2<args.Length;n+=3)
                        {
                            int component = (n-offset)/3;
                            var group = new VisualElement();
                            if (!pairs) group.AddToClassList("thry-special-slider-row");
                            if (!pairs && args[n].Length == 1 && "XYZW".Contains(args[n]))
                                group.AddToClassList("thry-special-axis-slider");
                            var componentLabel = new Label(args[n]) { tooltip = args[n] }; componentLabel.AddToClassList("thry-special-component-label");
                            group.Add(componentLabel); parent.Add(group);
                            if(pairs) MinMax(group,property,component*2,DrawerAttribute.Number(args[n+1]),DrawerAttribute.Number(args[n+2]));
                            else AddVectorSlider(group, property, component, DrawerAttribute.Number(args[n+1]), DrawerAttribute.Number(args[n+2]));
                        }
                        handled=true; return;
                    case "ButtonVector": case "Vector4Toggles":
                        var buttons = new VisualElement(); buttons.AddToClassList("thry-components"); parent.Add(buttons);
                        buttons.AddToClassList("thry-multi-value-controls");
                        bool buttonVector = attribute.Name == "ButtonVector";
                        int buttonCount = buttonVector ? Mathf.Clamp(attribute.Args.Length, 1, 4) : 4;
                        Func<float, bool> isOn = value => buttonVector ? value > .5f : value == 1;
                        for(int i=0;i<buttonCount;i++)
                        {
                            int index=i; string label=attribute.Args.Length>i?attribute.Args[i]:new[]{"X","Y","Z","W"}[i];
                            bool unavailable = buttonVector && label.Equals("NA", StringComparison.OrdinalIgnoreCase);
                            var button = new Button(() =>
                            {
                                if (unavailable || !Model.CanEdit(property)) return;
                                bool mixed = property.MaterialProperty.targets.OfType<Material>().Select(m => isOn(m.GetVector(property.MaterialProperty.name)[index])).Distinct().Skip(1).Any();
                                float value = mixed || !isOn(property.MaterialProperty.vectorValue[index]) ? 1 : 0;
                                Model.Edit(property, p =>
                                {
                                    var v = p.vectorValue; v[index] = value;
                                    // Authored NA channels are unavailable inputs, not hidden toggles.
                                    for (int n = 0; buttonVector && n < attribute.Args.Length && n < buttonCount; n++)
                                        if (attribute.Args[n].Equals("NA", StringComparison.OrdinalIgnoreCase)) v[n] = 0;
                                    p.vectorValue = v;
                                }, true);
                            }) { text=label, name="vector-button-"+index }; button.style.flexGrow=1;
                            TrackVisible(button, () =>
                            {
                                bool mixed = !unavailable && property.MaterialProperty.targets.OfType<Material>().Select(m => isOn(m.GetVector(property.MaterialProperty.name)[index])).Distinct().Skip(1).Any();
                                button.SetEnabled(!unavailable && Model.CanEdit(property));
                                button.EnableInClassList("thry-selected", !unavailable && !mixed && isOn(property.MaterialProperty.vectorValue[index]));
                                button.EnableInClassList("thry-tile-mixed", mixed);
                                button.tooltip = unavailable ? "This channel is unavailable." : mixed ? label+": mixed values. Click to enable for all selected materials." : label;
                            }); buttons.Add(button);
                        }
                        handled=true; return;
                    case "ThryMultiFloatHeader": case "ThryMultiFloatHeaderDrawer":
                        var headers = new VisualElement(); headers.AddToClassList("thry-components"); parent.Add(headers);
                        headers.AddToClassList("thry-multi-value-header");
                        foreach(var label in attribute.Args) { var heading=new Label(label) {tooltip=label}; headers.Add(heading); }
                        handled=true; return;
                    case "ThryMultiFloatButtons": case "ThryMultiFloats":
                        var multi = new VisualElement(); multi.AddToClassList("thry-components"); parent.Add(multi);
                        multi.AddToClassList("thry-multi-value-controls");
                        bool tiles=attribute.Name=="ThryMultiFloatButtons";
                        string[] ids = new[]{property.MaterialProperty.name}.Concat(attribute.Args.Skip(tiles?4:1)).ToArray();
                        property.AdditionalDefaultCheckProperties=ids;
                        for(int i=0;i<ids.Length;i++)
                        {
                            ShaderProperty target; if(!Model.Shader.PropertyDictionary.TryGetValue(ids[i],out target)) continue;
                            // The authored label is a UV coordinate; the grid reads it as row and column.
                            if(tiles) { string defaultLabel = Drawers.TileLabelUtility.FormatTileLabel(attribute.Args[i]);
                                var button=new Button(()=>{if(!Model.CanEdit(target)) return; Model.Number(target,target.MaterialProperty.hasMixedValue||target.MaterialProperty.GetNumber()<=.5f?1:0); if (!Drawers.TileLabelUtility.IsUdimProperty(target.MaterialProperty.name)) foreach(var id in ids) { ShaderProperty linked; if(Model.Shader.PropertyDictionary.TryGetValue(id,out linked)) linked.SetAnimated(target.IsAnimated,target.IsRenaming); }}) {text=defaultLabel,name="tile-"+target.MaterialProperty.name}; button.style.flexGrow=1;
                                TrackVisible(button,()=>{button.SetEnabled(Model.CanEdit(target));button.EnableInClassList("thry-selected",target.MaterialProperty.GetNumber()>.5f&&!target.MaterialProperty.hasMixedValue); button.EnableInClassList("thry-tile-mixed",target.MaterialProperty.hasMixedValue); button.text = Drawers.TileLabelUtility.GetTileLabel(Model.Owners(target).FirstOrDefault(), target.MaterialProperty.name) ?? defaultLabel;});
                                if (Drawers.TileLabelUtility.IsUdimProperty(target.MaterialProperty.name))
                                {
                                    button.tooltip = Drawers.TileLabelUtility.ROW_TOOLTIP;
                                    BindProperty(button, target, menu =>
                                    {
                                        if (!Model.CanEdit(target)) return;
                                        var captured = Model.Owners(target).Select(m => (Material: m, Shader: SectionLock.GetSourceShader(m.shader))).ToArray();
                                        Func<UnityEngine.Object[]> owners = () => {
                                            if (button.panel == null || !RetainedMaterialModel.HasValidTargets(Model.Editor)) return Array.Empty<UnityEngine.Object>();
                                            Model.Refresh();
                                            return button.panel == null || !Model.CanEdit(target) ? Array.Empty<UnityEngine.Object>() : Model.Owners(target)
                                                .Where(m => captured.Any(entry => entry.Material == m && entry.Shader == SectionLock.GetSourceShader(m.shader))).Cast<UnityEngine.Object>().ToArray();
                                        };
                                        menu.AddSeparator("");
                                        menu.AddItem(new GUIContent("Rename tile"), false, () => {
                                            var current = owners(); if (current.Length == 0) return;
                                            var window = Resources.FindObjectsOfTypeAll<EditorWindow>().FirstOrDefault(w => w.rootVisualElement.panel == button.panel);
                                            Drawers.TileLabelUtility.TileLabelRenamePopup.Show(current, Drawers.TileLabelUtility.CanonicalPropertyName(target.MaterialProperty.name), defaultLabel,
                                                (window == null ? Vector2.zero : window.position.position) + button.worldBound.position, owners);
                                        });
                                        menu.AddItem(new GUIContent("Reset label"), false, () => Drawers.TileLabelUtility.ApplyTagToTargets(owners(), Drawers.TileLabelUtility.CanonicalPropertyName(target.MaterialProperty.name), ""));
                                    });
                                }
                                multi.Add(button); }
                            else if(attribute.Args[0]=="1"||attribute.Args[0].Equals("true",StringComparison.OrdinalIgnoreCase))
                            { var toggle=new Toggle(); MixedDash(toggle); Bind(toggle,target,p=>p.GetNumber()==1,(p,v)=>p.SetNumber(v?1:0));TrackVisible(toggle,()=>toggle.SetEnabled(Model.CanEdit(target)));multi.Add(toggle); }
                            else { var number=new FloatField(); Bind(number,target,p=>p.GetNumber(),(p,v)=>p.SetNumber(v)); multi.Add(number); }
                        }
                        handled=true; return;
                    case "ByteSlider": case "ByteBitField":
                        parent.parent.style.alignItems = Align.FlexStart;
                        parent.parent.Q<Label>(className:"thry-property-label").style.marginTop = 3;
                        if(attribute.Name=="ByteSlider") { var range=property.MaterialProperty.rangeLimits;var slider=new SliderInt((int)range.x,(int)range.y) {showInputField=true}; DefaultTick(slider, property, slider.lowValue, slider.highValue); Bind(slider,property,p=>(int)p.GetNumber(),(p,v)=>p.SetNumber(v)); parent.Add(slider); }
                        var bits=new Foldout {text="Bits",value=false,name="byte-bits-"+property.MaterialProperty.name};bits.AddToClassList("thry-bit-options");parent.Add(bits);
                        RetainedUiState.Bind(bits, SectionLock.GetSourceShader(property.MyShader).name, bits.name);
                        var bitrow=new VisualElement();bitrow.AddToClassList("thry-bit-row");bits.Add(bitrow);
                        for(int bit=7;bit>=0;bit--) { int mask=1<<bit; var toggle=new Toggle(bit.ToString()) {name="byte-bit-"+bit,tooltip="Bit "+bit+" · value "+mask};toggle.AddToClassList("thry-bit-cell"); MixedDash(toggle);
                            TrackVisible(toggle,()=>SynchronizeValue(toggle,(Mathf.Clamp((int)property.MaterialProperty.GetNumber(),0,255)&mask)!=0,property.MaterialProperty.targets.OfType<Material>().Select(m=>(Mathf.Clamp(ReadBitValue(m,property),0,255)&mask)!=0).Distinct().Skip(1).Any()));
                            toggle.RegisterValueChangedCallback(e=>Model.Edit(property,p=>{int value=Mathf.Clamp((int)p.GetNumber(),0,255);p.SetNumber(e.newValue?value|mask:value&~mask);},true)); bitrow.Add(toggle); }
                        handled=true; return;
                    case "Curve4":
                        var curveGesture = new RetainedPropertyGesture(Model, property);
                        var curve=new RetainedCurve4(()=>property.MaterialProperty.vectorValue,(value,mask)=>Model.Edit(property,p=>
                        {
                            var owned = p.vectorValue;
                            for (int axis = 0; axis < 4; axis++) if ((mask & (1 << axis)) != 0) owned[axis] = value[axis];
                            p.vectorValue = owned;
                        },true),mask=>curveGesture.Begin(mask),curveGesture.Cancel,curveGesture.End);
                        parent.Add(curve); TrackVectorPreview(curve, property);
                        BindProperty(curve, property, menu => {
                            menu.AddSeparator("");
                            foreach (var preset in Curve4Presets)
                            {
                                var value = preset.Value;
                                if (Model.CanEdit(property)) menu.AddItem(new GUIContent("Presets/" + preset.Key), false, () => Model.Edit(property, p => p.vectorValue = value));
                                else menu.AddDisabledItem(new GUIContent("Presets/" + preset.Key));
                            }
                        });
                        handled=true; return;
                    case "Ramp4":
                        var rampGesture = new RetainedPropertyGesture(Model, property);
                        var ramp=new RetainedRamp(()=>property.MaterialProperty.vectorValue,(handle,value,mask)=>Model.Edit(property,p=>
                        {
                            var owned = p.vectorValue;
                            if ((mask & (1 << handle)) != 0) owned[handle] = value[handle];
                            // Editing one endpoint must leave the other owner's endpoint
                            // intact, including when it has a different time ordering bound.
                            if ((mask & (1 << (handle+2))) != 0)
                            {
                                float maxTime = attribute.Args.Any(a=>a.Equals(handle==0?"unclampedZ":"unclampedW",StringComparison.OrdinalIgnoreCase))
                                    ? Mathf.Max(1,value[handle+2],owned.z,owned.w) : 1;
                                owned[handle+2] = handle == 0 ? Mathf.Clamp(value.z,0,Mathf.Clamp(owned.w,0,maxTime))
                                    : Mathf.Clamp(value.w,Mathf.Clamp(owned.z,0,maxTime),maxTime);
                            }
                            p.vectorValue = owned;
                        },true),attribute.Args,handle=>rampGesture.Begin((1<<handle)|(1<<(handle+2))),rampGesture.Cancel,rampGesture.End);
                        parent.Add(ramp); TrackVectorPreview(ramp, property);
                        ComponentInputs(parent,property,new[]{"V0","V1","T0","T1"},0,(index,value)=>
                        {
                            if(index>=2) value=attribute.Args.Any(a=>a.Equals(index==2?"unclampedZ":"unclampedW",StringComparison.OrdinalIgnoreCase))?Mathf.Max(0,value):Mathf.Clamp01(value);
                            Model.VectorComponent(property,index,value);
                        }); handled=true; return;
                    case "ThryMask":
                        var type=ResolveEnumType(attribute.Args[0]);
                        var names=Enum.GetNames(type); int allBits=names.Length>=32?-1:(1<<names.Length)-1;
                        var choices=new[]{"Nothing","Everything"}.Concat(names).ToArray(); var maskButton=new Button(); parent.Add(maskButton);
                        maskButton.AddToClassList("thry-mask-picker");
                        TrackVisible(maskButton,()=>{int value=(int)property.MaterialProperty.GetNumber();string selected=string.Join(", ",names.Where((s,i)=>(value&(1<<i))!=0));maskButton.text=property.MaterialProperty.hasMixedValue?MixedDropdownText:value==allBits?"Everything":string.IsNullOrEmpty(selected)?"Nothing":selected;maskButton.tooltip=maskButton.text;});
                        maskButton.clicked+=()=>_view.ShowMenu(maskButton.worldBound,choices.Select(n=>new GUIContent(n)).ToArray(),Enumerable.Range(0,choices.Length).Where(i=>i==0?property.MaterialProperty.GetNumber()==0:i==1?(int)property.MaterialProperty.GetNumber()==allBits:((int)property.MaterialProperty.GetNumber()&(1<<(i-2)))!=0).ToArray(),i=>
                        {
                            if(i<2) { Model.Number(property,i==0?0:allBits); return; }
                            int bit=1<<(i-2);
                            bool enable=property.MaterialProperty.targets.OfType<Material>().Any(m=>(ReadBitValue(m,property)&bit)==0);
                            Model.Edit(property,p=>p.SetNumber(enable?(int)p.GetNumber()|bit:(int)p.GetNumber()&~bit),true);
                        },maskButton);
                        handled=true; return;
                    case "ThryBitGrid":
                        BitGrid(parent, property, attribute);
                        handled=true; return;
                    case "ThryTextInput":
                        TextInput(parent, property, attribute);
                        handled=true; return;
                    case "PoiPrefabSpawner":
                        Func<GameObject> findPrefab = () => attribute.Args.Length == 0 ? null : AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(attribute.Args[0]));
                        // An action describes itself on the button; a second caption
                        // repeats the same text and needlessly reserves a label column.
                        var actionCaption = parent.parent.Q<Label>(className: "thry-property-label");
                        if (actionCaption != null) actionCaption.style.display = DisplayStyle.None;
                        parent.parent.AddToClassList("thry-action-row");
                        string spawnLabel = string.IsNullOrEmpty(property.Content.text) ? "Spawn Prefab" : property.Content.text;
                        var spawn=new Button(() => {
                            if (!Model.CanEdit(property)) return;
                            Model.Shader.ActivateRetained();
                            var prefab = findPrefab(); if (prefab == null) return;
                            var spawner = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Poi.Tools.Decorators.PoiPrefabSpawnerDrawer")).FirstOrDefault(t => t != null)
                                ?.GetMethod("Spawn", new[] { typeof(GameObject), typeof(Material[]), typeof(Renderer[]) });
                            if (spawner != null) { spawner.Invoke(null, new object[] { prefab, PresentationTargets(property), Model.Renderers }); return; }
                            var instance=PrefabUtility.InstantiatePrefab(prefab); if (instance == null) return;
                            Undo.RegisterCreatedObjectUndo(instance,"Spawn "+prefab.name); Selection.activeObject=instance; EditorGUIUtility.PingObject(instance);
                        }) {name="action-"+property.MaterialProperty.name,text=spawnLabel};
                        spawn.style.marginLeft = 0; spawn.style.marginRight = 0;
                        bool prefabFound = findPrefab() != null;
                        spawn.tooltip = prefabFound ? spawnLabel : "Prefab not found.";
                        TrackVisible(spawn, () => spawn.SetEnabled(prefabFound && Model.CanEdit(property)));
                        parent.Add(spawn); handled=true; return;
                    case "PoiFitBounds":
                        var fitCaption = parent.parent.Q<Label>(className: "thry-property-label");
                        if (fitCaption != null) fitCaption.style.display = DisplayStyle.None;
                        parent.parent.AddToClassList("thry-action-row");
                        string fitLabel = string.IsNullOrEmpty(property.Content.text) ? "Fit Bounds" : property.Content.text;
                        Button fit = null;
                        fit = new Button(() => {
                            var fitter = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Poi.Tools.Decorators.PoiFitBoundsDrawer")).FirstOrDefault(t => t != null)
                                ?.GetMethod("Fit", new[] { typeof(Material[]), typeof(Renderer[]) });
                            if (fitter == null) return;
                            fit.text = fitter.Invoke(null, new object[] { PresentationTargets(property), Model.Renderers }) as string ?? fitLabel;
                            fit.schedule.Execute(() => fit.text = fitLabel).StartingIn(4000);
                        }) {name="action-"+property.MaterialProperty.name,text=fitLabel,tooltip=property.Content.tooltip};
                        fit.style.marginLeft = 0; fit.style.marginRight = 0;
                        parent.Add(fit); handled=true; return;
                    case "PoiClockPreview":
                        ClockPreview(parent, property);
                        handled=true; return;
                }
            }
        }
        // Arguments: the font texture, the remaining letter vectors, the vector of line widths, the font origin,
        // the live advance, then the Live Text toggle.
        private void TextInput(VisualElement parent, ShaderProperty property, DrawerAttribute attribute)
        {
            int count = attribute.Args.Length;
            string name = property.MaterialProperty.name, fontName = attribute.Args[0];
            string lines = attribute.Args[count - 4], inset = attribute.Args[count - 3], advance = attribute.Args[count - 2], live = attribute.Args[count - 1];
            string[] vectors = new[] { name }.Concat(attribute.Args.Skip(1).Take(count - 5)).ToArray();
            property.AdditionalDefaultCheckProperties = attribute.Args.Skip(1).Take(count - 2).ToArray();
            Func<Material, Vector4[]> stored = m => vectors.Select(v => m.HasProperty(v) ? m.GetVector(v) : Vector4.zero).ToArray();
            Func<Material, Vector4> storedWidths = m => m.HasProperty(lines) ? m.GetVector(lines) : new Vector4(0, -1, -1, -1);
            Func<Material, int> storedLive = m => m.HasProperty(advance) ? Mathf.RoundToInt(m.GetFloat(advance)) : 0;
            Func<Material, bool> wantsLive = m => m.HasProperty(live) && m.GetFloat(live) >= .5f;
            Func<Material, Texture> font = m =>
            {
                var texture = m.HasProperty(fontName) ? m.GetTexture(fontName) : null;
                if (texture != null) return texture;
                var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(SectionLock.GetSourceShader(m.shader))) as ShaderImporter;
                return importer != null ? importer.GetDefaultTexture(fontName) : null;
            };
            Func<Material, string> read = m => ThryTextFont.Get(font(m)).Unpack(stored(m), storedWidths(m), storedLive(m));
            Func<Material, string, (Vector4[] Packed, Vector4 Widths, float Origin, int Live)> layout = (m, text) =>
            {
                var packed = new Vector4[vectors.Length];
                Vector4 widths;
                var glyphs = ThryTextFont.Get(font(m));
                int liveAdvance = wantsLive(m) ? glyphs.LiveAdvance() : 0;
                glyphs.Pack(text, packed, out widths, liveAdvance);
                return (packed, widths, glyphs.Origin, liveAdvance);
            };
            // A null text lays each material's own text out again. Cells are numbered by the font, so after a font
            // change the text is the one read with the font it was typed in.
            var retyped = new System.Collections.Generic.Dictionary<Material, string>();
            Action<string> write = text => Model.Edit(property, p =>
            {
                var owner = p.targets.OfType<Material>().FirstOrDefault();
                if (owner == null) return;
                string kept;
                var laid = layout(owner, text ?? (retyped.TryGetValue(owner, out kept) ? kept : read(owner)));
                retyped.Remove(owner);
                p.vectorValue = laid.Packed[0];
                for (int i = 1; i < vectors.Length; i++) if (owner.HasProperty(vectors[i])) owner.SetVector(vectors[i], laid.Packed[i]);
                if (owner.HasProperty(lines)) owner.SetVector(lines, laid.Widths);
                if (owner.HasProperty(inset)) owner.SetFloat(inset, laid.Origin);
                if (owner.HasProperty(advance)) owner.SetFloat(advance, laid.Live);
            }, true);

            parent.parent.AddToClassList("thry-text-input-row");
            var field = new TextField { multiline = true, name = "value-" + name };
            field.AddToClassList("thry-input"); field.AddToClassList("thry-text-input");
            BindProperty(field, property);
            parent.Add(field);
            // A multiline field scrolls its text instead of growing, so its height follows the number of lines.
            Action fit = () =>
            {
                var input = field.Q(className: "unity-base-text-field__input");
                var text = field.Q<TextElement>();
                if (input == null || text == null || field.panel == null) return;
                int count = (field.value ?? "").Count(c => c == '\n') + 1;
                float height = text.MeasureTextSize(string.Join("\n", Enumerable.Repeat("A", count)), 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).y
                    + input.resolvedStyle.paddingTop + input.resolvedStyle.paddingBottom + input.resolvedStyle.borderTopWidth + input.resolvedStyle.borderBottomWidth;
                if (float.IsNaN(height) || Mathf.Abs(input.style.height.value.value - height) < .5f) return;
                input.style.height = height;
            };
            field.RegisterCallback<GeometryChangedEvent>(e => fit());
            // The letter positions belong to one font and one mode, so a change to either needs them laid out again.
            var seen = new System.Collections.Generic.Dictionary<Material, (Texture, bool, int)>();
            string[] locked = vectors.Skip(1).Append(lines).ToArray();
            TrackVisible(field, () =>
            {
                var owners = Model.Owners(property).ToArray();
                string value = owners.Length > 0 ? read(owners[0]) : "";
                SynchronizeValue(field, value, owners.Skip(1).Any(m => read(m) != value));
                fit();
                bool editable = Model.CanEdit(property), stale = false;
                field.SetEnabled(editable);
                foreach (var owner in owners)
                {
                    var current = (font(owner), wantsLive(owner), storedLive(owner));
                    (Texture, bool, int) last;
                    if (seen.TryGetValue(owner, out last) && !last.Equals(current))
                    {
                        string typed = (last.Item1 != null ? ThryTextFont.Get(last.Item1) : ThryTextFont.Get(current.Item1)).Unpack(stored(owner), storedWidths(owner), storedLive(owner));
                        retyped[owner] = typed;
                        var laid = layout(owner, typed);
                        stale |= laid.Widths != storedWidths(owner) || !laid.Packed.SequenceEqual(stored(owner)) || laid.Live != storedLive(owner) || (owner.HasProperty(inset) && owner.GetFloat(inset) != laid.Origin);
                    }
                    seen[owner] = current;
                    // The letters lock as one, so the hidden vectors follow the field's Animated mark.
                    string mark = ShaderOptimizer.GetAnimatedTag(owner, name);
                    if (editable)
                        foreach (string linked in locked)
                            if (owner.HasProperty(linked) && ShaderOptimizer.GetAnimatedTag(owner, linked) != mark)
                            {
                                owner.SetOverrideTag(linked + ShaderOptimizer.AnimatedTagSuffix, mark);
                                EditorUtility.SetDirty(owner);
                            }
                }
                if (stale && editable) field.schedule.Execute(() => write(null));
            });
            field.RegisterValueChangedCallback(e => { fit(); write(e.newValue); });
            // Typing is one undo step per visit to the field.
            int undoGroup = -1;
            field.RegisterCallback<FocusInEvent>(e => { Undo.IncrementCurrentGroup(); undoGroup = Undo.GetCurrentGroup(); });
            field.RegisterCallback<FocusOutEvent>(e => { if (undoGroup >= 0) Undo.CollapseUndoOperations(undoGroup); undoGroup = -1; });
        }

        static readonly string[] BitOperators = { "|", "&", "~", "^" };
        static readonly GUIContent[] BitOperatorNames = { new GUIContent("|  Or"), new GUIContent("&  And"), new GUIContent("~  Not"), new GUIContent("^  Xor") };

        static int BitUnion(Vector4 v) => (int)v.x | (int)v.y | (int)v.z | (int)v.w;

        static int BitOperator(Vector4 v, int mask)
        {
            for (int c = 0; c < 4; c++) if (((int)v[c] & mask) != 0) return c;
            return -1;
        }

        // On a Vector property each component holds the bits that use one operator: x |, y &, z ~, w ^.
        private void ClockPreview(VisualElement parent, ShaderProperty property)
        {
            Type clock = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Poi.Tools.Decorators.PoiClockPreviewDrawer")).FirstOrDefault(t => t != null);
            if (clock == null) { parent.parent.style.display = DisplayStyle.None; return; }
            var custom = clock.GetProperty("Custom");
            var time = clock.GetProperty("Time");
            var set = clock.GetMethod("Set", new[] { typeof(DateTime) });
            var live = clock.GetMethod("Live", Type.EmptyTypes);
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            Func<DateTime> shown = () => (DateTime)time.GetValue(null);

            var line = new VisualElement { name = "clock-preview" };
            line.AddToClassList("thry-components"); line.AddToClassList("thry-multi-value-controls"); line.AddToClassList("thry-clock-preview");
            parent.Add(line);
            var now = new Button { text = "Now", name = "clock-preview-now", tooltip = "Follow this computer's clock." };
            var date = new TextField { isDelayed = true, name = "clock-preview-date", tooltip = "Year-month-day." };
            var day = new Label { name = "clock-preview-day" };
            var clockTime = new TextField { isDelayed = true, name = "clock-preview-time", tooltip = "Hour:minute on a 24 hour clock." };
            var hours = new Slider(0, 24) { name = "clock-preview-hours" };
            line.Add(now); line.Add(date); line.Add(day); line.Add(clockTime); line.Add(hours);
            foreach (var fixedWidth in new VisualElement[] { now, date, day, clockTime }) { fixedWidth.style.flexGrow = 0; fixedWidth.style.flexShrink = 0; fixedWidth.style.flexBasis = StyleKeyword.Auto; }
            date.style.width = 84; clockTime.style.width = 48;
            hours.style.flexGrow = 1; hours.style.flexShrink = 1; hours.style.minWidth = 40;

            Action refresh = () =>
            {
                DateTime value = shown();
                now.EnableInClassList("thry-selected", !(bool)custom.GetValue(null));
                if (date.focusController?.focusedElement != date) date.SetValueWithoutNotify(value.ToString("yyyy-MM-dd", culture));
                day.text = value.ToString("ddd", culture);
                if (clockTime.focusController?.focusedElement != clockTime) clockTime.SetValueWithoutNotify(value.ToString("HH:mm", culture));
                hours.SetValueWithoutNotify((float)value.TimeOfDay.TotalHours);
            };
            now.clicked += () => { live.Invoke(null, null); refresh(); };
            date.RegisterValueChangedCallback(e =>
            {
                if (DateTime.TryParseExact(e.newValue.Trim(), new[] { "yyyy-M-d", "M-d" }, culture, System.Globalization.DateTimeStyles.None, out DateTime parsed))
                    set.Invoke(null, new object[] { parsed.Date + shown().TimeOfDay });
                refresh();
            });
            clockTime.RegisterValueChangedCallback(e =>
            {
                if (DateTime.TryParseExact(e.newValue.Trim(), new[] { "H:mm", "H" }, culture, System.Globalization.DateTimeStyles.None, out DateTime parsed))
                    set.Invoke(null, new object[] { shown().Date + parsed.TimeOfDay });
                refresh();
            });
            hours.RegisterValueChangedCallback(e =>
            {
                set.Invoke(null, new object[] { shown().Date.AddMinutes(Mathf.Min(Mathf.Round(Mathf.Clamp(e.newValue, 0, 24) * 60), 1439)) });
                refresh();
            });
            TrackVisible(line, refresh);
        }

        private void BitGrid(VisualElement parent, ShaderProperty property, DrawerAttribute attribute)
        {
            int bits = attribute.Args.Length > 0 ? Mathf.Clamp((int)DrawerAttribute.Number(attribute.Args[0]), 1, 24) : 16;
            int columns = attribute.Args.Length > 1 ? Mathf.Max(1, (int)DrawerAttribute.Number(attribute.Args[1])) : 4;
            // Names after the two counts label the bits, and such a grid sits beside its caption like any other value.
            bool named = attribute.Args.Length >= bits + 2;
            parent.parent.AddToClassList(named ? "thry-bit-names-row" : "thry-bit-grid-row");
            string name = property.MaterialProperty.name;
            bool operators = property.MaterialProperty.GetPropertyType() == UnityEngine.Rendering.ShaderPropertyType.Vector;
            var stock = named ? attribute.Args.Skip(2).Take(bits).Select(a => a.Trim()).ToArray()
                : Enumerable.Range(1, bits).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var labels = new EnumLabels.Source(name, stock);
            Func<Material, int> read = m => operators ? BitUnion(m.GetVector(name)) : ReadBitValue(m, property);
            Action<Func<Vector4, Vector4>> write = change =>
            {
                if (!Model.CanEdit(property)) return;
                Model.Edit(property, p =>
                {
                    if (operators) p.vectorValue = change(p.vectorValue);
                    else p.SetNumber(change(new Vector4(p.GetNumber(), 0, 0, 0)).x);
                }, true);
                labels.Picked();
            };
            var grid = new VisualElement(); grid.AddToClassList("thry-bit-grid"); parent.Add(grid);
            var picks = new Button[bits];
            var ops = new Button[bits];
            VisualElement line = null;
            for (int bit = 0; bit < bits; bit++)
            {
                if (bit % columns == 0)
                {
                    line = new VisualElement(); line.AddToClassList("thry-components"); line.AddToClassList("thry-multi-value-controls");
                    if (bit > 0) line.AddToClassList("thry-bit-grid-gap");
                    grid.Add(line);
                }
                int mask = 1 << bit;
                var pick = new Button(() =>
                {
                    bool enable = property.MaterialProperty.targets.OfType<Material>().Any(m => (read(m) & mask) == 0);
                    write(v =>
                    {
                        if (enable) { if (BitOperator(v, mask) < 0) v.x = (int)v.x | mask; }
                        else for (int c = 0; c < 4; c++) v[c] = (int)v[c] & ~mask;
                        return v;
                    });
                }) { name = "bit-" + name + "-" + bit };
                pick.AddToClassList("thry-bit-pick");
                picks[bit] = pick; line.Add(pick);
                if (bit % columns == 0) pick.AddToClassList("thry-bit-grid-start");
                Button end = pick;
                if (operators)
                {
                    Button op = null;
                    op = new Button(() =>
                    {
                        if (!Model.CanEdit(property)) return;
                        var current = property.MaterialProperty.targets.OfType<Material>().Select(m => BitOperator(m.GetVector(name), mask)).Distinct().ToList();
                        _view.ShowMenu(op.worldBound, BitOperatorNames, current.Count == 1 && current[0] >= 0 ? new[] { current[0] } : new int[0], chosen =>
                            write(v => { for (int c = 0; c < 4; c++) v[c] = (int)v[c] & ~mask; v[chosen] = (int)v[chosen] | mask; return v; }), op);
                    }) { name = "bit-" + name + "-" + bit + "-operator" };
                    op.AddToClassList("thry-bit-op");
                    ops[bit] = op; line.Add(op);
                    end = op;
                }
                if (bit % columns == columns - 1 || bit == bits - 1) end.AddToClassList("thry-bit-grid-end");
            }
            TrackVisible(grid, () =>
            {
                labels.Update(property.MaterialProperty.targets, Model.Renderers);
                var materials = property.MaterialProperty.targets.OfType<Material>().Where(m => m != null && m.HasProperty(name)).ToArray();
                bool editable = Model.CanEdit(property);
                for (int bit = 0; bit < bits; bit++)
                {
                    int mask = 1 << bit;
                    var values = materials.Select(m => (read(m) & mask) != 0).Distinct().ToList();
                    bool on = values.Count == 1 && values[0], mixed = values.Count > 1;
                    picks[bit].text = labels.Labels[bit];
                    if (!named) picks[bit].tooltip = labels.Labels[bit] == stock[bit] ? "Tag " + stock[bit] : "Tag " + stock[bit] + " · " + labels.Labels[bit];
                    picks[bit].SetEnabled(editable);
                    picks[bit].EnableInClassList("thry-selected", on);
                    picks[bit].EnableInClassList("thry-tile-mixed", mixed);
                    if (!operators) continue;
                    var used = materials.Select(m => BitOperator(m.GetVector(name), mask)).Distinct().ToList();
                    ops[bit].text = used.Count > 1 ? "–" : used[0] >= 0 ? BitOperators[used[0]] : "▾";
                    ops[bit].SetEnabled(editable);
                    ops[bit].EnableInClassList("thry-selected", on);
                    ops[bit].EnableInClassList("thry-tile-mixed", mixed);
                }
            });
            BindProperty(grid, property);
        }

        private void MinMax(VisualElement parent,ShaderProperty property,int component,float min,float max,bool storedLimits=false)
        {
            Func<Vector4,Vector2> limits=v=>storedLimits?new Vector2(Mathf.Min(v.z,v.w),Mathf.Max(v.z,v.w)):new Vector2(min,max);
            var gesture=new RetainedPropertyGesture(Model,property);
            var slider=new RetainedRangeSlider(()=>{var v=property.MaterialProperty.vectorValue;return new Vector2(v[component],v[component+1]);},()=>limits(property.MaterialProperty.vectorValue),
                (value,mask)=>Model.Edit(property,p=>
                {
                    var v=p.vectorValue;var bounds=limits(v);
                    if((mask&1)!=0)v[component]=Mathf.Clamp(value.x,bounds.x,(mask&2)!=0?bounds.y:Mathf.Clamp(v[component+1],bounds.x,bounds.y));
                    if((mask&2)!=0)v[component+1]=Mathf.Clamp(value.y,Mathf.Clamp(v[component],bounds.x,bounds.y),bounds.y);
                    p.vectorValue=v;
                },true),mask=>gesture.Begin(mask<<component),gesture.Cancel,gesture.End);
            parent.Add(slider);
            TrackVisible(slider,()=>{slider.SetEnabled(Model.CanEdit(property));
                slider.Mixed=property.MaterialProperty.targets.OfType<Material>().Select(m=>{var value=m.GetVector(property.MaterialProperty.name);return new Vector2(value[component],value[component+1]);}).Distinct().Skip(1).Any();
                slider.Refresh();});
            ComponentInputs(parent,property,new[]{"Min","Max"},component,(index,value)=>Model.Edit(property,p=>
            {
                var v=p.vectorValue;float low=storedLimits?Mathf.Min(v.z,v.w):min, high=storedLimits?Mathf.Max(v.z,v.w):max;
                v[index]=index==component?Mathf.Clamp(value,low,Mathf.Clamp(v[index+1],low,high)):Mathf.Clamp(value,Mathf.Clamp(v[index-1],low,high),high);p.vectorValue=v;
            },true));
        }
        private void ComponentInputs(VisualElement parent,ShaderProperty property,string[] labels,int start,Action<int,float> write)
        {
            var entries = new VisualElement(); entries.AddToClassList("thry-components"); parent.Add(entries);
            for(int i=0;i<labels.Length;i++)
            {
                int index=start+i; var field=new FloatField(labels[i]) { name="component-"+index }; field.AddToClassList("thry-component");
                field.style.flexGrow=1; field.style.flexBasis=0; field.style.minWidth=0;
                TrackVisible(field,()=>SynchronizeValue(field,property.MaterialProperty.vectorValue[index],property.MaterialProperty.targets.OfType<Material>().Select(m=>m.GetVector(property.MaterialProperty.name)[index]).Distinct().Skip(1).Any()));
                var gesture = new RetainedPropertyGesture(Model, property);
                gesture.Attach(field, () => 1 << index);
                field.RegisterValueChangedCallback(e=> { if (!gesture.Cancelling) write(index,e.newValue); });
                entries.Add(field);
            }
        }
    }

    internal sealed class RetainedRangeSlider : VisualElement
    {
        const float GrabRadius = 6;
        const string SelectedClass = "thry-range-slider__anchor--selected";
        static readonly CustomStyleProperty<Color> FillStart = new CustomStyleProperty<Color>("--range-fill-start");
        static readonly CustomStyleProperty<Color> FillEnd = new CustomStyleProperty<Color>("--range-fill-end");
        private readonly Func<Vector2> _read, _limits;
        private readonly Action<Vector2,int> _write;
        private readonly Action<int> _begin;
        private readonly Action _cancel, _end;
        private readonly VisualElement _lane, _fill;
        private readonly VisualElement[] _anchors = new VisualElement[2];
        // Parts: 0 start anchor, 1 end anchor, 2 the span, 3 stacked anchors that the first move separates.
        private int _part = -1, _focusedAnchor, _pointerId = -1;
        private float _grabOffset;
        private Vector2 _original, _dragLimits;
        Color _fillStart = new Color(.36f, .61f, .82f), _fillEnd = new Color(.66f, .85f, .97f);
        internal bool Mixed { get; set; }

        internal RetainedRangeSlider(Func<Vector2> read,Func<Vector2> limits,Action<Vector2,int> write,Action<int> begin,Action cancel,Action end)
        {
            _read=read;_limits=limits;_write=write;_begin=begin;_cancel=cancel;_end=end;
            AddToClassList("thry-range-slider"); AddToClassList("unity-slider"); AddToClassList("unity-base-slider--horizontal"); focusable=true;
            var rail = new VisualElement { pickingMode = PickingMode.Ignore }; rail.AddToClassList("thry-range-slider__rail"); Add(rail);
            var tracker = new VisualElement { pickingMode = PickingMode.Ignore }; tracker.AddToClassList("unity-base-slider__tracker"); rail.Add(tracker);
            _lane = new VisualElement { pickingMode = PickingMode.Ignore }; _lane.AddToClassList("thry-range-slider__lane"); rail.Add(_lane);
            _fill = new VisualElement { pickingMode = PickingMode.Ignore }; _fill.AddToClassList("thry-range-slider__fill"); _lane.Add(_fill);
            _fill.generateVisualContent += context => ColorPickerDrawing.Gradient(context, _fill.contentRect, t => Color.Lerp(_fillStart, _fillEnd, t), 0, 1, 1);
            _fill.RegisterCallback<CustomStyleResolvedEvent>(e => {
                if (e.target != _fill) return;
                if (_fill.customStyle.TryGetValue(FillStart, out Color start)) _fillStart = start;
                if (_fill.customStyle.TryGetValue(FillEnd, out Color end)) _fillEnd = end;
                _fill.MarkDirtyRepaint();
            });
            for (int i = 0; i < 2; i++)
            {
                _anchors[i] = new VisualElement { pickingMode = PickingMode.Ignore };
                _anchors[i].AddToClassList("unity-base-slider__dragger"); _anchors[i].AddToClassList("thry-range-slider__anchor");
                _lane.Add(_anchors[i]);
            }
            tooltip="Drag either end, or drag between them to move the range. Escape cancels the drag. Home/End selects an end; arrow keys adjust it. Shift moves faster, Alt moves slower.";
            RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0 || !enabledInHierarchy || _part >= 0) return;
                var v = _read(); _original = v; _dragLimits = _limits(); Focus();
                float x = _lane.WorldToLocal(e.position).x, press = Value(x);
                float startX = Position(v.x), endX = Position(v.y), toStart = Mathf.Abs(x - startX), toEnd = Mathf.Abs(x - endX);
                bool grabbed = Mathf.Min(toStart, toEnd) <= GrabRadius;
                _part = grabbed && Mathf.Abs(endX - startX) < 1 ? 3 : grabbed || x <= startX || x >= endX ? (toStart < toEnd ? 0 : 1) : 2;
                // Grabbing keeps the pointer's offset from the anchor; a click beside the anchors jumps the nearest one there.
                _grabOffset = _part == 2 || grabbed ? press - Mathf.Clamp(_part == 1 ? v.y : v.x, _dragLimits.x, _dragLimits.y) : 0;
                if (_part < 2) _focusedAnchor = _part;
                _pointerId = e.pointerId; _begin?.Invoke(_part == 0 ? 1 : _part == 1 ? 2 : 3);
                this.CapturePointer(e.pointerId);
                if (_part < 2 && !grabbed) Drag(press); else Refresh();
                e.StopPropagation();
            });
            RegisterCallback<PointerMoveEvent>(e =>
            {
                if (_part < 0 || e.pointerId != _pointerId || !this.HasPointerCapture(e.pointerId)) return;
                float value = Value(_lane.WorldToLocal(e.position).x) - _grabOffset;
                if (_part == 3)
                {
                    float stacked = Mathf.Clamp(_original.x, _dragLimits.x, _dragLimits.y);
                    if (Mathf.Approximately(value, stacked)) return;
                    _part = _focusedAnchor = value < stacked ? 0 : 1;
                }
                Drag(value); e.StopPropagation();
            });
            RegisterCallback<PointerUpEvent>(e => { if (e.pointerId != _pointerId) return; Finish(); e.StopPropagation(); });
            RegisterCallback<PointerCaptureOutEvent>(e => Finish());
            RegisterCallback<DetachFromPanelEvent>(e => Finish());
            RegisterCallback<NavigationMoveEvent>(e =>
            {
                if (e.direction == NavigationMoveEvent.Direction.Left || e.direction == NavigationMoveEvent.Direction.Right) ColorWheel.KeepFocus(this, e);
            });
            RegisterCallback<KeyDownEvent>(e =>
            {
                if (!enabledInHierarchy) return;
                if (e.keyCode == KeyCode.Escape && _part >= 0)
                {
                    if (_cancel != null) _cancel(); else _write(_original, 3);
                    Finish(); e.StopPropagation(); e.PreventDefaultHandling(); return;
                }
                if (_part >= 0 || Mixed) return;
                if (e.keyCode == KeyCode.Home || e.keyCode == KeyCode.End)
                { _focusedAnchor = e.keyCode == KeyCode.Home ? 0 : 1; Refresh(); e.StopPropagation(); e.PreventDefaultHandling(); return; }
                int direction = e.keyCode == KeyCode.RightArrow ? 1 : e.keyCode == KeyCode.LeftArrow ? -1 : 0;
                if (direction == 0) return;
                var v = _read(); var bounds = _limits();
                float step = direction * (e.shiftKey ? .1f : e.altKey ? .001f : .01f) * (bounds.y - bounds.x);
                if (_focusedAnchor == 0) v.x = Mathf.Clamp(v.x + step, bounds.x, Mathf.Clamp(v.y, bounds.x, bounds.y));
                else v.y = Mathf.Clamp(v.y + step, Mathf.Clamp(v.x, bounds.x, bounds.y), bounds.y);
                _write(v, 1 << _focusedAnchor); Refresh(); e.StopPropagation(); e.PreventDefaultHandling();
            });
        }
        internal void Refresh()
        {
            var v = _read(); var bounds = _part >= 0 ? _dragLimits : _limits();
            float start = Mathf.InverseLerp(bounds.x, bounds.y, v.x), end = Mathf.InverseLerp(bounds.x, bounds.y, v.y);
            _anchors[0].style.left = Length.Percent(start * 100); _anchors[1].style.left = Length.Percent(end * 100);
            _fill.style.left = Length.Percent(start * 100); _fill.style.width = Length.Percent(Mathf.Max(0, end - start) * 100);
            var display = Mixed ? DisplayStyle.None : DisplayStyle.Flex;
            _fill.style.display = display;
            for (int i = 0; i < 2; i++) { _anchors[i].style.display = display; _anchors[i].EnableInClassList(SelectedClass, i == _focusedAnchor); }
        }
        private void Drag(float value)
        {
            var v = _original; var bounds = _dragLimits; int mask;
            if (_part == 2)
            {
                float width = Mathf.Clamp(_original.y - _original.x, 0, bounds.y - bounds.x);
                v.x = Mathf.Clamp(value, bounds.x, bounds.y - width); v.y = v.x + width; mask = 3;
            }
            else if (_part == 0) { v.x = Mathf.Clamp(value, bounds.x, Mathf.Clamp(v.y, bounds.x, bounds.y)); mask = 1; }
            else { v.y = Mathf.Clamp(value, Mathf.Clamp(v.x, bounds.x, bounds.y), bounds.y); mask = 2; }
            _write(v, mask); Refresh();
        }
        private void Finish()
        {
            if (_part < 0) return;
            _part = -1;
            if (_pointerId >= 0 && this.HasPointerCapture(_pointerId)) this.ReleasePointer(_pointerId);
            _pointerId = -1; _end?.Invoke(); Refresh();
        }
        private float Value(float x) => Mathf.LerpUnclamped(_dragLimits.x, _dragLimits.y, x / Mathf.Max(1, _lane.contentRect.width));
        private float Position(float value) => Mathf.InverseLerp(_dragLimits.x, _dragLimits.y, value) * _lane.contentRect.width;
    }

    internal sealed class RetainedRamp : VisualElement
    {
        private readonly Func<Vector4> _read; private readonly Action<int,Vector4,int> _write;
        private readonly Action<int> _begin;
        private readonly Action _cancel, _end;
        private readonly bool _normalized, _unclampedZ, _unclampedW;
        private int _handle=-1;
        private int _focusedHandle, _pointerId = -1;
        private Vector4 _original;
        private Vector3 _dragBounds;
        static readonly CustomStyleProperty<float> RampStroke = new CustomStyleProperty<float>("--ramp-stroke-width");
        static readonly CustomStyleProperty<float> RampHandleRadius = new CustomStyleProperty<float>("--ramp-handle-radius");
        static readonly CustomStyleProperty<Color> RampLineColor = new CustomStyleProperty<Color>("--ramp-line-color");
        static readonly CustomStyleProperty<Color> RampHandleColor = new CustomStyleProperty<Color>("--ramp-handle-color");
        float _strokeWidth = 2, _handleRadius = 4;
        Color _lineColor = new Color(.48f, .68f, .84f), _handleColor = new Color(.8f, .8f, .8f);
        float PlotInset => Mathf.Max(6, _handleRadius + _strokeWidth);

        internal RetainedRamp(Func<Vector4> read,Action<Vector4> write,string[] modes)
            : this(read,(handle,value,mask)=>write(value),modes,null,null,null) {}
        internal RetainedRamp(Func<Vector4> read,Action<int,Vector4,int> write,string[] modes,Action<int> begin,Action cancel,Action end)
        {
            _read=read;_write=write;_begin=begin;_cancel=cancel;_end=end;_unclampedZ=modes.Any(m=>m.Equals("unclampedZ",StringComparison.OrdinalIgnoreCase));_unclampedW=modes.Any(m=>m.Equals("unclampedW",StringComparison.OrdinalIgnoreCase));
            _normalized = modes.Any(m => m.Equals("normalized", StringComparison.OrdinalIgnoreCase));
            AddToClassList("thry-ramp"); focusable=true; generateVisualContent+=Draw;
            RegisterCallback<CustomStyleResolvedEvent>(e => {
                if (e.target != this) return;
                float number; Color color;
                _strokeWidth = customStyle.TryGetValue(RampStroke, out number) ? Mathf.Max(0, number) : 2;
                _handleRadius = customStyle.TryGetValue(RampHandleRadius, out number) ? Mathf.Max(1, number) : 4;
                _lineColor = customStyle.TryGetValue(RampLineColor, out color) ? color : new Color(.48f, .68f, .84f);
                _handleColor = customStyle.TryGetValue(RampHandleColor, out color) ? color : new Color(.8f, .8f, .8f);
                MarkDirtyRepaint();
            });
            tooltip="Drag an endpoint. Escape cancels the drag. Home/End selects an endpoint; arrow keys adjust it. Shift moves faster, Alt moves slower.";
            RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0 || !enabledInHierarchy) return;
                var v = _read(); _original=v; _dragBounds = Bounds(v); Focus();
                var a = Point(v.z, v.x, v); var b = Point(v.w, v.y, v);
                _handle = Vector2.Distance(e.localPosition, a) < Vector2.Distance(e.localPosition, b) ? 0 : 1;
                _focusedHandle=_handle; _pointerId=e.pointerId; _begin?.Invoke(_handle);
                this.CapturePointer(e.pointerId); e.StopPropagation();
            });
            RegisterCallback<PointerMoveEvent>(e =>
            {
                if (_handle < 0 || !this.HasPointerCapture(e.pointerId)) return;
                var v = _read();
                // Freeze the plot's scale for this gesture and stop at its edges.
                // Recomputing it from each new value causes runaway magnification.
                float time = Mathf.Clamp01((e.localPosition.x - PlotInset) / Mathf.Max(1, contentRect.width - 2 * PlotInset)) * _dragBounds.x;
                float value = Mathf.Lerp(_dragBounds.z, _dragBounds.y,
                    Mathf.Clamp01((e.localPosition.y - PlotInset) / Mathf.Max(1, contentRect.height - 2 * PlotInset)));
                if (_handle == 0)
                {
                    v.z = Mathf.Clamp(time, 0, Mathf.Max(0, Mathf.Min(v.w, _unclampedZ ? _dragBounds.x : 1)));
                    v.x = value;
                }
                else
                {
                    float maxTime = _unclampedW ? _dragBounds.x : 1;
                    v.w = Mathf.Clamp(time, Mathf.Clamp(v.z, 0, maxTime), maxTime);
                    v.y = value;
                }
                _write(_handle,v,(1<<_handle)|(1<<(_handle+2))); MarkDirtyRepaint(); e.StopPropagation();
            });
            RegisterCallback<PointerUpEvent>(e => Finish());
            RegisterCallback<PointerCaptureOutEvent>(e => { _handle = -1; _pointerId=-1; _end?.Invoke(); MarkDirtyRepaint(); });
            RegisterCallback<DetachFromPanelEvent>(e => { _handle=-1;_pointerId=-1;_end?.Invoke(); });
            RegisterCallback<FocusInEvent>(e=>MarkDirtyRepaint());
            RegisterCallback<FocusOutEvent>(e=>MarkDirtyRepaint());
            RegisterCallback<KeyDownEvent>(e=>
            {
                if(!enabledInHierarchy) return;
                if(e.keyCode==KeyCode.Escape && _handle>=0)
                {
                    if(_cancel!=null) _cancel(); else _write(_handle,_original,(1<<_handle)|(1<<(_handle+2)));
                    Finish(); e.StopPropagation(); e.PreventDefaultHandling(); return;
                }
                if(_handle>=0) return;
                if(e.keyCode==KeyCode.Home || e.keyCode==KeyCode.End)
                { _focusedHandle=e.keyCode==KeyCode.Home?0:1;MarkDirtyRepaint();e.StopPropagation();e.PreventDefaultHandling();return; }
                bool time=e.keyCode==KeyCode.LeftArrow||e.keyCode==KeyCode.RightArrow;
                bool value=e.keyCode==KeyCode.UpArrow||e.keyCode==KeyCode.DownArrow;
                if(!time&&!value) return;
                var v=_read();var bounds=Bounds(v);float step=e.shiftKey ? .1f : e.altKey ? .001f : .01f;
                if(time)
                {
                    float next=v[_focusedHandle+2]+(e.keyCode==KeyCode.RightArrow?step:-step)*bounds.x;
                    if(_focusedHandle==0)v.z=Mathf.Clamp(next,0,Mathf.Max(0,Mathf.Min(v.w,_unclampedZ?bounds.x:1)));
                    else {float max=_unclampedW?bounds.x:1;v.w=Mathf.Clamp(next,Mathf.Clamp(v.z,0,max),max);}
                }
                else v[_focusedHandle]=Mathf.Clamp(v[_focusedHandle]+(e.keyCode==KeyCode.UpArrow?step:-step)*(bounds.z-bounds.y),bounds.y,bounds.z);
                _write(_focusedHandle,v,1<<(_focusedHandle+(time?2:0)));MarkDirtyRepaint();e.StopPropagation();e.PreventDefaultHandling();
            });
        }
        private void Finish()
        {
            _handle=-1;
            if(_pointerId>=0 && this.HasPointerCapture(_pointerId)) this.ReleasePointer(_pointerId);
            _pointerId=-1;_end?.Invoke();MarkDirtyRepaint();
        }
        private Vector3 Bounds(Vector4 v) => new Vector3(
            _unclampedZ || _unclampedW ? Mathf.Max(1, v.z, v.w) : 1,
            _normalized ? Mathf.Min(0, v.x, v.y) : 0,
            _normalized ? Mathf.Max(1, v.x, v.y) : 1);
        private Vector2 Point(float t, float value, Vector4 v)
        {
            var bounds = _handle >= 0 ? _dragBounds : Bounds(v);
            return new Vector2(PlotInset + Mathf.Clamp01(t / bounds.x) * Mathf.Max(0, contentRect.width - 2 * PlotInset),
                PlotInset + Mathf.InverseLerp(bounds.z, bounds.y, value) * Mathf.Max(0, contentRect.height - 2 * PlotInset));
        }
        private void Draw(MeshGenerationContext context)
        {
            var v=_read(); var p=context.painter2D;p.lineWidth=_strokeWidth;p.strokeColor=_lineColor;p.BeginPath();p.MoveTo(Point(0,v.x,v));p.LineTo(Point(v.z,v.x,v));p.LineTo(Point(v.w,v.y,v));p.LineTo(Point(Mathf.Max(1,v.w),v.y,v));p.Stroke();
            var points=new[]{Point(v.z,v.x,v),Point(v.w,v.y,v)};
            for(int i=0;i<points.Length;i++){p.fillColor=focusController?.focusedElement==this&&i==_focusedHandle?_lineColor:_handleColor;p.BeginPath();p.Arc(points[i],_handleRadius,0,360);p.Fill();}
        }
    }

    // Edits a Curve4 Bezier (start, handle at 1/3, handle at 2/3, end). Handles are drawn at a fixed length along
    // the curve's direction; dragging one sets its height within the handle range.
    internal sealed class RetainedCurve4 : VisualElement
    {
        const float HandleLength = 32;
        // Handles may reach past the 0-1 box for ends up to 9x as steep as a straight line; the shader clamps
        // the part of the curve that leaves the box.
        const float HandleMin = -2, HandleMax = 3;
        static float ClampHandle(float height) => Mathf.Clamp(height, HandleMin, HandleMax);
        // Parts: start point, start handle, end handle, end point.
        static readonly int[] PartMasks = { 1 | 2, 2, 4, 4 | 8 };
        static readonly CustomStyleProperty<float> Stroke = new CustomStyleProperty<float>("--ramp-stroke-width");
        static readonly CustomStyleProperty<float> HandleRadius = new CustomStyleProperty<float>("--ramp-handle-radius");
        static readonly CustomStyleProperty<Color> LineColor = new CustomStyleProperty<Color>("--ramp-line-color");
        static readonly CustomStyleProperty<Color> HandleColor = new CustomStyleProperty<Color>("--ramp-handle-color");
        private readonly Func<Vector4> _read; private readonly Action<Vector4,int> _write;
        private readonly Action<int> _begin; private readonly Action _cancel, _end;
        private int _part = -1, _focusedPart, _pointerId = -1;
        private Vector4 _original;
        float _strokeWidth = 2, _handleRadius = 4;
        Color _lineColor = new Color(.48f, .68f, .84f), _handleColor = new Color(.8f, .8f, .8f);
        float PlotInset => Mathf.Max(6, _handleRadius + _strokeWidth);
        float PlotWidth => Mathf.Max(1, contentRect.width - 2 * PlotInset);
        float PlotHeight => Mathf.Max(1, contentRect.height - 2 * PlotInset);

        internal RetainedCurve4(Func<Vector4> read, Action<Vector4,int> write, Action<int> begin, Action cancel, Action end)
        {
            _read=read;_write=write;_begin=begin;_cancel=cancel;_end=end;
            AddToClassList("thry-ramp"); AddToClassList("thry-curve4"); focusable=true; generateVisualContent+=Draw;
            RegisterCallback<CustomStyleResolvedEvent>(e => {
                if (e.target != this) return;
                float number; Color color;
                _strokeWidth = customStyle.TryGetValue(Stroke, out number) ? Mathf.Max(0, number) : 2;
                _handleRadius = customStyle.TryGetValue(HandleRadius, out number) ? Mathf.Max(1, number) : 4;
                _lineColor = customStyle.TryGetValue(LineColor, out color) ? color : new Color(.48f, .68f, .84f);
                _handleColor = customStyle.TryGetValue(HandleColor, out color) ? color : new Color(.8f, .8f, .8f);
                MarkDirtyRepaint();
            });
            tooltip="Drag an end point or its handle. Right-click for presets. Escape cancels the drag; up and down arrows nudge the last point you touched.";
            RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0 || !enabledInHierarchy) return;
                var v = _read(); var points = Points(v); Focus();
                int nearest = -1; float best = 14;
                for (int i = 0; i < points.Length; i++) { float d = Vector2.Distance(e.localPosition, points[i]); if (d < best) { best = d; nearest = i; } }
                if (nearest < 0) return;
                _part = _focusedPart = nearest; _original = v; _pointerId = e.pointerId; _begin?.Invoke(PartMasks[_part]);
                this.CapturePointer(e.pointerId); e.StopPropagation(); MarkDirtyRepaint();
            });
            RegisterCallback<PointerMoveEvent>(e =>
            {
                if (_part < 0 || !this.HasPointerCapture(e.pointerId)) return;
                var v = _read(); Vector2 mouse = e.localPosition;
                if (_part == 1 || _part == 2) v[_part] = HandleHeight(v, _part == 2, mouse);
                else
                {
                    float value = Mathf.Clamp01(1 - (mouse.y - PlotInset) / PlotHeight);
                    int point = _part == 0 ? 0 : 3, handle = _part == 0 ? 1 : 2;
                    v[point] = value; v[handle] = ClampHandle(_original[handle] + value - _original[point]);
                }
                _write(v, PartMasks[_part]); MarkDirtyRepaint(); e.StopPropagation();
            });
            RegisterCallback<PointerUpEvent>(e => Finish());
            RegisterCallback<PointerCaptureOutEvent>(e => { _part = -1; _pointerId = -1; _end?.Invoke(); MarkDirtyRepaint(); });
            RegisterCallback<DetachFromPanelEvent>(e => { _part = -1; _pointerId = -1; _end?.Invoke(); });
            RegisterCallback<FocusInEvent>(e => MarkDirtyRepaint());
            RegisterCallback<FocusOutEvent>(e => MarkDirtyRepaint());
            RegisterCallback<KeyDownEvent>(e =>
            {
                if (!enabledInHierarchy) return;
                if (e.keyCode == KeyCode.Escape && _part >= 0)
                {
                    if (_cancel != null) _cancel(); else _write(_original, PartMasks[_part]);
                    Finish(); e.StopPropagation(); e.PreventDefaultHandling(); return;
                }
                if (_part >= 0 || (e.keyCode != KeyCode.UpArrow && e.keyCode != KeyCode.DownArrow)) return;
                var v = _read(); float step = (e.shiftKey ? .1f : e.altKey ? .001f : .01f) * (e.keyCode == KeyCode.UpArrow ? 1 : -1);
                v[_focusedPart] = _focusedPart == 1 || _focusedPart == 2 ? ClampHandle(v[_focusedPart] + step) : Mathf.Clamp01(v[_focusedPart] + step);
                if (_focusedPart == 0) v[1] = ClampHandle(v[1] + step);
                if (_focusedPart == 3) v[2] = ClampHandle(v[2] + step);
                _write(v, PartMasks[_focusedPart]); MarkDirtyRepaint(); e.StopPropagation(); e.PreventDefaultHandling();
            });
        }
        private void Finish()
        {
            _part = -1;
            if (_pointerId >= 0 && this.HasPointerCapture(_pointerId)) this.ReleasePointer(_pointerId);
            _pointerId = -1; _end?.Invoke(); MarkDirtyRepaint();
        }
        private Vector2 Point(float t, float value) => new Vector2(PlotInset + t * PlotWidth, PlotInset + (1 - value) * PlotHeight);
        private Vector2 Tip(Vector4 v, bool end)
        {
            Vector2 key = end ? Point(1, v.w) : Point(0, v.x), control = end ? Point(2f / 3, v.z) : Point(1f / 3, v.y);
            return key + (control - key).normalized * HandleLength;
        }
        private Vector2[] Points(Vector4 v) => new[] { Point(0, v.x), Tip(v, false), Tip(v, true), Point(1, v.w) };
        // The handle's direction from its point sets the slope there; past vertical it holds the steepest slope.
        private float HandleHeight(Vector4 v, bool end, Vector2 mouse)
        {
            Vector2 key = end ? Point(1, v.w) : Point(0, v.x);
            float run = (end ? key.x - mouse.x : mouse.x - key.x) / PlotWidth, rise = (key.y - mouse.y) / PlotHeight;
            return run > 1e-4f ? ClampHandle((end ? v.w : v.x) + rise / run / 3)
                : rise >= 0 ? HandleMax : HandleMin;
        }
        private void Draw(MeshGenerationContext context)
        {
            var v = _read(); var p = context.painter2D;
            p.lineWidth = _strokeWidth; p.strokeColor = _lineColor; p.BeginPath();
            for (int i = 0; i <= 48; i++)
            {
                float t = i / 48f, u = 1 - t;
                var point = Point(t, Mathf.Clamp01(u * u * u * v.x + 3 * t * u * u * v.y + 3 * t * t * u * v.z + t * t * t * v.w));
                if (i == 0) p.MoveTo(point); else p.LineTo(point);
            }
            p.Stroke();
            var points = Points(v);
            int active = _part >= 0 ? _part : focusController?.focusedElement == this ? _focusedPart : -1;
            p.lineWidth = Mathf.Max(1, _strokeWidth * .75f);
            for (int i = 1; i <= 2; i++)
            {
                p.strokeColor = i == active ? _lineColor : _handleColor;
                p.BeginPath(); p.MoveTo(points[i == 1 ? 0 : 3]); p.LineTo(points[i]); p.Stroke();
                p.BeginPath(); p.Arc(points[i], _handleRadius, 0, 360); p.Stroke();
            }
            foreach (int i in new[] { 0, 3 })
            {
                p.fillColor = i == active ? _lineColor : _handleColor;
                p.BeginPath(); p.Arc(points[i], _handleRadius, 0, 360); p.Fill();
            }
        }
    }
}
