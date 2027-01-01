//Original Code from https://github.com/DarthShader/Kaj-Unity-Shaders
/**MIT License

Copyright (c) 2020 DarthShader

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.**/

//#define DEBUG_IF_DEF_REMOVAL

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;
using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Text;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using Object = UnityEngine.Object;
using System.Reflection;
using Thry.ThryEditor.Helpers;
using JetBrains.Annotations;

#if VRC_SDK_VRCSDK3
using VRC.SDKBase;
#endif

#if VRC_SDK_VRCSDK3
using VRC.SDKBase.Editor.BuildPipeline;
#endif

#if VRC_SDK_VRCSDK3 && !UDON
using static VRC.SDK3.Avatars.Components.VRCAvatarDescriptor;
using VRC.SDK3.Avatars.Components;
#endif

namespace Thry.ThryEditor
{

    public enum LightMode
    {
        Always=1,
        ForwardBase=2,
        ForwardAdd=4,
        Deferred=8,
        ShadowCaster=16,
        MotionVectors=32,
        PrepassBase=64,
        PrepassFinal=128,
        Vertex=256,
        VertexLMRGBM=512,
        VertexLM=1024
    }

    // Static methods to generate new shader files with in-place constants based on a material's properties
    // and link that new shader to the material automatically
    public class ShaderOptimizer
    {
        // Tags
        public const string TAG_ORIGINAL_SHADER = "OriginalShader";
        public const string TAG_LOCKED_RENAME_SUFFIX = "thry_locked_rename_suffix";
        public const string TAG_ORIGINAL_SHADER_GUID = "OriginalShaderGUID";
        public const string TAG_ALL_MATERIALS_GUIDS_USING_THIS_LOCKED_SHADER = "AllLockedGUIDS";
        //When locking don't include code from define blocks that are not enabled
        const bool REMOVE_UNUSED_IF_DEFS = true;

        // When locking, drop detected serialized textures whose properties the current shader no longer declares,
        // which can cause issues with bloating memory on the material. Set this to true to take care of them.
        // Switch this to false to keep them in.
        const bool REMOVE_ORPHANED_TEXTURES = true;

        // For some reason, 'if' statements with replaced constant (literal) conditions cause some compilation error
        // So until that is figured out, branches will be removed by default
        // Set to false if you want to keep UNITY_BRANCH and [branch]
        public static bool RemoveUnityBranches = true;

        // Material property suffix that controls whether the property of the same name gets baked into the optimized shader
        // e.g. if _Color exists and _ColorAnimated = 1, _Color will not be baked in
        public static readonly string AnimatedPropertySuffix = "Animated";
        public static readonly string AnimatedTagSuffix = "Animated";
        public static readonly string ExemptFromLockingSuffix = "NL";

        // Currently, Material.SetShaderPassEnabled doesn't work on "ShadowCaster" lightmodes,
        // and doesn't let "ForwardAdd" lights get turned into vertex lights if "ForwardAdd" is simply disabled
        // vs. if the pases didn't exist at all in the shader.
        // The Optimizer will take a mask property by this name and attempt to correct these issues
        // by hard-removing the shadowcaster and fwdadd passes from the shader being optimized.
        public static readonly string DisabledLightModesPropertyName = "_LightModes";

        // Obsolete, but still kept out of the baked values
        public static readonly string UseInlineSamplerStatesPropertyName = "_InlineSamplerStates";

        // Material properties are put into each CGPROGRAM as preprocessor defines when the optimizer is run.
        // This is mainly targeted at culling interpolators and lines that rely on those interpolators.
        // (The compiler is not smart enough to cull VS output that isn't used anywhere in the PS)
        // Additionally, simply enabling the optimizer can define a keyword, whose name is stored here.
        // This keyword is added to the beginning of all passes, right after CGPROGRAM
        public static readonly string OptimizerEnabledKeyword = "OPTIMIZER_ENABLED";

        // Mega shaders are expected to have geometry and tessellation shaders enabled by default,
        // but with the ability to be disabled by convention property names when the optimizer is run.
        // Additionally, they can be removed per-lightmode by the given property name plus
        // the lightmode name as a suffix (e.g. group_toggle_GeometryShadowCaster)
        // Geometry and Tessellation shaders are REMOVED by default, but if the main gorups
        // are enabled certain pass types are assumed to be ENABLED
        public static readonly string GeometryShaderEnabledPropertyName = "GeometryShader_Enabled";
        public static readonly string TessellationEnabledPropertyName = "Tessellation_Enabled";
        private static bool UseGeometry = false;
        private static bool UseGeometryForwardBase = true;
        private static bool UseGeometryForwardAdd = true;
        private static bool UseGeometryShadowCaster = true;
        private static bool UseGeometryMeta = true;
        private static bool UseTessellation = false;
        private static bool UseTessellationForwardBase = true;
        private static bool UseTessellationForwardAdd = true;
        private static bool UseTessellationShadowCaster = true;
        private static bool UseTessellationMeta = false;

        // Tessellation can be slightly optimized with a constant max tessellation factor attribute
        // on the hull shader.  A non-animated property by this name will replace the argument of said
        // attribute if it exists.
        public static readonly string TessellationMaxFactorPropertyName = "_TessellationFactorMax";

        enum LightModeType { None, ForwardBase, ForwardAdd, ShadowCaster, Meta, DepthOnly, DepthNormals };
        private static LightModeType CurrentLightmode = LightModeType.None;

        // Would be better to dynamically parse the "C:\Program Files\UnityXXXX\Editor\Data\CGIncludes\" folder
        // to get version specific includes but eh
        public static readonly HashSet<string> DefaultUnityShaderIncludes = new HashSet<string>()
        {
            "UnityUI.cginc",
            "AutoLight.cginc",
            "GLSLSupport.glslinc",
            "HLSLSupport.cginc",
            "Lighting.cginc",
            "SpeedTreeBillboardCommon.cginc",
            "SpeedTreeCommon.cginc",
            "SpeedTreeVertex.cginc",
            "SpeedTreeWind.cginc",
            "TerrainEngine.cginc",
            "TerrainSplatmapCommon.cginc",
            "Tessellation.cginc",
            "UnityBuiltin2xTreeLibrary.cginc",
            "UnityBuiltin3xTreeLibrary.cginc",
            "UnityCG.cginc",
            "UnityCG.glslinc",
            "UnityCustomRenderTexture.cginc",
            "UnityDeferredLibrary.cginc",
            "UnityDeprecated.cginc",
            "UnityGBuffer.cginc",
            "UnityGlobalIllumination.cginc",
            "UnityImageBasedLighting.cginc",
            "UnityInstancing.cginc",
            "UnityLightingCommon.cginc",
            "UnityMetaPass.cginc",
            "UnityPBSLighting.cginc",
            "UnityShaderUtilities.cginc",
            "UnityShaderVariables.cginc",
            "UnityShadowLibrary.cginc",
            "UnitySprites.cginc",
            "UnityStandardBRDF.cginc",
            "UnityStandardConfig.cginc",
            "UnityStandardCore.cginc",
            "UnityStandardCoreForward.cginc",
            "UnityStandardCoreForwardSimple.cginc",
            "UnityStandardInput.cginc",
            "UnityStandardMeta.cginc",
            "UnityStandardParticleInstancing.cginc",
            "UnityStandardParticles.cginc",
            "UnityStandardParticleShadow.cginc",
            "UnityStandardShadow.cginc",
            "UnityStandardUtils.cginc",
            "Packages/com.unity.render-pipelines.core/Runtime/Lighting/ProbeVolume/DecodeSH.hlsl",
            "Packages/com.unity.render-pipelines.core/Runtime/Lighting/ProbeVolume/ProbeVolume.hlsl",
            "Packages/com.unity.render-pipelines.core/Runtime/Lighting/ProbeVolume/ShaderVariablesProbeVolumes.cs.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/ACES.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/API/D3D11.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/API/GLCore.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/API/GLES3.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/API/Metal.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/API/Switch.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/API/Validate.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/API/Vulkan.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/API/WebGPU.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonDeprecated.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonMaterial.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/Macros.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/MetaPass.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/Random.hlsl",
            "Packages/com.unity.render-pipelines.core/ShaderLibrary/SphericalHarmonics.hlsl",
            "Packages/com.unity.render-pipelines.gamecore/ShaderLibrary/API/GameCore.hlsl",
            "Packages/com.unity.render-pipelines.ps4/ShaderLibrary/API/PSSL.hlsl",
            "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl",
            "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl",
            "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MotionVectorsCommon.hlsl",
            "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl",
            "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RealtimeLights.hlsl",
            "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl",
            "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl",
            "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl",
            "Packages/com.unity.render-pipelines.xboxone/ShaderLibrary/API/XBoxOne.hlsl"
        };

        public static readonly HashSet<char> ValidSeparators = new HashSet<char>() { ' ', '\t', '\r', '\n', ';', ',', '.', '(', ')', '[', ']', '{', '}', '>', '<', '=', '!', '&', '|', '^', '+', '-', '*', '/', '#' };

        static readonly Regex DefineDeclarationRegex = new Regex(@"^\s*#\s*define\s+(\w+)(?:\([^)]*\))?", RegexOptions.Compiled);
        static readonly Regex VectorDeclarationRegex = new Regex(@"\b(?:float|half|fixed)([234]?)\s+(\w+)\s*;", RegexOptions.Compiled);
        static readonly Regex ExcludedTexturePropertyRegex = new Regex(@",\s*(?:2D|2DArray|3D|Cube|CubeArray|Any)\s*\)\s*=\s*""[^""]*""\s*\{\s*\}\s*$", RegexOptions.Compiled);

        public static readonly HashSet<string> DontRemoveIfBranchesKeywords = new HashSet<string>() { "UNITY_SINGLE_PASS_STEREO", "FORWARD_BASE_PASS", "FORWARD_ADD_PASS", "POINT", "SPOT" };
        public static readonly HashSet<string> KeywordsUsedByPragmas = new HashSet<string>() {  };

        public static readonly HashSet<string> ValidPropertyDataTypes = new HashSet<string>()
        {
            "int",
            "float",
            "float2",
            "float3",
            "float4",
            "half",
            "half2",
            "half3",
            "half4",
            "fixed",
            "fixed2",
            "fixed3",
            "fixed4"
        };

        // Drawers whose property picks one of a list of whole numbers
        static readonly string[] EnumDrawerNames = { "Enum", "KeywordEnum", "ThryWideEnum" };

        public static readonly HashSet<string> IllegalPropertyRenames = new HashSet<string>()
        {
            "_MainTex",
            "_Color",
            "_EmissionColor",
            "_BumpScale",
            "_Cutoff",
            "_DetailNormalMapScale",
            "_DstBlend",
            "_GlossMapScale",
            "_Glossiness",
            "_GlossyReflections",
            "_Metallic",
            "_Mode",
            "_OcclusionStrength",
            "_Parallax",
            "_SmoothnessTextureChannel",
            "_SpecularHighlights",
            "_SrcBlend",
            "_UVSec",
            "_ZWrite"
        };

        public static readonly HashSet<string> PropertiesToSkipInMaterialEquallityComparission = new HashSet<string>
        {
            "shader_master_label",
            "shader_is_using_thry_editor"
        };

        public enum RenderPipeline
        {
            BuiltIn,
            URP,
            Other
        };

        public static readonly string[] PreprocessStructureStart = new string[]
        {
            "CGINCLUDE",
            "CBUFFER_START(UnityPerMaterial)"
        };

        public static readonly string[] PreprocessStructureEnd = new string[]
        {
            "ENDCG",
            "CBUFFER_END"
        };

        public static readonly string[] CodeBlockStart = new string[]
        {
            "CGPROGRAM",
            "HLSLPROGRAM"
        };

        public static readonly string[] CodeBlockEnd = new string[]
        {
            "ENDCG",
            "ENDHLSL"
        };

        // Index of the delimiter in <paramref name="starts"/> that <paramref name="trimmedLine"/> opens, or -1.
        private static int IndexOfBlockStart(string trimmedLine, string[] starts)
        {
            for (int k = 0; k < starts.Length; k++)
                if (trimmedLine.StartsWith(starts[k], StringComparison.Ordinal)) return k;
            return -1;
        }

        public enum PropertyType
        {
            Vector,
            Float,
            RoundedUniform
        }

        public class PropertyData
        {
            public PropertyType type;
            public string name;
            public Vector4 value;
            public string lastDeclarationType;
            // Components the shader declares for a vector, 0 when unknown
            public int declaredSize;

            public void ToCode(StringBuilder sb)
            {
                if (type == PropertyType.RoundedUniform)
                {
                    sb.Append("round(").Append(name).Append(')');
                    return;
                }
                if (Config.Instance.enableDeveloperMode)
                {
                    sb.Append(" /*");
                    sb.Append(name);
                    sb.Append("*/");
                }
                switch (type)
                    {
                        case PropertyType.Float:
                            float x = Finite(value.x);
                            string constantValue;
                            // Special Handling for ints
                            if (lastDeclarationType == "int")
                                constantValue = x.ToString("F0", CultureInfo.InvariantCulture);
                            else
                                constantValue = x.ToString("0.0####################", CultureInfo.InvariantCulture);

                            // Wrap negative literals in parentheses so callers like `-_Prop` don't
                            // collapse into `--1.25` (parsed as pre-decrement on a non-l-value).
                            if (x < 0)
                                sb.Append("(").Append(constantValue).Append(")");
                            else
                                sb.Append(constantValue);
                            break;
                        case PropertyType.Vector:
                            int size = declaredSize == 0 ? 4 : declaredSize;
                            sb.Append("float");
                            if (size > 1) sb.Append(size);
                            sb.Append("(");
                            for (int c = 0; c < size; c++)
                            {
                                if (c > 0) sb.Append(",");
                                sb.Append(Finite(value[c]).ToString(CultureInfo.InvariantCulture));
                            }
                            sb.Append(")");
                            break;
                    }
            }

            // NaN and infinity print as words, which no shader compiles
            internal static float Finite(float value) => float.IsNaN(value) || float.IsInfinity(value) ? 0 : value;
        }

        public class Macro
        {
            public string name;
            public string[] args;
            public string contents;
        }

        public class ParsedShaderFile
        {
            public string filePath;
            public string[] lines;
        }

        public class GrabPassReplacement
        {
            public string originalName;
            public string newName;
        }

        private struct ApplyStruct
        {
            public Material material;
            public Shader shader;
            public string newShaderPath;
            public List<RenamingProperty> animatedPropsToRename;
            public List<RenamingProperty> animatedPropsToDuplicate;
            public string animPropertySuffix;
            public List<string> stripTextures;
        }

        private static string GetColorMaskString(int colorMask)
        {
            if (colorMask == 0) return "0";
            string mask = "";
            if ((colorMask & 8) != 0) mask += "R";
            if ((colorMask & 4) != 0) mask += "G";
            if ((colorMask & 2) != 0) mask += "B";
            if ((colorMask & 1) != 0) mask += "A";
            return mask;
        }

        private static Dictionary<Material, ApplyStruct> s_applyStructsLater = new Dictionary<Material, ApplyStruct>();

#region Public API
        /// <summary>
        /// The type of progress bar to show when locking/unlocking materials
        /// </summary>
        public enum ProgressBar{
            /// <summary>
            /// No progress bar
            /// </summary>
            None,
            /// <summary>
            /// Progress bar with cancel button
            /// </summary>
            Cancellable,
            /// <summary>
            /// Progress bar without cancel button
            /// </summary>
            Uncancellable
        }

        /// <summary>
        /// Locks all given materials
        /// </summary>
        /// <param name="materials">List of materials to lock</param>
        /// <param name="progressBarType">What type of progress bar to show</param>
        /// <returns></returns>
        [PublicAPI]
        public static bool LockMaterials(IEnumerable<Material> materials, ProgressBar progressBarType = ProgressBar.None)
        {
            return SetLockedForAllMaterialsInternal(materials, 1, progressBarType != ProgressBar.None, false, progressBarType == ProgressBar.Cancellable);
        }

        /// <summary>
        /// Unlocks all given materials
        /// </summary>
        /// <param name="materials">List of materials to unlock</param>
        /// <param name="progressBarType">What type of progress bar to show</param>
        /// <returns></returns>
        [PublicAPI]
        public static bool UnlockMaterials(IEnumerable<Material> materials, ProgressBar progressBarType = ProgressBar.None)
        {
            return SetLockedForAllMaterialsInternal(materials, 0, progressBarType != ProgressBar.None, false, progressBarType == ProgressBar.Cancellable);
        }

        public static bool RelockMaterials(IEnumerable<Material> materials, ProgressBar progressBarType = ProgressBar.None)
        {
            var list = materials.ToList();
            return UnlockMaterials(list, progressBarType) && LockMaterials(list, progressBarType);
        }

#endregion
#region MenuItems
        // ifex indenting
        [MenuItem("Assets/Thry/Shaders/Ifex Indenting", false, 305)]
        static void IfExIndenting()
        {
            Shader s = Selection.objects[0] as Shader;
            if (s == null) return;
            string path = AssetDatabase.GetAssetPath(s);
            if(string.IsNullOrEmpty(path)) return;
            // Load the shader file
            string[] lines = File.ReadAllLines(path);
            int indent = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Contains("//endex")) indent = Mathf.Max(0,indent - 1);
                lines[i] = new string(' ', indent * 4) + line;
                if (line.StartsWith("//ifex")) indent++;
            }
            GUIUtility.systemCopyBuffer = string.Join("\n", lines);
        }

        [MenuItem("Assets/Thry/Shaders/Ifex Indenting", true)]
        static bool IfExIndentingValidator()
        {
            return Selection.objects.Length == 1 && Selection.objects[0] is Shader;
        }

        //This does not work for folders on the left side of the project explorer, because they are not exposed to Selection
        internal static IEnumerable<string> GetSelectedFolders()
        {
            return Selection.objects.Select(o => AssetDatabase.GetAssetPath(o)).Where(p => Directory.Exists(p));
        }

        internal static List<Material> FindMaterials(string folderPath, bool recursive = true)
        {
            List<Material> materials = new List<Material>();
            foreach (string f in Directory.GetFiles(folderPath))
            {
                if (AssetDatabase.GetMainAssetTypeAtPath(f) != typeof(Material)) continue;

                materials.Add(AssetDatabase.LoadAssetAtPath<Material>(f));
            }

            if (!recursive) return materials;

            foreach (string f in Directory.GetDirectories(folderPath)) materials.AddRange(FindMaterials(f, true));

            return materials;
        }

        internal static List<Material> FindMaterials(IEnumerable<string> folders, bool recursive = true)
        {
            List<Material> materials = new List<Material>();

            foreach (string f in folders) materials.AddRange(FindMaterials(f, recursive));

            return materials;
        }
        #endregion

        #region Animiated Tagging
        public static void CopyAnimatedTag(MaterialProperty source, Material[] targets)
        {
            string val = (source.targets[0] as Material).GetTag(source.name + AnimatedTagSuffix, false, "");
            foreach (Material m in targets)
            {
                m.SetOverrideTag(source.name+ AnimatedTagSuffix, val);
            }
        }

        public static void CopyAnimatedTag(Material source, MaterialProperty target)
        {
            string val = source.GetTag(target.name + AnimatedTagSuffix, false, "");
            foreach (Material m in target.targets)
            {
                m.SetOverrideTag(target.name + AnimatedTagSuffix, val);
            }
        }

        public static void CopyAnimatedTag(MaterialProperty source, MaterialProperty target)
        {
            string val = (source.targets[0] as Material).GetTag(source.name + AnimatedTagSuffix, false, "");
            foreach (Material m in target.targets)
            {
                m.SetOverrideTag(target.name + AnimatedTagSuffix, val);
            }
        }

        public static void SetAnimatedTag(MaterialProperty prop, string value)
        {
            foreach (Material m in prop.targets)
            {
                m.SetOverrideTag(prop.name + AnimatedTagSuffix, value);
            }
        }

        public static string GetAnimatedTag(MaterialProperty prop)
        {
            return (prop.targets[0] as Material).GetTag(prop.name + AnimatedTagSuffix, false, "");
        }

        public static string GetAnimatedTag(Material m, string prop)
        {
            return m.GetTag(prop + AnimatedTagSuffix, false, "");
        }

        public static bool IsAnimated(Material m, string prop)
        {
            return m.GetTag(prop + AnimatedTagSuffix, false, "0") != "0";
        }

        public static bool CanRename(string prop)
        {
            return !prop.EndsWith("UV", StringComparison.Ordinal) && !prop.EndsWith("Pan", StringComparison.Ordinal);
        }

        public static string CleanStringForPropertyNames(string s)
        {
            s = s.Trim().Replace(" ", "");
            var nameByteArray = System.Text.Encoding.UTF8.GetBytes(s);
            string cleaned = "";
            for (var i = 0; i < nameByteArray.Length; i++)
            {
                if ((nameByteArray[i] >= 65 && nameByteArray[i] <= 122 && nameByteArray[i] != 91 && nameByteArray[i] != 92 && nameByteArray[i] != 93 && nameByteArray[i] != 94 && nameByteArray[i] != 96) || // word characters
                    (nameByteArray[i] >= 48 && nameByteArray[i] <= 57)) // numbers
                {
                    cleaned += System.Text.Encoding.UTF8.GetString(new byte[] { nameByteArray[i] });
                }
                else
                {
                    cleaned += nameByteArray[i].ToString("X2");
                }
            }
            return cleaned;
        }
        #endregion

        #region Shader Property Helpers

        public static RenderPipeline GetActiveRenderPipeline()
        {
            RenderPipelineAsset graphicPipelineAsset = GraphicsSettings.currentRenderPipeline;
            if (graphicPipelineAsset != null)
            {
                if (graphicPipelineAsset.GetType().Name.IndexOf("UniversalRenderPipelineAsset", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return RenderPipeline.URP;
                }
                else
                {
                    return RenderPipeline.Other;
                }
            }
            else
            {
                // Built-in pipeline
                return RenderPipeline.BuiltIn;
            }
        }

        public static string GetRenamedPropertySuffix(Material m)
        {
            return CleanStringForPropertyNames(m.GetTag("thry_rename_suffix", false, m.name));
        }

        public static bool HasCustomRenameSuffix(Material m)
        {
            string cleanedMaterialName = CleanStringForPropertyNames(m.name);
            string suffix = m.GetTag("thry_rename_suffix", false, cleanedMaterialName);
            return suffix != cleanedMaterialName;
        }

        struct RenamingProperty
        {
            public MaterialProperty Prop;
            public string Keyword;
            public string Replace;
            public RenamingProperty(MaterialProperty prop, string keyword, string replace)
            {
                this.Prop = prop;
                this.Keyword = keyword;
                this.Replace = replace;
            }
        }

        public static bool IsPropertyExcemptFromLocking(MaterialProperty prop)
        {
            if(prop == null) return false;
            // if not a texture, but has non-modifiable texture data flag, is used as indicator to prevent locking
            return prop.displayName.EndsWith(ExemptFromLockingSuffix, StringComparison.Ordinal)
                || (prop.GetPropertyType() != ShaderPropertyType.Texture && prop.GetPropertyFlags().HasFlag(ShaderPropertyFlags.NonModifiableTextureData))
                || GetAttributes(prop).Contains("DoNotLock");
        }

        public static bool IsPropertyExcemptFromLocking(ShaderPart part)
        {
            if(part.MaterialProperty == null) return false;
            return part.HasAttribute("DoNotLock")
            || (part.MaterialProperty.GetPropertyType() != ShaderPropertyType.Texture && part.MaterialProperty.GetPropertyFlags().HasFlag(ShaderPropertyFlags.NonModifiableTextureData))
            || part.MaterialProperty.displayName.EndsWith(ExemptFromLockingSuffix, StringComparison.Ordinal);
        }

        private static string[] GetAttributes(MaterialProperty prop)
        {
            Shader s = (prop.targets[0] as Material).shader;
            if(s == null) return new string[0];
            int index = s.FindPropertyIndex(prop.name);
            if(index < 0) return new string[0];
            return s.GetPropertyAttributes(index);
        }

        // An animated float can arrive a hair off the keyed value, which exact compares and indexing don't survive
        private static bool IsEnumSelector(MaterialProperty prop)
        {
            if (prop.GetPropertyType() != ShaderPropertyType.Float) return false;
            foreach (string attribute in GetAttributes(prop))
            {
                foreach (string name in EnumDrawerNames)
                {
                    if (attribute.StartsWith(name, StringComparison.Ordinal)
                        && (attribute.Length == name.Length || attribute[name.Length] == '(')) return true;
                }
            }
            return false;
        }

        private static bool CopyProperty(Material material, MaterialProperty source, string targetName)
        {
            switch (source.GetPropertyType())
            {
                case ShaderPropertyType.Color:
                    material.SetColor(targetName, source.colorValue);
                    break;
                case ShaderPropertyType.Vector:
                    material.SetVector(targetName, source.vectorValue);
                    break;
                case ShaderPropertyType.Float:
                case ShaderPropertyType.Range:
                    material.SetFloat(targetName, source.floatValue);
                    break;
                case ShaderPropertyType.Int:
                    material.SetInteger(targetName, source.intValue);
                    break;
                case ShaderPropertyType.Texture:
                    material.SetTexture(targetName, source.textureValue);
                    material.SetTextureScale(targetName, new Vector2(source.textureScaleAndOffset.x, source.textureScaleAndOffset.y));
                    material.SetTextureOffset(targetName, new Vector2(source.textureScaleAndOffset.z, source.textureScaleAndOffset.w));
                    break;
                default:
                    return false;
            }

            return true;
        }
#endregion
#region Lock Managing
        [Obsolete("Use ShaderOptimizer.LockMaterials or ShaderOptimizer.UnlockMaterials instead")]
        public static bool SetLockForAllChildren(GameObject[] objects, int lockState, bool showProgressbar = false, bool showDialog = false, bool allowCancel = true)
        {
            return SetLockForAllChildrenInternal(objects, lockState, showProgressbar, showDialog, allowCancel);
        }

        [Obsolete("Use ShaderOptimizer.LockMaterials or ShaderOptimizer.UnlockMaterials instead")]
        public static bool SetLockedForAllMaterials(IEnumerable<Material> materials, int lockState, bool showProgressbar = false, bool showDialog = false, bool allowCancel = true, MaterialProperty shaderOptimizerProp = null)
        {
            return SetLockedForAllMaterialsInternal(materials, lockState, showProgressbar, showDialog, allowCancel, shaderOptimizerProp);
        }

        private static bool SetLockForAllChildrenInternal(GameObject[] objects, int lockState, bool showProgressbar = false, bool showDialog = false, bool allowCancel = true)
        {
            List<Material> materials = objects.SelectMany(o => o.GetComponentsInChildren<Renderer>(true)).SelectMany(r => r.sharedMaterials).Where(m => m != null).ToList();

            // This function should also collect material swaps referenced by animation clips (if applicable), matching the same behavior used in LockMaterialsOnUpload.OnPreprocessAvatar.
#if VRC_SDK_VRCSDK3 && !UDON
            foreach (GameObject root in objects)
            {
                if (root == null) continue;

                // Only scan for material swap animations if the selected object is the Avatar Root (preferred method).
                VRCAvatarDescriptor descriptor = root.GetComponent<VRCAvatarDescriptor>();
                if (descriptor == null) continue;

                IEnumerable<AnimationClip> clips = descriptor.baseAnimationLayers.Concat(descriptor.specialAnimationLayers).Select(l => l.animatorController).Where(a => a != null).SelectMany(a => a.animationClips).Distinct();

                foreach (AnimationClip clip in clips)
                {
                    if (clip == null) continue;

                    IEnumerable<Material> clipMaterials = AnimationUtility.GetObjectReferenceCurveBindings(clip).Where(b => b.isPPtrCurve && b.type != null && typeof(Renderer).IsAssignableFrom(b.type) && b.propertyName.StartsWith("m_Materials")).SelectMany(b => AnimationUtility.GetObjectReferenceCurve(clip, b)).Select(r => r.value as Material).Where(m => m != null);

                    materials.AddRange(clipMaterials);
                }
            }
#endif
            return SetLockedForAllMaterialsInternal(materials, lockState, showProgressbar, showDialog);
        }

        // Locked shader names generated during the current batch. Needed because the batch runs inside
        // StartAssetEditing, where the new shaders are not imported yet and so can't be loaded.
        private static readonly HashSet<string> s_lockedShaderNamesThisBatch = new HashSet<string>();

        // Cache entries whose set of users changed during the batch, so the shared-shader tag can be
        // reconciled across every material sharing them once, rather than per material.
        private static readonly HashSet<string> s_cacheEntriesTouchedThisBatch = new HashSet<string>();

        // Folder entries the batch's unlocks left without a known user, to be parked in the central cache. A copy
        // of a material in another folder can still point at one, which is looked up once for the whole batch.
        private static readonly HashSet<string> s_entriesToParkThisBatch = new HashSet<string>();
        // One scan of the material files serves every batch run from the same call, such as an upgrade that
        // unlocks materials one at a time. Files of materials unlocked since then still name their old shader.
        private static Dictionary<string, List<string>> s_materialsByShaderGuid;
        private static readonly HashSet<string> s_unlockedSinceScan = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Kept between batches. Each scan is redone once the shader or an include it inlines changes on disk.
        private static readonly Dictionary<string, IfexConditions> s_ifexConditions = new Dictionary<string, IfexConditions>();
        private static readonly Dictionary<string, TextReferences> s_textReferences = new Dictionary<string, TextReferences>();

        // Settings whose generated text matched a cached shader, keyed by the locked shader name their hash
        // would have had, so later materials in the batch with the same settings skip generating it again
        private static readonly Dictionary<string, (string directory, string shaderName)> s_textMatchesThisBatch = new Dictionary<string, (string, string)>();
        // Per root and original shader: content hash -> entry directory
        private static readonly Dictionary<string, Dictionary<string, string>> s_contentIndexThisBatch = new Dictionary<string, Dictionary<string, string>>();

        private static readonly List<Material> s_materialsToVerifyLock = new List<Material>();

        // Presets use ConsumeLockUnlockMaterialChange to suppress it's per-material logging
        // for these expected re-imports. Entries are consumed on observation.
        private static readonly HashSet<string> s_materialsChangedByLockUnlock = new HashSet<string>();
        // Returns true and consumes the entry if the given Material's re-import was triggered
        // by a Lock/Unlock rather than a user-driven change. Suppresses redundant logging.
        public static bool ConsumeLockUnlockMaterialChange(string guid)
        {
            return !string.IsNullOrEmpty(guid) && s_materialsChangedByLockUnlock.Remove(guid);
        }
        
        // Raised with the unlocked materials a lock is about to process, before asset editing starts.
        // A subscriber can still regenerate a source shader here.
        public static event Action<IReadOnlyList<Material>> BeforeLock;

        private static bool SetLockedForAllMaterialsInternal(IEnumerable<Material> materials, int lockState, bool showProgressbar = false, bool showDialog = false, bool allowCancel = true, MaterialProperty shaderOptimizerProp = null)
        {
            if (lockState == 1 && BeforeLock != null)
            {
                List<Material> unlocked = materials.Where(m => m != null && !m.IsLocked()).Distinct().ToList();
                if (unlocked.Count > 0)
                {
                    try { BeforeLock(unlocked); }
                    catch (Exception e)
                    {
                        // A failed prerequisite can leave later BeforeLock handlers uncalled.
                        Debug.LogException(e);
                        return false;
                    }
                }
            }

            // Clear stale state from previous operations
            s_applyStructsLater.Clear();
            s_lockedShaderNamesThisBatch.Clear();
            s_cacheEntriesTouchedThisBatch.Clear();
            s_entriesToParkThisBatch.Clear();
            if (s_materialsByShaderGuid == null) s_unlockedSinceScan.Clear();
            s_textMatchesThisBatch.Clear();
            s_contentIndexThisBatch.Clear();
            // Not s_materialsToVerifyLock: an earlier batch may still need it
            
            // First the shaders are created. compiling is suppressed with start asset editing.
            // Guard the whole operation by keyword-fixing or linking throws, if setup. Then
            // finally release asset editing so the AssetDatabase can't get wedged in edit
            // mode (which can freeze import until restart).
            bool assetEditingActive = false;
            AssetDatabase.StartAssetEditing();
            assetEditingActive = true;
            try
            {
                bool isLocking = lockState == 1;
                bool succeeded = true;

                // A section-locked material looks unlocked, but its shader only exists in memory. The full lock
                // has to start from the original shader.
                if (isLocking) SectionLock.RevertAll(materials.Where(m => m != null && !m.isVariant).Distinct());

                // Locking the root would bake the root's values into every variant of it
                if (isLocking)
                {
                    string[] skippedVariants = materials.Where(m => m != null && m.isVariant && !m.IsLocked() && !m.shader.IsBroken() && IsShaderUsingThryOptimizer(m.shader))
                        .Distinct().Select(m => m.name).ToArray();
                    if (skippedVariants.Length > 0)
                    {
                        succeeded = false;
                        ThryLogger.LogErr($"Material variants can't be locked, so these were skipped: {string.Join(", ", skippedVariants)}. Clear their Parent to lock them.");
                    }
                }

                // Get cleaned material list
                Material[] materialsToChangeLock = materials.Where(m => m != null && !(isLocking && m.isVariant))
                    .Select(m => m.GetRoot()) // Material variants can't have their shader changed
                    .Where(m => !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(m))
                        && m.IsLocked() != isLocking // only select materials that are being changed
                        && (!isLocking || !m.shader.IsBroken() && IsShaderUsingThryOptimizer(m.shader))) // select materials with compatible shaders for locking
                    .Distinct().ToArray();
                
                if(isLocking) foreach(var material in materialsToChangeLock) Thry.ThryEditor.MaskLevelsData.PrepareForLock(material);

                foreach (Material m in materialsToChangeLock)
                {
                    s_materialsChangedByLockUnlock.Add(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(m)));
                }

                // Make sure keywords are set correctly for materials to be locked. If unlocking, do this after the shaders are unlocked
                if (isLocking && Config.Instance.fixKeywordsWhenLocking)
                    ShaderEditor.FixKeywords(materialsToChangeLock);
                // Texture keywords only follow the textures, so they are fixed whatever the option says
                if (isLocking)
                    foreach (Material m in materialsToChangeLock) TextureKeywords.Sync(m);

                int i = 0;
                float length = materialsToChangeLock.Length;

                //show popup dialog if defined
                if (showDialog && length > 0)
                {
                    if (EditorUtility.DisplayDialog("Locking Materials", EditorLocale.editor.Get("auto_lock_dialog").ReplaceVariables(length), "More Information", "OK"))
                    {
                        Application.OpenURL("https://www.poiyomi.com/general/locking#shader-locking");
                    }
                    PersistentData.Set("ShowLockInDialog", false);
                }

                Object[] prevTargets = Selection.objects;
                if (ShaderEditor.Active != null)
                {
                    Selection.objects = new Object[0];
                }

                //Create shader assets
                foreach (Material m in materialsToChangeLock)
                {
                    //do progress bar
                    if (showProgressbar)
                    {
                        if (allowCancel)
                        {
                            if (EditorUtility.DisplayCancelableProgressBar(isLocking ? "Locking Materials" : "Unlocking Materials", m.name, i / length))
                            {
                                succeeded = false;
                                break;
                            }
                        }
                        else
                        {
                            EditorUtility.DisplayProgressBar(isLocking ? "Locking Materials" : "Unlocking Materials", m.name, i / length);
                        }
                    }
                    //create the assets
                    try
                    {
                        if (isLocking)
                        {
                            MaterialProperty[] materialProps = MaterialEditor.GetMaterialProperties(new Object[] { m });
                            string hash = MaterialToShaderPropertyHash(m, materialProps);
                            string root = LockedShaderCache.GetRoot(m);
                            string lockedShaderName = LockedShaderCache.GetLockedShaderName(root, m.shader.name, hash);
                            string entryDirectory = LockedShaderCache.GetEntryDirectory(root, m.shader.name, hash);
                            if (s_textMatchesThisBatch.TryGetValue(lockedShaderName, out var textMatch))
                            {
                                lockedShaderName = textMatch.shaderName;
                                entryDirectory = textMatch.directory;
                            }

                            // Four ways to get the shader, cheapest first:
                            //  1. one generated earlier in this same batch. We are inside
                            //     StartAssetEditing, so Shader.Find cannot see it yet and we track it.
                            //  2. one already in the cache, possibly from a previous session.
                            //  3. one this folder's materials left in the cache when they were unlocked,
                            //     moved back beside them.
                            //  4. generate it.
                            Shader unused;
                            bool exists = s_lockedShaderNamesThisBatch.Contains(lockedShaderName) || LockedShaderCache.TryGetCachedShader(entryDirectory, m.shader, out unused);
                            if (!exists && LockedShaderCache.TryRestoreParkedEntry(entryDirectory, m.shader, lockedShaderName))
                            {
                                // Not imported at its new path until the batch's refresh
                                s_lockedShaderNamesThisBatch.Add(lockedShaderName);
                                exists = true;
                            }

                            // The sidecar records which textures got stripped. Without it there is no way
                            // to know what to strip off this material, and the orphan sweep in
                            // LockApplyShader would then delete those textures without saving them for
                            // restore. Regenerating is cheap next to losing a texture assignment.
                            LockedShaderCache.EntryInfo entry = exists ? LockedShaderCache.ReadEntry(entryDirectory) : null;

                            if (entry != null)
                            {
                                // Keywords are recorded and then disabled in LockApplyShader, once the
                                // OriginalKeywords tag has been written. Stripping them here would save an
                                // empty tag and leave unlock nothing to restore.
                                s_applyStructsLater[m] = BuildReuseApplyStruct(m, materialProps, entryDirectory);
                            }
                            // Create new locked shader
                            else
                            {
                                // A failed generate must not register this material as a user of a shader
                                // that does not exist, or a same-hash sibling later in the batch would try
                                // to reuse it. The catch below reports the error and aborts the batch.
                                // Lock can hand back a cached shader whose generated text is identical
                                if (!Lock(m, materialProps, hash, out entryDirectory, out lockedShaderName, applyShaderLater: true))
                                    throw new InvalidOperationException($"The locked shader for \"{m.name}\" could not be generated.");
                                s_lockedShaderNamesThisBatch.Add(lockedShaderName);
                            }
                        }
                        else if (!isLocking)
                        {
                            var result = Unlock(m, shaderOptimizerProp);
                            if (result == UnlockSuccess.success) ThryLogger.LogDetail($"Successfully unlocked material \"{m.name}\".");
                            else
                            {
                                succeeded = false;
                                ThryLogger.LogErr($"Could not unlock {m.name} ({result}).");
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        Debug.Log(e);
                        string position = e.StackTrace.Split('\n').FirstOrDefault(l => l.Contains("ThryEditor"));
                        if (position != null)
                        {
                            position = position.Split(new string[] { "ThryEditor" }, StringSplitOptions.None).LastOrDefault();
                            ThryLogger.LogErr("Could not un-/lock material " + m.name + " | Error thrown at " + position + "\n" + e.StackTrace);
                        }
                        else
                        {
                            ThryLogger.LogErr("Could not un-/lock material " + m.name + "\n" + e.StackTrace);
                        }
                        EditorUtility.ClearProgressBar();
                        AssetDatabase.StopAssetEditing();
                        assetEditingActive = false;
                        ParkUnusedFolderEntries();
                        LockedShaderCache.PruneEmptyFolders();
                        return false;
                    }
                    i++;
                }

                EditorUtility.ClearProgressBar();

                // In case any keywords were messed up in the material following unlock, fix them now
                if (!isLocking && Config.Instance.fixKeywordsWhenLocking)
                    ShaderEditor.FixKeywords(materialsToChangeLock);
                if (!isLocking)
                    foreach (Material m in materialsToChangeLock) TextureKeywords.Sync(m);

                if (!isLocking)
                {
                    foreach (Material m in materialsToChangeLock) GlobalLinker.ApplyAllLinksToMaterial(m);
                }
                
                AssetDatabase.StopAssetEditing();
                assetEditingActive = false;
                // Moves assets, so not inside asset editing
                ParkUnusedFolderEntries();
                LockedShaderCache.PruneEmptyFolders();
                //unity now compiles all the shaders

                //now all new shaders are applied. this has to happen after unity compiled the shaders
                if (isLocking)
                {
                    AssetDatabase.Refresh();
                    // Apply only the processed prefix when the user cancelled.
                    succeeded &= ApplyPreparedLocks(materialsToChangeLock.Take(i));
                    if (s_materialsToVerifyLock.Count > 0)
                    {
                        EditorApplication.update -= VerifyLockedShaders;
                        EditorApplication.update += VerifyLockedShaders;
                    }
                }
                AssetDatabase.Refresh();

                // The GC decides what is referenced from the import database, i.e. the materials as they
                // are on disk. The ones just locked still point at their original shader there until the
                // deferred save lands, so their new cache entries look unreferenced. Protect everything
                // this batch touched, and when a save is queued anyway, run the GC after it instead.
                HashSet<string> entriesToProtect = new HashSet<string>(s_cacheEntriesTouchedThisBatch);

                // Bring every material sharing a touched shader back in sync with who actually uses it.
                ReconcileSharedShaderTags();

                // Make sure things get saved after a cycle. This prevents thumbnails from getting stuck
                if(Config.Instance.saveAfterLockUnlock)
                {
                    s_cacheEntriesProtectedUntilSave.UnionWith(entriesToProtect);
                    s_collectCacheGarbageAfterSave = true;
                    EditorApplication.update -= QueueSaveAfterLockUnlock;
                    EditorApplication.update += QueueSaveAfterLockUnlock;
                }
                else
                {
                    // Unlocking no longer deletes the shader it leaves behind, so trim the cache once it
                    // outgrows its budget. Deletes assets, so it has to run after StopAssetEditing.
                    LockedShaderCache.CollectGarbageIfOverBudget(entriesToProtect);
                }

                if (ShaderEditor.Active != null)
                {
                    Selection.objects = prevTargets;

                    // Clearing and restoring the selection above was meant to make the Inspector drop and
                    // rebuild its editors, the way deselecting and re-selecting by hand does. Unity defers
                    // selection changes to the end of the frame though, so doing both within one call
                    // stack nets to no change and no rebuild happens. Ask the tracker directly instead,
                    // on a later tick so it does not run inside the GUI pass that triggered the lock.
                    EditorApplication.update -= QueueInspectorRebuild;
                    EditorApplication.update += QueueInspectorRebuild;
                }

                return succeeded;
            }
            finally
            {
                // If we bail before the mid-method StopAssetEditing, release it and clear the progress bar
                // so that the Editor doesn't stay wedged.
                if (assetEditingActive)
                {
                    AssetDatabase.StopAssetEditing();
                    assetEditingActive = false;
                }
                EditorUtility.ClearProgressBar();
            }
        }

        /// <summary>
        /// Rewrites TAG_ALL_MATERIALS_GUIDS_USING_THIS_LOCKED_SHADER on every material sharing a cache
        /// entry whose users changed during this batch.
        ///
        /// A material only knows about the others it shares a locked shader with through this tag, and
        /// that list goes stale in both directions: a material joining an entry is absent from the tags
        /// of the ones already there, and one that unlocks stays listed on the rest. The cache sidecar is
        /// the authority on who actually uses an entry, so the tags are rebuilt from it.
        /// </summary>
        static void ReconcileSharedShaderTags()
        {
            foreach (string entryDirectory in s_cacheEntriesTouchedThisBatch)
            {
                LockedShaderCache.EntryInfo info = LockedShaderCache.ReadEntry(entryDirectory);
                if (info == null) continue;

                string tag = string.Join(",", info.UserGuids.ToArray());
                foreach (string guid in info.UserGuids)
                {
                    Material sibling = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
                    // A material that has since been unlocked or deleted is not a user any more; the
                    // sidecar catches up the next time it is locked.
                    if (sibling != null && sibling.IsLocked())
                        sibling.SetOverrideTag(TAG_ALL_MATERIALS_GUIDS_USING_THIS_LOCKED_SHADER, tag);
                }
            }
            s_cacheEntriesTouchedThisBatch.Clear();
        }

        // Rebuilds the Inspector's editors, which is what actually makes the UI interactive again after a
        // lock or unlock. The material's shader changed underneath an editor that is mid-GUI-pass, and
        // nothing short of recreating that editor recovers it - which is why deselecting and res-electing
        // by hand works. Runs a tick later so it never fires inside the GUI pass that started the lock.
        static void QueueInspectorRebuild()
        {
            EditorApplication.update -= QueueInspectorRebuild;
            ActiveEditorTracker.sharedTracker.ForceRebuild();
        }

        // This is just a wrapper so that it waits a cycle before saving
        static void QueueSaveAfterLockUnlock()
        {
            EditorApplication.update -= QueueSaveAfterLockUnlock;
            EditorApplication.update -= SaveAfterLockUnlock;
            EditorApplication.update += SaveAfterLockUnlock;
        }

        static void SaveAfterLockUnlock()
        {
            if (ShaderUtil.anythingCompiling)
                return;

            EditorApplication.update -= SaveAfterLockUnlock;
            AssetDatabase.SaveAssets();

            // Now that the materials are on disk with their new shaders, the import database reflects
            // what they reference and the cache can be trimmed safely.
            if (s_collectCacheGarbageAfterSave)
            {
                s_collectCacheGarbageAfterSave = false;
                LockedShaderCache.CollectGarbageIfOverBudget(s_cacheEntriesProtectedUntilSave);
                s_cacheEntriesProtectedUntilSave.Clear();
            }
        }

        // Cache entries created or joined by a batch whose materials have not been saved yet. See the
        // comment above the GC call in SetLockedForAllMaterialsInternal.
        private static readonly HashSet<string> s_cacheEntriesProtectedUntilSave = new HashSet<string>();
        private static bool s_collectCacheGarbageAfterSave = false;

        static void VerifyLockedShaders()
        {
            if (ShaderUtil.anythingCompiling) return;

            EditorApplication.update -= VerifyLockedShaders;

            foreach (Material m in s_materialsToVerifyLock)
            {
                if (m == null || m.shader == null) continue;
                if (ShaderUtil.ShaderHasError(m.shader)) ThryLogger.LogErr($"Locked material \"{m.name}\" produced a compilation error! Refer to the Console to see what areas need to be checked. If this was thrown on an official release, please report a bug!");
                else ThryLogger.LogDetail($"Successfully locked material \"{m.name}\".");
            }
            s_materialsToVerifyLock.Clear();
        }
        // Round-trip formatting. Baked constants are written with up to 20 decimals, while the default
        // Color/Vector4.ToString() only emit 2-3, so anything coarser would let two materials that
        // generate *different* source hash the same and wrongly share a locked shader.
        static void AppendNumber(StringBuilder sb, float value)
        {
            sb.Append(value.ToString("R", CultureInfo.InvariantCulture)).Append(',');
        }

        static void AppendVector(StringBuilder sb, Vector4 value)
        {
            AppendNumber(sb, value.x);
            AppendNumber(sb, value.y);
            AppendNumber(sb, value.z);
            AppendNumber(sb, value.w);
        }

        /// <summary>
        /// Identity of everything that affects the source would generate for this
        /// material. Two materials sharing a hash must produce byte-identical shader code, because
        /// LockedShaderCache hands them the same shader asset - across sessions, not just
        /// within one lock batch. Anything the generator reads has to be represented here.
        /// </summary>
        static string MaterialToShaderPropertyHash(Material m, MaterialProperty[] props)
        {
            StringBuilder stringBuilder = new StringBuilder(m.shader.name);

            // The generated source is a transform of the original shader's text, so a changed shader
            // (a Poiyomi update, an edited variant) must not resolve to a shader cached from the old
            // source. The optimizer's own version matters for the same reason.
            stringBuilder.Append('|').Append(AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(m.shader)).ToString());
            stringBuilder.Append('|').Append((string)Config.Instance.Version);
            // Invalidate shaders generated before explicit texture samplers followed renaming.
            stringBuilder.Append("|texture-sampler-renaming:1");
            // Invalidate shaders generated before animated enums were rounded.
            stringBuilder.Append("|animated-enum-rounding:1");
            // Invalidate shaders generated before vectors were baked at their declared size.
            stringBuilder.Append("|declared-vector-size:1");
            // Colors bake differently in gamma and linear space
            stringBuilder.Append("|cs:").Append(PlayerSettings.colorSpace.ToString());

            // Keywords drive both the #define block and which #ifdef branches survive. FixKeywords
            // usually derives them from property values, but that is user-configurable, so they cannot
            // be assumed to follow from the values alone.
            string[] keywords = m.shaderKeywords.Where(k => !string.IsNullOrEmpty(k)).ToArray();
            Array.Sort(keywords, StringComparer.Ordinal);
            stringBuilder.Append("|kw:").Append(string.Join(" ", keywords));

            // GrabPass names are read from override tags and substituted into the code. There is no API
            // to enumerate a material's tags, so probe the same indices Lock could reach; shaders in
            // practice declare one or two grab passes.
            for (int grabPass = 0; grabPass < 8; grabPass++)
            {
                stringBuilder.Append('|').Append(m.GetTag("GrabPass" + grabPass, false, string.Empty));
            }

            // //ifex can test the render queue, which is not a property (Poiyomi drops its ShadowCaster pass
            // above 3000). Only the results go in, so queues on the same side of every threshold still share
            // a shader. Shaders without such a condition keep their old hashes.
            IfexConditions ifexConditions = GetIfexConditions(AssetDatabase.GetAssetPath(m.shader));

            // The dependency hash above misses the includes Lock inlines. Shaders outlive unlocking in the
            // cache, so an edited include must not resolve to one generated from its old contents.
            stringBuilder.Append("|src:").Append(ifexConditions.Files.ContentHash);

            if (ifexConditions.RenderQueue.Length > 0)
            {
                stringBuilder.Append("|rq:");
                foreach (string condition in ifexConditions.RenderQueue)
                    stringBuilder.Append(DefineableCondition.ParseForLock(condition, m).Test() ? '1' : '0');
            }

            // Values the generated text can't contain (stencil and blend state, inspector state, DoNotLock
            // values outside //ifex) don't change the shader, so they must not split the cache
            TextReferences textReferences = GetTextReferences(m.shader);
            if (!textReferences.CoversAll) stringBuilder.Append("|text-references:1");

            List<string> animatedProperties = new List<string>();

            // Properties are passed in rather than fetched here: the caller already has them, and on a
            // shader this size a second GetMaterialProperties call means allocating several thousand
            // MaterialProperty objects again for every material being locked.
            foreach (MaterialProperty prop in props)
            {
                if (prop == null) continue;
                string propName = prop.name;

                if (PropertiesToSkipInMaterialEquallityComparission.Contains(propName)) continue;

                string isAnimated = GetAnimatedTag(m, propName);

                // Renaming rewrites the Properties block too, so animated properties always count
                if (isAnimated != "1" && isAnimated != "2" && !textReferences.CanChangeText(prop, ifexConditions)) continue;

                stringBuilder.Append('|').Append(propName).Append(':');

                if (isAnimated == "1")
                {
                    stringBuilder.Append(isAnimated);
                    AppendAnimatedTextureAssigned(stringBuilder, m, prop);
                    animatedProperties.Add(propName);
                }
                else if (isAnimated == "2")
                {
                    // Renamed properties put the suffix into the generated code, so materials only
                    // share a shader when the suffix matches too. It defaults to the material name but
                    // can be overridden by the thry_rename_suffix tag, so read the resolved value.
                    stringBuilder.Append("ren:").Append(GetRenamedPropertySuffix(m));
                    AppendAnimatedTextureAssigned(stringBuilder, m, prop);
                    animatedProperties.Add(propName);
                }
                else
                {
                    switch (prop.GetPropertyType())
                    {
                        case ShaderPropertyType.Color:
                            Color color = m.GetColor(propName);
                            AppendVector(stringBuilder, new Vector4(color.r, color.g, color.b, color.a));
                            break;
                        case ShaderPropertyType.Vector:
                            AppendVector(stringBuilder, m.GetVector(propName));
                            break;
                        case ShaderPropertyType.Range:
                        case ShaderPropertyType.Float:
                            AppendNumber(stringBuilder, ToShaderFloat(prop, m.GetFloat(propName)));
                            break;
                        case ShaderPropertyType.Int:
                            stringBuilder.Append(m.GetInteger(propName)
                                .ToString(CultureInfo.InvariantCulture));
                            break;
                        case ShaderPropertyType.Texture:
                            Texture t = m.GetTexture(propName);
                            Vector4 texelSize = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
                            if (t != null)
                                texelSize = new Vector4(1.0f / t.width, 1.0f / t.height, t.width, t.height);

                            // Whether a texture is assigned decides if PROP_<NAME> gets defined, and
                            // that in turn decides whether the sampler is even declared. Record it
                            // explicitly: a null texture and a 1x1 texture share a (1,1,1,1) texel size
                            // and would otherwise be indistinguishable here.
                            stringBuilder.Append(t != null ? "tex" : "notex");

                            Vector2 offset = m.GetTextureOffset(propName);
                            Vector2 scale = m.GetTextureScale(propName);
                            AppendVector(stringBuilder, new Vector4(scale.x, scale.y, offset.x, offset.y));

                            // Include texel size since the Optimizer bakes _<Tex>_TexelSize in as a
                            // constant. Therefore, two materials with different-resolution textures
                            // must NOT share a locked shader even when their scale/offset match.
                            // Otherwise, all but the first get a wrong baked texel size.
                            AppendVector(stringBuilder, texelSize);
                            break;
                    }
                }
            }

            // //ifex still reads animated values, so hash those results
            SortedSet<string> animatedConditions = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string propName in animatedProperties)
            {
                if (ifexConditions.ByIdentifier.TryGetValue(propName, out List<string> conditions))
                    animatedConditions.UnionWith(conditions);
            }
            if (animatedConditions.Count > 0)
            {
                stringBuilder.Append("|animifex:");
                foreach (string condition in animatedConditions)
                    stringBuilder.Append(DefineableCondition.ParseForLock(condition, m).Test() ? '1' : '0');
            }

            // https://forum.unity.com/threads/hash-function-for-game.452779/
            // UTF8 rather than ASCII: property names and material names can carry non-ASCII characters,
            // which ASCII encoding silently folds to '?' and would collide.
            byte[] bytes = Encoding.UTF8.GetBytes(stringBuilder.ToString());
            using (var sha = new MD5CryptoServiceProvider())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLower();
        }

        // Unity hands a [Gamma] float to the shader converted to linear
        static float ToShaderFloat(MaterialProperty prop, float value)
        {
            if (PlayerSettings.colorSpace == ColorSpace.Linear && prop.GetPropertyFlags().HasFlag(ShaderPropertyFlags.Gamma))
                return Mathf.GammaToLinearSpace(value);
            return value;
        }

        // Lock defines PROP_<NAME> even for animated textures
        static void AppendAnimatedTextureAssigned(StringBuilder sb, Material m, MaterialProperty prop)
        {
            if (prop.GetPropertyType() != ShaderPropertyType.Texture) return;
            sb.Append(m.GetTexture(prop.name) != null ? "tex" : "notex");
        }

        // The write time and size of every file a scan read
        class ScannedFiles
        {
            readonly List<(string path, long time, long length)> _files = new List<(string, long, long)>();

            public ScannedFiles(IEnumerable<string> paths)
            {
                foreach (string path in paths) _files.Add(Stamp(path));
            }

            public bool Unchanged()
            {
                foreach (var file in _files)
                    if (Stamp(file.path) != file) return false;
                return true;
            }

            string _contentHash;

            /// <summary>
            /// Hash of what the files hold, independent of where they are. Read once per scan, which is
            /// redone whenever one of the files changes, so it never describes older contents.
            /// </summary>
            public string ContentHash
            {
                get
                {
                    if (_contentHash != null) return _contentHash;
                    List<string> fileHashes = new List<string>(_files.Count);
                    using (var md5 = new MD5CryptoServiceProvider())
                    {
                        foreach (var file in _files)
                        {
                            try
                            {
                                fileHashes.Add(File.Exists(file.path) ? BitConverter.ToString(md5.ComputeHash(File.ReadAllBytes(file.path))) : "missing");
                            }
                            catch (IOException)
                            {
                                fileHashes.Add("unreadable");
                            }
                        }
                        fileHashes.Sort(StringComparer.Ordinal);
                        _contentHash = BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(string.Join("|", fileHashes)))).Replace("-", "").ToLowerInvariant();
                    }
                    return _contentHash;
                }
            }

            static (string, long, long) Stamp(string path)
            {
                if (!File.Exists(path)) return (path, 0, -1);
                FileInfo info = new FileInfo(path);
                return (path, info.LastWriteTimeUtc.Ticks, info.Length);
            }
        }

        class IfexConditions
        {
            public string[] RenderQueue;
            public Dictionary<string, List<string>> ByIdentifier = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            public ScannedFiles Files;
        }

        static readonly Regex s_ifexIdentifierRegex = new Regex(@"[A-Za-z_][A-Za-z0-9_]*", RegexOptions.Compiled);

        static IfexConditions GetIfexConditions(string shaderPath)
        {
            if (s_ifexConditions.TryGetValue(shaderPath, out IfexConditions cached) && cached.Files.Unchanged()) return cached;

            SortedSet<string> conditions = new SortedSet<string>(StringComparer.Ordinal);
            HashSet<string> visited = new HashSet<string>();
            CollectIfexConditions(shaderPath, conditions, visited);

            IfexConditions result = new IfexConditions { Files = new ScannedFiles(visited) };
            List<string> renderQueueConditions = new List<string>();
            foreach (string condition in conditions)
            {
                // DefineableCondition matches RenderQueue in any case.
                if (condition.IndexOf("RenderQueue", StringComparison.OrdinalIgnoreCase) >= 0)
                    renderQueueConditions.Add(condition);

                foreach (Match identifier in s_ifexIdentifierRegex.Matches(condition))
                {
                    if (!result.ByIdentifier.TryGetValue(identifier.Value, out List<string> list))
                    {
                        list = new List<string>();
                        result.ByIdentifier[identifier.Value] = list;
                    }
                    list.Add(condition);
                }
            }
            result.RenderQueue = renderQueueConditions.ToArray();

            s_ifexConditions[shaderPath] = result;
            return result;
        }

        // Reads the files Lock reads: the shader and every include it inlines. Conditions count whether or
        // not their block is reachable. An extra one can only split the cache, a missed one merges shaders
        // that differ.
        static void CollectIfexConditions(string filePath, SortedSet<string> conditions, HashSet<string> visited)
        {
            if (!visited.Add(filePath) || !File.Exists(filePath)) return;

            foreach (string line in File.ReadLines(filePath))
            {
                string lineParsed = line.TrimStart();
                if (lineParsed.StartsWith("//ifex", StringComparison.Ordinal))
                {
                    conditions.Add(lineParsed.Substring(6));
                }
                else if (lineParsed.StartsWith("#include", StringComparison.Ordinal))
                {
                    int firstQuotation = lineParsed.IndexOf('\"');
                    int lastQuotation = firstQuotation < 0 ? -1 : lineParsed.IndexOf('\"', firstQuotation + 1);
                    if (lastQuotation < 0) continue;
                    string includeFullpath = GetInlinedIncludePath(lineParsed.Substring(firstQuotation + 1, lastQuotation - firstQuotation - 1), filePath);
                    if (includeFullpath != null) CollectIfexConditions(includeFullpath, conditions, visited);
                }
            }
        }

        // The names Lock can write a value for: tokens in code, in //ifex lines and in the Cull and ColorMask
        // lines it bakes. Other ShaderLab state keeps its [_Property] references, and the Properties block
        // only declares names, so neither is read here.
        class TextReferences
        {
            // //KSOEvaluateMacro can paste names together at lock time, and an unreadable file hides its
            // names, so then every value counts
            public bool CoversAll;
            public readonly HashSet<string> Identifiers = new HashSet<string>(StringComparer.Ordinal);
            public readonly HashSet<string> Exempt = new HashSet<string>(StringComparer.Ordinal);
            public ScannedFiles Files;

            public bool CanChangeText(MaterialProperty prop, IfexConditions ifexConditions)
            {
                string name = prop.name;
                // Textures always count: an assigned one keeps a PROP_<NAME> define that is matched by substring
                if (CoversAll || prop.GetPropertyType() == ShaderPropertyType.Texture || ifexConditions.ByIdentifier.ContainsKey(name)) return true;
                if (Exempt.Contains(name)) return false;
                return Identifiers.Contains(name)
                    || name == DisabledLightModesPropertyName || name == TessellationMaxFactorPropertyName
                    || name.StartsWith(GeometryShaderEnabledPropertyName, StringComparison.Ordinal)
                    || name.StartsWith(TessellationEnabledPropertyName, StringComparison.Ordinal);
            }
        }

        static readonly Regex s_shaderLabPropertyReferenceRegex = new Regex(@"\[\s*[A-Za-z_][A-Za-z0-9_]*\s*\]", RegexOptions.Compiled);

        static TextReferences GetTextReferences(Shader shader)
        {
            string shaderPath = AssetDatabase.GetAssetPath(shader);
            if (s_textReferences.TryGetValue(shaderPath, out TextReferences cached) && cached.Files.Unchanged()) return cached;

            TextReferences result = new TextReferences();
            HashSet<string> visited = new HashSet<string>();
            CollectTextReferences(shaderPath, result, visited, false);
            result.Files = new ScannedFiles(visited);
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                if (shader.GetPropertyDescription(i).EndsWith(ExemptFromLockingSuffix, StringComparison.Ordinal)
                    || (shader.GetPropertyType(i) != ShaderPropertyType.Texture && shader.GetPropertyFlags(i).HasFlag(ShaderPropertyFlags.NonModifiableTextureData))
                    || shader.GetPropertyAttributes(i).Contains("DoNotLock"))
                    result.Exempt.Add(shader.GetPropertyName(i));
            }

            s_textReferences[shaderPath] = result;
            return result;
        }

        static void CollectTextReferences(string filePath, TextReferences result, HashSet<string> visited, bool isInclude)
        {
            if (!visited.Add(filePath)) return;
            if (!File.Exists(filePath))
            {
                result.CoversAll = true;
                return;
            }

            bool inCode = isInclude;
            bool inProperties = false, propertiesOpened = false, inString = false;
            int propertiesDepth = 0;
            foreach (string line in File.ReadLines(filePath))
            {
                string lineParsed = line.TrimStart();
                if (!inString && lineParsed.StartsWith("//", StringComparison.Ordinal))
                {
                    if (lineParsed.StartsWith("//KSOEvaluateMacro", StringComparison.Ordinal)) result.CoversAll = true;
                    else if (lineParsed.StartsWith("//ifex", StringComparison.Ordinal)) AddIdentifiers(lineParsed, result);
                    continue;
                }
                if (inProperties)
                {
                    int change = BraceDepthChange(lineParsed, ref inString);
                    if (change > 0) propertiesOpened = true;
                    propertiesDepth += change;
                    if (propertiesOpened && propertiesDepth <= 0) inProperties = false;
                    continue;
                }
                if (!inCode)
                {
                    if (lineParsed.StartsWith("CGINCLUDE", StringComparison.Ordinal) || lineParsed.StartsWith("HLSLINCLUDE", StringComparison.Ordinal)
                        || IndexOfBlockStart(lineParsed, CodeBlockStart) >= 0)
                    {
                        inCode = true;
                    }
                    else if (lineParsed.StartsWith("Properties", StringComparison.Ordinal) && (lineParsed.Length == 10 || !char.IsLetterOrDigit(lineParsed[10])))
                    {
                        inProperties = true;
                        propertiesDepth = BraceDepthChange(lineParsed, ref inString);
                        propertiesOpened = propertiesDepth > 0;
                    }
                    else if (lineParsed.StartsWith("Cull", StringComparison.OrdinalIgnoreCase) || lineParsed.StartsWith("ColorMask", StringComparison.Ordinal))
                    {
                        AddIdentifiers(lineParsed, result);
                    }
                    else
                    {
                        AddIdentifiers(s_shaderLabPropertyReferenceRegex.Replace(lineParsed, " "), result);
                    }
                    continue;
                }
                if (!isInclude && (lineParsed.StartsWith("ENDCG", StringComparison.Ordinal) || lineParsed.StartsWith("ENDHLSL", StringComparison.Ordinal)))
                {
                    inCode = false;
                    continue;
                }
                if (lineParsed.StartsWith("#include", StringComparison.Ordinal))
                {
                    int firstQuotation = lineParsed.IndexOf('\"');
                    int lastQuotation = firstQuotation < 0 ? -1 : lineParsed.IndexOf('\"', firstQuotation + 1);
                    if (lastQuotation > 0)
                    {
                        string includeFullpath = GetInlinedIncludePath(lineParsed.Substring(firstQuotation + 1, lastQuotation - firstQuotation - 1), filePath);
                        if (includeFullpath != null) CollectTextReferences(includeFullpath, result, visited, true);
                    }
                }
                AddIdentifiers(lineParsed, result);
            }
        }

        static void AddIdentifiers(string text, TextReferences result)
        {
            foreach (Match identifier in s_ifexIdentifierRegex.Matches(text))
                result.Identifiers.Add(identifier.Value);
        }

        // Braces inside quoted strings (display names, tooltips) don't count. A display name can run over
        // several lines, so the string state carries over.
        static int BraceDepthChange(string line, ref bool inString)
        {
            int depth = 0;
            foreach (char c in line)
            {
                if (c == '"') inString = !inString;
                else if (!inString && c == '{') depth++;
                else if (!inString && c == '}') depth--;
            }
            return depth;
        }
#endregion
#region Locking
        /// <summary>
        /// Collects the properties marked for animation-with-renaming (animated tag "2").
        ///
        /// This must always be built from the material actually being locked. Values of animated
        /// properties are deliberately not part of the shader hash, since they are never baked into the
        /// code, so two materials can legitimately share a locked shader while holding different values
        /// here. Inheriting these lists from whichever material generated the shader would make
        /// LockApplyShader copy that material's values onto this one.
        /// </summary>
        private static void CollectRenamedProperties(Material material, MaterialProperty[] props, string animPropertySuffix,
            out List<RenamingProperty> toRename, out List<RenamingProperty> toDuplicate)
        {
            toRename = new List<RenamingProperty>();
            toDuplicate = new List<RenamingProperty>();

            foreach (MaterialProperty prop in props)
            {
                if (prop == null) continue;
                if (prop.name.EndsWith(AnimatedPropertySuffix, StringComparison.Ordinal)) continue;

                if (material.GetTag(prop.name + AnimatedTagSuffix, false, "") != "2") continue;

                // this property might be animated, but we're not allowed to rename it. this will break things.
                if (!CanRename(prop.name)) continue;

                if (IllegalPropertyRenames.Contains(prop.name))
                    toDuplicate.Add(new RenamingProperty(prop, prop.name, prop.name + "_" + animPropertySuffix));
                else
                    toRename.Add(new RenamingProperty(prop, prop.name, prop.name + "_" + animPropertySuffix));

                if (prop.GetPropertyType() == ShaderPropertyType.Texture)
                {
                    // UNITY_DECLARE_TEX2D builds this name via token pasting. Explicit Sample/
                    // SampleGrad calls must reference the same sampler after the texture is renamed.
                    toRename.Add(new RenamingProperty(prop, "sampler" + prop.name, "sampler" + prop.name + "_" + animPropertySuffix));
                    toRename.Add(new RenamingProperty(prop, prop.name + "_ST", prop.name + "_" + animPropertySuffix + "_ST"));
                    toRename.Add(new RenamingProperty(prop, prop.name + "_TexelSize", prop.name + "_" + animPropertySuffix + "_TexelSize"));
                }
            }
        }

        /// <summary>
        /// Builds the apply-time metadata for a material that is reusing an already-generated locked
        /// shader. Everything here is derived from the material and the cache entry's sidecar, so no
        /// shader source is parsed - which is the entire point of the cache.
        /// </summary>
        private static ApplyStruct BuildReuseApplyStruct(Material material, MaterialProperty[] props, string entryDirectory)
        {
            ApplyStruct applyStruct = new ApplyStruct();
            applyStruct.material = material;
            applyStruct.shader = material.shader;
            applyStruct.newShaderPath = LockedShaderCache.GetShaderPath(entryDirectory, material.shader);
            applyStruct.animPropertySuffix = GetRenamedPropertySuffix(material);

            List<RenamingProperty> toRename;
            List<RenamingProperty> toDuplicate;
            CollectRenamedProperties(material, props, applyStruct.animPropertySuffix, out toRename, out toDuplicate);
            applyStruct.animatedPropsToRename = toRename;
            applyStruct.animatedPropsToDuplicate = toDuplicate;

            LockedShaderCache.EntryInfo info = LockedShaderCache.ReadEntry(entryDirectory);
            applyStruct.stripTextures = info != null ? info.StrippedTextures : new List<string>();

            return applyStruct;
        }
        private static bool Lock(Material material, MaterialProperty[] props, string hash, out string usedEntryDirectory, out string usedShaderName, bool applyShaderLater = false)
        {
            string root = LockedShaderCache.GetRoot(material);
            usedEntryDirectory = LockedShaderCache.GetEntryDirectory(root, material.shader.name, hash);
            usedShaderName = LockedShaderCache.GetLockedShaderName(root, material.shader.name, hash);
            RenderPipeline pipeline = GetActiveRenderPipeline();
            if (pipeline == RenderPipeline.Other)
            {
                ThryLogger.LogErr("Locking is not supported for this render pipeline. Please use the built-in pipeline or URP.");
                return false;
            }
            // File filepaths and names
            Shader shader = material.shader;
            string shaderFilePath = AssetDatabase.GetAssetPath(shader);
            
            // Named and filed by content hash rather than by material, so any material in the same folder that
            // optimizes to the same code reuses this shader instead of compiling its own copy. See LockedShaderCache.
            string newShaderName = usedShaderName;

            string shaderOptimizerButtonDrawerName = "[ThryShaderOptimizerLockButton]";
            
            // Kept without a trailing slash so it matches the form the cache hands back everywhere else;
            // the file-writing loop below appends the separator itself.
            string entryDirectory = usedEntryDirectory;
            string newShaderDirectory = entryDirectory + "/";
            if (root == LockedShaderCache.CacheRoot) LockedShaderCache.EnsureCacheRoot();

            // suffix for animated properties when renaming is enabled
            string animPropertySuffix = GetRenamedPropertySuffix(material);

            // Get collection of all properties to replace
            // Simultaneously build a string of #defines for each CGPROGRAM
            List<(string name,string value)> defines = new List<(string,string)>();
            // Append all keywords active on the material
            foreach (string keyword in material.shaderKeywords)
            {
                if (keyword == "") continue; // idk why but null keywords exist if _ keyword is used and not removed by the editor at some point
                defines.Add((keyword,""));
            }

            KeywordsUsedByPragmas.Clear();

            List<PropertyData> constantProps = new List<PropertyData>();
            List<PropertyData> roundedProps = new List<PropertyData>();
            List<RenamingProperty> animatedPropsToRename;
            List<RenamingProperty> animatedPropsToDuplicate;
            CollectRenamedProperties(material, props, animPropertySuffix, out animatedPropsToRename, out animatedPropsToDuplicate);
            List<string> stripTextures = new List<string>();
            foreach (MaterialProperty prop in props)
            {
                if (prop == null) continue;
                // Every property gets turned into a preprocessor variable
                switch (prop.GetPropertyType())
                {
                    case ShaderPropertyType.Texture:
                        if (prop.textureValue != null)
                        {
                            defines.Add(($"PROP{prop.name.ToUpperInvariant()}", ""));
                        }
                        break;
                }

                if (prop.name.EndsWith(AnimatedPropertySuffix, StringComparison.Ordinal)) continue;
                else if (prop.name == UseInlineSamplerStatesPropertyName) continue;
                else if (prop.name.StartsWith(GeometryShaderEnabledPropertyName, StringComparison.Ordinal))
                {
                    if (prop.name == GeometryShaderEnabledPropertyName)
                        UseGeometry = (prop.GetNumber() == 1);
                    else if (prop.name == GeometryShaderEnabledPropertyName + "ForwardBase")
                        UseGeometryForwardBase = (prop.GetNumber() == 1);
                    else if (prop.name == GeometryShaderEnabledPropertyName + "ForwardAdd")
                        UseGeometryForwardAdd = (prop.GetNumber() == 1);
                    else if (prop.name == GeometryShaderEnabledPropertyName + "ShadowCaster")
                        UseGeometryShadowCaster = (prop.GetNumber() == 1);
                    else if (prop.name == GeometryShaderEnabledPropertyName + "Meta")
                        UseGeometryMeta = (prop.GetNumber() == 1);
                }
                else if (prop.name.StartsWith(TessellationEnabledPropertyName, StringComparison.Ordinal))
                {
                    if (prop.name == TessellationEnabledPropertyName)
                        UseTessellation = (prop.GetNumber() == 1);
                    else if (prop.name == TessellationEnabledPropertyName + "ForwardBase")
                        UseTessellationForwardBase = (prop.GetNumber() == 1);
                    else if (prop.name == TessellationEnabledPropertyName + "ForwardAdd")
                        UseTessellationForwardAdd = (prop.GetNumber() == 1);
                    else if (prop.name == TessellationEnabledPropertyName + "ShadowCaster")
                        UseTessellationShadowCaster = (prop.GetNumber() == 1);
                    else if (prop.name == TessellationEnabledPropertyName + "Meta")
                        UseTessellationMeta = (prop.GetNumber() == 1);
                }

                string animateTag = material.GetTag(prop.name + AnimatedTagSuffix, false, "");
                if (!string.IsNullOrEmpty(animateTag))
                {
                    // Renamed properties are collected by CollectRenamedProperties before this loop runs.
                    if (IsEnumSelector(prop))
                    {
                        PropertyData rounded = new PropertyData();
                        rounded.type = PropertyType.RoundedUniform;
                        rounded.name = animateTag == "2" && CanRename(prop.name) ? prop.name + "_" + animPropertySuffix : prop.name;
                        roundedProps.Add(rounded);
                    }
                    continue;
                }

                if (IsPropertyExcemptFromLocking(prop)) continue;

                PropertyData propData;
                switch(prop.GetPropertyType())
                {
                    case ShaderPropertyType.Color:
                        propData = new PropertyData();
                        propData.type = PropertyType.Vector;
                        propData.name = prop.name;
                        if (prop.GetPropertyFlags().HasFlag(ShaderPropertyFlags.HDR))
                        {
                            if (prop.GetPropertyFlags().HasFlag(ShaderPropertyFlags.Gamma))
                                propData.value = prop.colorValue.linear;
                            else propData.value = prop.colorValue;
                        }
                        else if (prop.GetPropertyFlags().HasFlag(ShaderPropertyFlags.Gamma))
                        propData.value = prop.colorValue;
                        else propData.value = prop.colorValue.linear;
                        if (PlayerSettings.colorSpace == ColorSpace.Gamma) propData.value = prop.colorValue;
                        constantProps.Add(propData);
                        break;
                    case ShaderPropertyType.Vector:
                        propData = new PropertyData();
                        propData.type = PropertyType.Vector;
                        propData.name = prop.name;
                        propData.value = prop.vectorValue;
                        constantProps.Add(propData);
                        break;
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range:
                        propData = new PropertyData();
                        propData.type = PropertyType.Float;
                        propData.name = prop.name;
                        propData.value = new Vector4(ToShaderFloat(prop, prop.floatValue), 0, 0, 0);
                        constantProps.Add(propData);
                        break;
                    case ShaderPropertyType.Int:
                        propData = new PropertyData();
                        propData.type = PropertyType.Float;
                        propData.name = prop.name;
                        propData.value = new Vector4(prop.intValue, 0, 0, 0);
                        constantProps.Add(propData);
                        break;
                    case ShaderPropertyType.Texture:
                        PropertyData ST = new PropertyData();
                        ST.type = PropertyType.Vector;
                        ST.name = prop.name + "_ST";
                        Vector2 offset = material.GetTextureOffset(prop.name);
                        Vector2 scale = material.GetTextureScale(prop.name);
                        ST.value = new Vector4(scale.x, scale.y, offset.x, offset.y);
                        constantProps.Add(ST);

                        PropertyData TexelSize = new PropertyData();
                        TexelSize.type = PropertyType.Vector;
                        TexelSize.name = prop.name + "_TexelSize";
                        Texture t = prop.textureValue;
                        if (t != null)
                            TexelSize.value = new Vector4(1.0f / t.width, 1.0f / t.height, t.width, t.height);
                        else TexelSize.value = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
                        constantProps.Add(TexelSize);
                        break;
                }
            }

            // Get list of lightmode passes to delete
            List<string> disabledLightModes = new List<string>();
            var disabledLightModesProperty = Array.Find(props, x => x.name == DisabledLightModesPropertyName);
            if (disabledLightModesProperty != null)
            {
                int lightModesMask = (int)disabledLightModesProperty.GetNumber();
                if ((lightModesMask & (int)LightMode.ForwardAdd) != 0)
                    disabledLightModes.Add("ForwardAdd");
                if ((lightModesMask & (int)LightMode.ShadowCaster) != 0)
                    disabledLightModes.Add("ShadowCaster");
            }

            // Parse shader and cginc files, also gets preprocessor macros
            List<ParsedShaderFile> shaderFiles = new List<ParsedShaderFile>();
            List<Macro> macros = new List<Macro>();
            if (!ParseShaderFilesRecursive(shaderFiles, newShaderDirectory, shaderFilePath, macros, material, stripTextures))
                return false;

            // Remove all defines where name if not in shader files.
            // Written as plain loops rather than nested LINQ: this runs once per define across every
            // line of the shader, and the closures allocated per define per file were showing up for no
            // reason. Substring matching and the early exit on first hit are unchanged.
            defines.RemoveAll(def =>
            {
                foreach (ParsedShaderFile psf in shaderFiles)
                {
                    if (psf.lines == null) continue;
                    foreach (string line in psf.lines)
                        if (line.IndexOf(def.name, StringComparison.Ordinal) >= 0)
                            return false; // referenced somewhere, keep it
                }
                return true;
            });
            // Append convention OPTIMIZER_ENABLED keyword
            defines.Add((OptimizerEnabledKeyword,""));
            string optimizerDefines = "";
            if(defines.Count > 0)
                optimizerDefines = defines.Select(m => $"\r\n #define {m.name} {m.value}").Aggregate((s1, s2) => s1 + s2);

            Dictionary<string,PropertyData> constantPropsDictionary = constantProps.GroupBy(x => x.name).Select(g => g.First()).ToDictionary(x => x.name);
            // Kept out of constantProps, which the Cull and ColorMask lines read as baked values
            foreach (PropertyData rounded in roundedProps)
                constantPropsDictionary[rounded.name] = rounded;
            Macro[] macrosArray = macros.ToArray();
            Dictionary<string,int> vectorSizes = new Dictionary<string,int>();
            foreach (ParsedShaderFile psf in shaderFiles)
                if (psf.lines != null) CollectVectorSizes(psf.lines, 0, psf.lines.Length, constantPropsDictionary, vectorSizes);

            List<GrabPassReplacement> grabPassVariables = new List<GrabPassReplacement>();
            List<(string fileName, string text)> outputs = new List<(string, string)>();
            // Loop back through and do macros, props, and all other things line by line as to save string ops
            // Will still be a massive n2 operation from each line * each property
            foreach (ParsedShaderFile psf in shaderFiles)
            {
                // Skip files with no lines (these are markers for already-inlined includes)
                if (psf.lines == null || psf.lines.Length == 0)
                    continue;

                // replace property names when prop is animated
                for (int i = 0; i < psf.lines.Length; i++)
                {
                    foreach (var animProp in animatedPropsToRename)
                    {
                        // don't have to match if that prop does not even exist in that line
                        if (psf.lines[i].Contains(animProp.Keyword))
                        {
                            // (?<!\w) keeps the match from starting inside a longer identifier:
                            // without it, renaming _Metallic also rewrites the tail of _LTCGI_Metallic.
                            string pattern = @"(?<!\w)" + animProp.Keyword + @"(?!(\w|\d))";
                            psf.lines[i] = Regex.Replace(psf.lines[i], pattern, animProp.Replace, RegexOptions.Multiline);
                        }
                    }
                    foreach (var animProp in animatedPropsToDuplicate)
                    {
                        if (psf.lines[i].Contains(animProp.Keyword))
                        {
                            //if Line is property definition duplicate it
                            bool isDefinition = Regex.Match(psf.lines[i], @"(?<!\w)" + animProp.Keyword + @"\s*\(""[^""]+""\s*,\s*\w+\)\s*=").Success;
                            string og = null;
                            if (isDefinition)
                                og = psf.lines[i];

                            // (?<!\w) keeps the match from starting inside a longer identifier:
                            // without it, renaming _Metallic also rewrites the tail of _LTCGI_Metallic.
                            string pattern = @"(?<!\w)" + animProp.Keyword + @"(?!(\w|\d))";
                            psf.lines[i] = Regex.Replace(psf.lines[i], pattern, animProp.Replace, RegexOptions.Multiline);

                            if (isDefinition)
                                psf.lines[i] = og + "\r\n" + psf.lines[i];
                        }
                    }
                }


                // Shader file specific stuff
                if (psf.filePath.EndsWith(".shader", StringComparison.Ordinal) ||
                    psf.filePath.EndsWith(".hlsl", StringComparison.Ordinal))
                {
                    for (int i=0; i<psf.lines.Length;i++)
                    {
                        string trimmedLine = psf.lines[i].TrimStart();
                        int blockKind;

                        if (trimmedLine.StartsWith("Shader", StringComparison.Ordinal))
                        {
                            string originalSgaderName = psf.lines[i].Split('\"')[1];
                            psf.lines[i] = psf.lines[i].Replace(originalSgaderName, newShaderName);
                        }
                        else if (trimmedLine.StartsWith(shaderOptimizerButtonDrawerName))
                        {
                            psf.lines[i] = Regex.Replace(psf.lines[i], @"\d+\w*$", "1");
                        }
                        else if (trimmedLine.StartsWith("GrabPass {", StringComparison.Ordinal))
                        {
                            GrabPassReplacement gpr = new GrabPassReplacement();
                            string[] splitLine = trimmedLine.Split('\"');
                            if (splitLine.Length == 1)
                                gpr.originalName = "_GrabTexture";
                            else
                                gpr.originalName = splitLine[1];
                            gpr.newName = material.GetTag("GrabPass" + grabPassVariables.Count, false, "_GrabTexture");
                            psf.lines[i] = "GrabPass { \"" + gpr.newName + "\" }";
                            grabPassVariables.Add(gpr);
                        }
                        // The block delimiters are decided by the shader's own syntax, not by the active
                        // render pipeline: Poiyomi ships CGPROGRAM and HLSLPROGRAM variants side by side, and
                        // the shader_feature pragmas were already stripped above, so missing the block here
                        // would silently produce a locked shader with every keyword feature off.
                        else if ((blockKind = IndexOfBlockStart(trimmedLine, PreprocessStructureStart)) >= 0)
                        {
                            for (int j = i + 1; j < psf.lines.Length; j++)
                                if (psf.lines[j].TrimStart().StartsWith(PreprocessStructureEnd[blockKind], StringComparison.Ordinal))
                                {
                                    ReplaceShaderValues(material, psf.lines, i + 1, j, props, constantPropsDictionary, vectorSizes, macrosArray, grabPassVariables.ToArray());
                                    break;
                                }
                        }
                        else if ((blockKind = IndexOfBlockStart(trimmedLine, CodeBlockStart)) >= 0)
                        {
                            psf.lines[i] += optimizerDefines;
                            for (int j = i + 1; j < psf.lines.Length; j++)
                                if (psf.lines[j].TrimStart().StartsWith(CodeBlockEnd[blockKind], StringComparison.Ordinal))
                                {
                                    ReplaceShaderValues(material, psf.lines, i + 1, j, props, constantPropsDictionary, vectorSizes, macrosArray, grabPassVariables.ToArray());
                                    break;
                                }
                        }
                        // Lightmode based pass removal, requires strict formatting
                        else if (trimmedLine.StartsWith("Tags", StringComparison.Ordinal))
                        {
                            string lineFullyTrimmed = trimmedLine.Replace(" ", "").Replace("\t", "");
                            // expects lightmode tag to be on the same line like: Tags { "LightMode" = "ForwardAdd" }
                            if (lineFullyTrimmed.Contains("\"LightMode\"=\""))
                            {
                                string lightModeName = lineFullyTrimmed.Split('\"')[3];
                                // Store current lightmode name in a static, useful for per-pass geometry and tessellation removal
                                if (lightModeName == "ForwardBase") CurrentLightmode = LightModeType.ForwardBase;
                                else if (lightModeName == "ForwardAdd") CurrentLightmode = LightModeType.ForwardAdd;
                                else if (lightModeName == "ShadowCaster") CurrentLightmode = LightModeType.ShadowCaster;
                                else if (lightModeName == "Meta") CurrentLightmode = LightModeType.Meta;
                                else CurrentLightmode = LightModeType.None;
                                if (disabledLightModes.Contains(lightModeName))
                                {
                                    // Loop up from psf.lines[i] until standalone "Pass" line is found, delete it
                                    int j = i - 1;
                                    for (; j >= 0; j--)
                                        if (psf.lines[j].Replace(" ", "").Replace("\t", "") == "Pass")
                                            break;
                                    // then delete each line until a standalone ENDCG line is found
                                    for (; j < psf.lines.Length; j++)
                                    {
                                        if (psf.lines[j].Replace(" ", "").Replace("\t", "") == "ENDCG")
                                            break;
                                        psf.lines[j] = "";
                                    }
                                    // then delete each line until a standalone '}' line is found
                                    for (; j < psf.lines.Length; j++)
                                    {
                                        string temp = psf.lines[j];
                                        psf.lines[j] = "";
                                        if (temp.Replace(" ", "").Replace("\t", "") == "}")
                                            break;
                                    }
                                }
                            }
                        }
                        else if (trimmedLine.StartsWith("ColorMask", StringComparison.Ordinal))
                        {
                            Match regMatch = Regex.Match(trimmedLine, @"\[\w+\]");
                            if(regMatch.Success)
                            {
                                string trimmedRegMatch = regMatch.Value.Trim('[', ']');
                                PropertyData colorMaskProp = constantProps.FirstOrDefault(x => x.name == trimmedRegMatch);
                                if (colorMaskProp != null)
                                {
                                    psf.lines[i] = psf.lines[i].Replace(regMatch.Value, GetColorMaskString((int)colorMaskProp.value.x));
                                }
                            }
                        }
                        else if (trimmedLine.StartsWith("Cull", StringComparison.OrdinalIgnoreCase))
                        {
                            Match regMatch = Regex.Match(trimmedLine, @"\[\w+\]");
                            if(regMatch.Success)
                            {
                                string trimmedRegMatch = regMatch.Value.Trim('[', ']');
                                PropertyData cullModeProp = constantProps.FirstOrDefault(x => x.name == trimmedRegMatch);
                                if (cullModeProp != null)
                                {
                                    psf.lines[i] = psf.lines[i].Replace(regMatch.Value, ((UnityEngine.Rendering.CullMode)cullModeProp.value.x).ToString());
                                }
                            }
                        }
                    }
                }
                else // CGINC file
                    ReplaceShaderValues(material, psf.lines, 0, psf.lines.Length, props, constantPropsDictionary, vectorSizes, macrosArray, grabPassVariables.ToArray());

                // Recombine file lines into a single string
                int totalLen = psf.lines.Length*2; // extra space for newline chars
                foreach (string line in psf.lines)
                    totalLen += line.Length;
                StringBuilder sb = new StringBuilder(totalLen);
                // This appendLine function is incompatible with the '\n's that are being added elsewhere
                foreach (string line in psf.lines)
                    sb.AppendLine(line);
                outputs.Add((Path.GetFileName(psf.filePath), sb.ToString()));
            }

            // Settings that hash differently can still generate the same text, for example values left
            // behind in a disabled section. Such a material shares the cached shader instead of adding one.
            string contentHash = HashGeneratedText(outputs, newShaderName);
            if (TryFindTextMatch(root, shader, contentHash, stripTextures, out string matchDirectory))
            {
                usedEntryDirectory = matchDirectory;
                usedShaderName = LockedShaderCache.GetLockedShaderName(root, shader.name, Path.GetFileName(matchDirectory));
                s_textMatchesThisBatch[newShaderName] = (usedEntryDirectory, usedShaderName);
            }
            else
            {
                string tooLong = outputs.Select(o => newShaderDirectory + o.fileName).FirstOrDefault(p => !LockedShaderCache.FitsPathLimit(p));
                if (tooLong != null)
                {
                    ThryLogger.LogErr("Could not lock \"" + material.name + "\". " + tooLong + " is past Windows' 260 character path limit. Move the project to a folder with a shorter path.");
                    return false;
                }
                foreach ((string fileName, string output) in outputs)
                {
                    (new FileInfo(newShaderDirectory + fileName)).Directory.Create();
                    try
                    {
                        using (StreamWriter sw = new StreamWriter(newShaderDirectory + fileName))
                        {
                            sw.Write(output);
                            // Unity otherwise scans the whole file for legacy syntax to upgrade on every import
                            if (fileName.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) && !output.Contains("UNITY_SHADER_NO_UPGRADE"))
                                sw.WriteLine("// UNITY_SHADER_NO_UPGRADE");
                        }
                        AssetDatabase.ImportAsset(newShaderDirectory + fileName);
                    }
                    catch (IOException e)
                    {
                        ThryLogger.LogErr("Processed shader file " + newShaderDirectory + fileName + " could not be written.  " + e.ToString());
                        return false;
                    }
                }

                AssetDatabase.Refresh();

                // Record which textures were stripped. A later session that reuses this shader skips the
                // parse entirely, so it has no other way to learn what to strip off the material - and
                // without it, unlock could not restore them.
                LockedShaderCache.EntryInfo entryInfo = LockedShaderCache.ReadEntry(entryDirectory) ?? new LockedShaderCache.EntryInfo();
                entryInfo.StrippedTextures.Clear();
                entryInfo.StrippedTextures.AddRange(stripTextures);
                entryInfo.ContentHash = contentHash;
                LockedShaderCache.WriteEntry(entryDirectory, entryInfo);
                GetContentIndex(root, shader)[contentHash] = entryDirectory;
            }

            ApplyStruct applyStruct = new ApplyStruct();
            applyStruct.material = material;
            applyStruct.shader = shader;
            applyStruct.newShaderPath = LockedShaderCache.GetShaderPath(usedEntryDirectory, shader);
            applyStruct.animatedPropsToRename = animatedPropsToRename;
            applyStruct.animatedPropsToDuplicate = animatedPropsToDuplicate;
            applyStruct.animPropertySuffix = animPropertySuffix;
            applyStruct.stripTextures = stripTextures;

            if (applyShaderLater)
            {
                //Debug.Log("Apply later: "+applyStructsLater.Count+ ", "+material.name);
                s_applyStructsLater[material] = applyStruct;
                return true;
            }
            return LockApplyShader(applyStruct);
        }

        static bool ApplyPreparedLocks(IEnumerable<Material> materials)
        {
            bool succeeded = true;
            foreach (Material m in materials)
            {
                if (!LockApplyShader(m))
                {
                    ThryLogger.LogErr($"Could not apply the locked shader to {m.name}.");
                    succeeded = false;
                    continue;
                }
                m.SetNumber(GetOptimizerPropertyName(m.shader), 1);
                if (!s_materialsToVerifyLock.Contains(m)) s_materialsToVerifyLock.Add(m);
            }
            return succeeded;
        }

        private static bool LockApplyShader(Material material)
        {
            if (!s_applyStructsLater.TryGetValue(material, out var apply) || !LockApplyShader(apply)) return false;

            // A failed import must not register a user or stamp the unlocked material.
            string entryDirectory = Path.GetDirectoryName(apply.newShaderPath).Replace('\\', '/');
            LockedShaderCache.RegisterUser(entryDirectory, AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(material)));
            material.SetOverrideTag(TAG_ALL_MATERIALS_GUIDS_USING_THIS_LOCKED_SHADER, LockedShaderCache.GetUserTag(entryDirectory));
            s_cacheEntriesTouchedThisBatch.Add(entryDirectory);
            return true;
        }

        // The shader's own name carries the settings hash, so it is masked out
        static string HashGeneratedText(List<(string fileName, string text)> outputs, string shaderName)
        {
            StringBuilder sb = new StringBuilder();
            foreach ((string fileName, string text) in outputs)
                sb.Append(fileName).Append('\n').Append(text.Replace(shaderName, "\u0001")).Append('\0');
            using (var md5 = new MD5CryptoServiceProvider())
                return BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()))).Replace("-", "").ToLowerInvariant();
        }

        static bool TryFindTextMatch(string root, Shader shader, string contentHash, List<string> stripTextures, out string entryDirectory)
        {
            entryDirectory = null;
            if (!GetContentIndex(root, shader).TryGetValue(contentHash, out string candidate)) return false;

            string candidateName = LockedShaderCache.GetLockedShaderName(root, shader.name, Path.GetFileName(candidate));
            if (!s_lockedShaderNamesThisBatch.Contains(candidateName) && !LockedShaderCache.TryGetCachedShader(candidate, shader, out _)) return false;

            // Unlock restores textures from this list, so it has to be the same one
            LockedShaderCache.EntryInfo info = LockedShaderCache.ReadEntry(candidate);
            if (info == null || !new HashSet<string>(info.StrippedTextures).SetEquals(stripTextures)) return false;

            entryDirectory = candidate;
            return true;
        }

        static Dictionary<string, string> GetContentIndex(string root, Shader shader)
        {
            string shaderDirectory = root + "/" + LockedShaderCache.SanitizeFolderName(shader.name);
            if (s_contentIndexThisBatch.TryGetValue(shaderDirectory, out Dictionary<string, string> index)) return index;

            index = new Dictionary<string, string>(StringComparer.Ordinal);
            if (Directory.Exists(shaderDirectory))
            {
                foreach (string directory in Directory.GetDirectories(shaderDirectory))
                {
                    string entryDirectory = directory.Replace('\\', '/');
                    // A parked folder entry carries its folder's name, so it only goes back to that folder
                    if (!LockedShaderCache.IsHash(Path.GetFileName(entryDirectory))) continue;
                    LockedShaderCache.EntryInfo info = LockedShaderCache.ReadEntry(entryDirectory);
                    if (info != null && !string.IsNullOrEmpty(info.ContentHash)) index[info.ContentHash] = entryDirectory;
                }
            }
            s_contentIndexThisBatch[shaderDirectory] = index;
            return index;
        }

        // Unity's own switch for skipping property drawers when a material's shader changes. Without it, every swap to
        // a new shader runs all of Poiyomi's drawers.
        static readonly PropertyInfo s_disableApplyMaterialPropertyDrawers = typeof(MaterialEditor).Assembly.GetType("UnityEditor.EditorMaterialUtility")
            ?.GetProperty("disableApplyMaterialPropertyDrawers", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        static int s_drawersDisabledDepth;
        static bool s_drawersDisabledBefore;

        public static void DisableApplyMaterialPropertyDrawers()
        {
            if (s_drawersDisabledDepth == 0 && s_disableApplyMaterialPropertyDrawers != null)
            {
                s_drawersDisabledBefore = (bool)s_disableApplyMaterialPropertyDrawers.GetValue(null);
                s_disableApplyMaterialPropertyDrawers.SetValue(null, true);
            }
            s_drawersDisabledDepth++;
        }

        public static void RestoreApplyMaterialPropertyDrawers()
        {
            if (s_drawersDisabledDepth > 0 && --s_drawersDisabledDepth == 0)
                s_disableApplyMaterialPropertyDrawers?.SetValue(null, s_drawersDisabledBefore);
        }

        /// <summary>Moves a locked material onto another copy of its locked shader.</summary>
        internal static void SwapLockedShader(Material material, Shader lockedShader)
        {
            string renderType = material.GetTag("RenderType", false, "");
            int renderQueue = material.renderQueue;
            Dictionary<string, string> preservedTags = MaterialHelper.GetOwnOverrideTags(material, MaterialHelper.TagsPreservedAcrossShaderSwap);
            DisableApplyMaterialPropertyDrawers();
            try
            {
                material.shader = lockedShader;
            }
            finally
            {
                RestoreApplyMaterialPropertyDrawers();
            }
            material.SetOverrideTag("RenderType", renderType);
            material.renderQueue = renderQueue;
            MaterialHelper.ApplyOverrideTags(material, preservedTags);
        }

        private static bool LockApplyShader(ApplyStruct applyStruct)
        {
            Material material = applyStruct.material;
            Shader shader = applyStruct.shader;
            List<RenamingProperty> animatedPropsToRename = applyStruct.animatedPropsToRename;
            List<RenamingProperty> animatedPropsToDuplicate = applyStruct.animatedPropsToDuplicate;
            string animPropertySuffix = applyStruct.animPropertySuffix;

            // Check before anything is written to the material
            Shader newShader = AssetDatabase.LoadAssetAtPath<Shader>(applyStruct.newShaderPath);
            if (newShader == null)
            {
                ThryLogger.LogErr("Generated shader " + applyStruct.newShaderPath + " could not be found. Did you delete the file?");
                return false;
            }

            string shaderGUID = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(shader));

            // Write original shader to override tag
            material.SetOverrideTag(TAG_ORIGINAL_SHADER, shader.name);
            material.SetOverrideTag(TAG_ORIGINAL_SHADER_GUID, shaderGUID);
            // Remember the suffix the renamed properties were generated with. It defaults to the material
            // name, so without this a material renamed or duplicated while locked could not find its
            // renamed properties again on unlock.
            material.SetOverrideTag(TAG_LOCKED_RENAME_SUFFIX, animPropertySuffix);
            // Write the new shader folder name in an override tag so it will be deleted

            // For some reason when shaders are swapped on a material the RenderType override tag gets completely deleted and render queue set back to -1
            // So these are saved as temp values and reassigned after switching shaders
            // The same happens to the material's own VRCFallback override, so that is carried over too.
            string renderType = material.GetTag("RenderType", false, "");
            int renderQueue = material.renderQueue;
            Dictionary<string, string> preservedTags = MaterialHelper.GetOwnOverrideTags(material, MaterialHelper.TagsPreservedAcrossShaderSwap);

            StripTextureSlots(material, applyStruct.stripTextures);

            // Actually switch the shader
            // The locked shader's properties are the original's, so it can reuse their drawer handlers instead of
            // Unity parsing them again on first use.
            SectionLock.ShareDrawerHandlersByName(shader, newShader);
            // Property drawers are skipped during the swap, for performance
            DisableApplyMaterialPropertyDrawers();
            try
            {
                material.shader = newShader;
            }
            finally
            {
                RestoreApplyMaterialPropertyDrawers();
            }
            material.SetOverrideTag("RenderType", renderType);
            material.renderQueue = renderQueue;
            MaterialHelper.ApplyOverrideTags(material, preservedTags);
            FillNonModifiableTextures(material, shader, applyStruct.newShaderPath);

            material.SetOverrideTag("OriginalKeywords", string.Join(" ", material.shaderKeywords));
            // Remove ALL keywords
            foreach (string keyword in material.shaderKeywords)
                if(material.IsKeywordEnabled(keyword)) material.DisableKeyword(keyword);

            var propertiesToCopy = animatedPropsToRename.Union(animatedPropsToDuplicate);
            foreach (var animProp in propertiesToCopy)
            {
                if (!CopyProperty(material, animProp.Prop, $"{animProp.Prop.name}_{animPropertySuffix}"))
                    throw new ArgumentOutOfRangeException(nameof(material), "This property type should not be renamed and cannot be set. What are you doing?");
            }

            return true;
        }

        // The importer hands its own shader the non-modifiable textures (Poiyomi's DFG lookup tables). A locked
        // shader is a new asset without them, so a material that never saved those slots gets them here.
        static void FillNonModifiableTextures(Material material, Shader source, string lockedShaderPath)
        {
            ShaderImporter importer = null;
            string lockedText = null;
            int count = source.GetPropertyCount();
            for (int i = 0; i < count; i++)
            {
                if (source.GetPropertyType(i) != ShaderPropertyType.Texture
                    || (source.GetPropertyFlags(i) & ShaderPropertyFlags.NonModifiableTextureData) == 0) continue;
                string name = source.GetPropertyName(i);
                if (!material.HasProperty(name) || material.GetTexture(name) != null) continue;
                // The Properties block names it once. Any further mention is the code using it.
                if (lockedText == null) lockedText = File.ReadAllText(lockedShaderPath);
                if (Regex.Matches(lockedText, @"\b" + Regex.Escape(name) + @"\b").Count < 2) continue;
                if (importer == null) importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(source)) as ShaderImporter;
                if (importer == null) return;
                Texture texture = importer.GetNonModifiableTexture(name);
                if (texture != null) material.SetTexture(name, texture);
            }
        }

        // A missing property can belong to a temporarily disabled module. Keep the
        // assignment as strings so the locked material has no texture dependency.
        static void StripTextureSlots(Material material, List<string> stripped)
        {
            using var serialized = new SerializedObject(material);
            var slots = serialized.FindProperty("m_SavedProperties.m_TexEnvs");
            var saved = new List<(string name, string reference, string transform)>();
            for (int i = slots.arraySize - 1; i >= 0; i--)
            {
                var slot = slots.GetArrayElementAtIndex(i);
                string name = slot.FindPropertyRelative("first").stringValue;
                var texture = slot.FindPropertyRelative("second.m_Texture").objectReferenceValue as Texture;
                bool missing = REMOVE_ORPHANED_TEXTURES && !string.IsNullOrEmpty(name)
                    && !name.StartsWith("unity_", StringComparison.Ordinal) && !material.HasProperty(name);
                if (!missing && (texture == null || !stripped.Contains(name))) continue;

                Vector2 scale = slot.FindPropertyRelative("second.m_Scale").vector2Value;
                Vector2 offset = slot.FindPropertyRelative("second.m_Offset").vector2Value;
                if (texture != null || scale != Vector2.one || offset != Vector2.zero)
                    saved.Add((name, TextureReference(texture), FormatTextureST(new Vector4(scale.x, scale.y, offset.x, offset.y))));
                slots.DeleteArrayElementAtIndex(i);
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();
            foreach (var (name, reference, transform) in saved)
            {
                material.SetOverrideTag("_stripped_tex_" + name, reference);
                material.SetOverrideTag("_stripped_st_" + name, transform);
            }
        }

        // Restore undeclared slots into the same saved-property list a shader
        // swap leaves behind. SetTexture alone cannot write these properties.
        static void RestoreMissingTextureSlots(Material material)
        {
            const string prefix = "_stripped_st_";
            using var serialized = new SerializedObject(material);
            var tags = serialized.FindProperty("stringTagMap");
            var slots = serialized.FindProperty("m_SavedProperties.m_TexEnvs");
            var restored = new List<string>();
            for (int i = 0; tags != null && i < tags.arraySize; i++)
            {
                string tag = tags.GetArrayElementAtIndex(i).displayName;
                if (!tag.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string name = tag.Substring(prefix.Length);
                if (material.HasProperty(name) || !TryParseTextureST(material.GetTag(tag, false, ""), out var st)) continue;
                string reference = material.GetTag("_stripped_tex_" + name, false, "");
                Texture texture = string.IsNullOrEmpty(reference) ? null : LoadTextureReference(reference);
                if (texture == null && !string.IsNullOrEmpty(reference)) continue;
                restored.Add(name);
                // Respect a more recent assignment made while the material was locked.
                bool exists = false;
                for (int j = 0; j < slots.arraySize; j++)
                    if (slots.GetArrayElementAtIndex(j).FindPropertyRelative("first").stringValue == name) { exists = true; break; }
                if (exists) continue;
                int index = slots.arraySize++;
                var slot = slots.GetArrayElementAtIndex(index);
                slot.FindPropertyRelative("first").stringValue = name;
                slot.FindPropertyRelative("second.m_Texture").objectReferenceValue = texture;
                slot.FindPropertyRelative("second.m_Scale").vector2Value = new Vector2(st.x, st.y);
                slot.FindPropertyRelative("second.m_Offset").vector2Value = new Vector2(st.z, st.w);
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();
            foreach (string name in restored)
            {
                material.SetOverrideTag("_stripped_tex_" + name, "");
                material.SetOverrideTag(prefix + name, "");
            }
        }

        // A texture stored inside another file, such as one embedded in an FBX, shares that file's GUID
        // with everything else in it, so it is saved as GUID:fileID
        static string TextureReference(Texture texture)
        {
            if (texture == null || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(texture, out string guid, out long fileId)) return "";
            return AssetDatabase.IsMainAsset(texture) ? guid : guid + ":" + fileId.ToString(CultureInfo.InvariantCulture);
        }

        static Texture LoadTextureReference(string reference)
        {
            int separator = reference.IndexOf(':');
            if (separator < 0) return AssetDatabase.LoadAssetAtPath<Texture>(AssetDatabase.GUIDToAssetPath(reference));
            string fileId = reference.Substring(separator + 1);
            foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(reference.Substring(0, separator))))
            {
                if (asset is Texture texture && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(texture, out _, out long id)
                    && id.ToString(CultureInfo.InvariantCulture) == fileId) return texture;
            }
            return null;
        }

        // Preprocess each file for macros and includes
        // Save each file as string[], parse each macro with //KSOEvaluateMacro
        // Only editing done is replacing #include "X" filepaths where necessary
        // most of these args could be private static members of the class
        private static bool ParseShaderFilesRecursive(List<ParsedShaderFile> filesParsed, string newTopLevelDirectory, string filePath, List<Macro> macros, Material material, List<string> stripTextures)
        {
            // Infinite recursion check
            if (filesParsed.Exists(x => x.filePath == filePath)) return true;

            ParsedShaderFile psf = new ParsedShaderFile();
            psf.filePath = filePath;
            filesParsed.Add(psf);

            string[] parsedLines;
            if (!ParseShaderFileLines(filePath, macros, material, stripTextures, filesParsed, isInclude: false, resultLines: out parsedLines))
                return false;

            psf.lines = parsedLines;
            return true;
        }

        /// <summary>
        /// Parses one shader or include file into the lines that survive optimization.
        ///
        /// The top level file and every file it includes are run through this same walk. They used to
        /// have separate implementations and the include one had drifted badly: it never evaluated
        /// //KSOEvaluateMacro, never collected #pragma shader_feature into KeywordsUsedByPragmas, and
        /// never removed disabled #ifdef blocks. Anything moved out of a .shader into an .hlsl silently
        /// lost all three, which is why the monolithic generated shaders could not be split up.
        /// </summary>
        private static bool ParseShaderFileLines(string filePath, List<Macro> macros, Material material,
            List<string> stripTextures, List<ParsedShaderFile> filesParsed, bool isInclude, out string[] resultLines)
        {
            resultLines = null;

            // Read file
            string fileContents = null;
            string what = isInclude ? "Include" : "Shader";
            try
            {
                using (StreamReader sr = new StreamReader(filePath)) fileContents = sr.ReadToEnd();
            }
            catch (FileNotFoundException e)
            {
                ThryLogger.LogErr(what + " file " + filePath + " not found.  " + e.ToString());
                return false;
            }
            catch (IOException e)
            {
                ThryLogger.LogErr("Error reading " + what.ToLowerInvariant() + " file.  " + e.ToString());
                return false;
            }

            // Parse file line by line
            List<String> macrosList = new List<string>();
            string[] fileLines = fileContents.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

            List<string> includedLines = new List<string>();

            bool isIncluded = true;
            int isNotIncludedAtDepth = 0;
            int ifStacking = 0;
            Stack<bool> removeEndifStack = new Stack<bool>();

            Stack<string> removeEndifStackIfLines = new Stack<string>();
            StringBuilder removeEndifStackDebugging = new StringBuilder();

            bool isCommentedOut = false;

            int currentExcludeDepth = 0;
            bool doExclude = false;
            int excludeStartDepth = 0;

            for (int i=0; i<fileLines.Length; i++)
            {
                string lineParsed = fileLines[i].TrimStart();

                if (lineParsed.StartsWith("//", StringComparison.Ordinal))
                {
                    // Exclusion logic
                    if (lineParsed.StartsWith("//ifex", StringComparison.Ordinal))
                    {
                        if (!doExclude) // if already excluding, only track depth
                        {
                            var condition = DefineableCondition.ParseForLock(lineParsed.Substring(6), material);
                            if (condition.Test())
                            {
                                doExclude = true;
                                excludeStartDepth = currentExcludeDepth;
                            }
                        }
                        currentExcludeDepth++;
                    }
                    else if (lineParsed.StartsWith("//endex", StringComparison.Ordinal))
                    {
                        if (currentExcludeDepth == 0)
                        {
                            ThryLogger.LogErr("Number of 'endex' statements does not match number of 'ifex' statements."
                                + $"\nError found in file '{filePath}' line {i+1}");
                        }
                        else
                        {
                            currentExcludeDepth--;
                            if (currentExcludeDepth == excludeStartDepth) doExclude = false;
                        }
                    }
                    // Specifically requires no whitespace between // and KSOEvaluateMacro
                    else if (lineParsed == "//KSOEvaluateMacro")
                    {
                        string macro = "";
                        string lineTrimmed = null;
                        do
                        {
                            i++;
                            if (i >= fileLines.Length)
                            {
                                ThryLogger.LogErr($"'//KSOEvaluateMacro' ran past the end of file '{filePath}' - unterminated macro line continuation ('\\').");
                                break;
                            }
                            lineTrimmed = fileLines[i].TrimEnd();
                            if (lineTrimmed.EndsWith("\\", StringComparison.Ordinal))
                                macro += lineTrimmed.TrimEnd('\\') + Environment.NewLine; // keep new lines in macro to make output more readable
                            else macro += lineTrimmed;
                        }
                        while (lineTrimmed.EndsWith("\\", StringComparison.Ordinal));
                        macrosList.Add(macro);
                    }
                    continue;
                }
                if (doExclude)
                {
                    // check for texture property definitions, remove textures later
                    if (ExcludedTexturePropertyRegex.IsMatch(lineParsed))
                    {
                        lineParsed = lineParsed.Substring(0, lineParsed.IndexOf('"'));
                        if (lineParsed.IndexOf("]", StringComparison.Ordinal) >= 0) // Unity 2019 doesn't like string.Contains(string, StringComparison)
                        {
                            lineParsed = lineParsed.Substring(lineParsed.LastIndexOf(']') + 1);
                        }
                        lineParsed = lineParsed.Substring(0, lineParsed.IndexOf('('));
                        lineParsed = lineParsed.Trim();
                        stripTextures.Add(lineParsed);
                    }
                    continue;
                }

                // Remove empty lines
                if (string.IsNullOrEmpty(lineParsed)) continue;
                // Remove code that is commented
                if (isCommentedOut && lineParsed.EndsWith("*/", StringComparison.OrdinalIgnoreCase))
                {
                    isCommentedOut = false;
                    continue;
                }
                else if (lineParsed.StartsWith("/*", StringComparison.OrdinalIgnoreCase))
                {
                    isCommentedOut = !BlockCommentClosesOnLine(lineParsed);
                    continue;
                }
                if (isCommentedOut) continue;

                // Remove code from defines blocks
                if (REMOVE_UNUSED_IF_DEFS)
                {
                    // Check if line contains a preprocessor conditional (e.g., #if, #ifdef, #ifndef)
                    if (lineParsed.StartsWith("#if", StringComparison.Ordinal))
                    {
                        bool hasMultiple = lineParsed.Contains('&') || lineParsed.Contains('|');

#if DEBUG_IF_DEF_REMOVAL
                        removeEndifStackDebugging.AppendLine($"push {ifStacking}" + lineParsed);
                        removeEndifStackIfLines.Push(lineParsed);
#endif

                        if (!hasMultiple && lineParsed.StartsWith("#ifdef", StringComparison.Ordinal))
                        {
                            string keyword = lineParsed.Substring(6).Trim().Split(' ')[0];
                            bool allowRemoveal = (DontRemoveIfBranchesKeywords.Contains(keyword) == false) && KeywordsUsedByPragmas.Contains(keyword);
                            bool isRemoved = false;
                            if (isIncluded && allowRemoveal)
                            {
                                if ((material.IsKeywordEnabled(keyword) == false))
                                {
                                    isIncluded = false;
                                    isNotIncludedAtDepth = ifStacking;
                                    isRemoved = true;
                                }
                            }
                            ifStacking++;
                            removeEndifStack.Push(isRemoved);
                            if (isRemoved) continue;
                        }
                        else if (!hasMultiple && lineParsed.StartsWith("#ifndef", StringComparison.Ordinal))
                        {
                            string keyword = lineParsed.Substring(7).Trim().Split(' ')[0];
                            bool allowRemoveal = DontRemoveIfBranchesKeywords.Contains(keyword) == false && KeywordsUsedByPragmas.Contains(keyword);
                            bool isRemoved = false;
                            if (isIncluded && allowRemoveal)
                            {
                                if (material.IsKeywordEnabled(keyword) == true)
                                {
                                    isIncluded = false;
                                    isNotIncludedAtDepth = ifStacking;
                                    isRemoved = true;
                                }
                            }
                            ifStacking++;
                            removeEndifStack.Push(isRemoved);
                            if (isRemoved) continue;
                        }
                        else
                        {
                            ifStacking++;
                            removeEndifStack.Push(false);
                        }
                    }
                    else if (lineParsed.StartsWith("#elif", StringComparison.Ordinal))
                    {
                        // The #ifdef was removed, so this #elif becomes the #if
                        if (!isIncluded && ifStacking - 1 == isNotIncludedAtDepth && removeEndifStack.Count > 0 && removeEndifStack.Peek())
                        {
                            isIncluded = true;
                            removeEndifStack.Pop();
                            removeEndifStack.Push(false);
                            int elif = fileLines[i].IndexOf("#elif", StringComparison.Ordinal);
                            includedLines.Add(fileLines[i].Substring(0, elif) + "#if" + fileLines[i].Substring(elif + "#elif".Length));
                            continue;
                        }
                    }
                    else if (lineParsed.StartsWith("#else"))
                    {
                        if (removeEndifStack.Count == 0)
                        {
                            ThryLogger.LogErr("Number of 'endif' statements does not match number of 'if' statements."
                                + $"\nError found in file '{filePath}' line {i+1}. Current output copied to clipboard.");
                            GUIUtility.systemCopyBuffer = string.Join(Environment.NewLine, includedLines);
                        }
                        if (isIncluded && removeEndifStack.Peek()) isIncluded = false;
                        if (!isIncluded && ifStacking - 1 == isNotIncludedAtDepth) isIncluded = true;
                        if (removeEndifStack.Peek()) continue;
                    }
                    else if (lineParsed.StartsWith("#endif", StringComparison.Ordinal))
                    {
                        ifStacking--;
                        if (ifStacking == isNotIncludedAtDepth) isIncluded = true;
                        // For debugging
                        if (removeEndifStack.Count == 0)
                        {
                            ThryLogger.LogErr("Number of 'endif' statements does not match number of 'if' statements."
                                + $"\nError found in file '{filePath}' line {i+1}. Current output copied to clipboard.");
                            ThryLogger.LogErr(removeEndifStackDebugging.ToString());
                            GUIUtility.systemCopyBuffer = string.Join(Environment.NewLine, includedLines);
                        }
#if DEBUG_IF_DEF_REMOVAL
                            fileLines[i] += $" // {removeEndifStackIfLines.Peek()}";
                            removeEndifStackDebugging.AppendLine($"pop {ifStacking}" + removeEndifStackIfLines.Pop());
#endif

                        if (removeEndifStack.Pop()) continue;
                    }
                    if (!isIncluded) continue;
                }

                // Remove pragmas
                if (lineParsed.StartsWith("#pragma shader_feature", StringComparison.Ordinal))
                {
                    string trimmed = lineParsed.Replace("#pragma shader_feature_local", "").Replace("#pragma shader_feature", "").TrimStart();

                    string[] keywords = trimmed.Split(' ');
                    foreach (string keyword in keywords)
                    {
                        string kw = keyword.Trim();
                        if (KeywordsUsedByPragmas.Contains(kw) == false) KeywordsUsedByPragmas.Add(kw);
                    }
                    continue;
                }

                // Specifically requires no whitespace between # and include, as it should be
                if (lineParsed.StartsWith("#include", StringComparison.Ordinal))
                {
                    int firstQuotation = lineParsed.IndexOf('\"',0);
                    int lastQuotation = lineParsed.IndexOf('\"',firstQuotation+1);
                    string includeFilename = lineParsed.Substring(firstQuotation+1, lastQuotation-firstQuotation-1);

                    // Skip default includes - keep them as #include statements
                    string includeFullpath = GetInlinedIncludePath(includeFilename, filePath);
                    if (includeFullpath != null)
                    {
                        // Inline the include contents instead of keeping the #include
                        string[] inlinedLines = GetInlinedIncludeLines(includeFullpath, macros, material, stripTextures, filesParsed);
                        if (inlinedLines == null)
                            return false;
                        includedLines.Add($"// [Inlined] {includeFilename}");
                        includedLines.AddRange(inlinedLines);
                        includedLines.Add($"// [End Inlined] {includeFilename}");
                        continue; // Don't add the #include line itself
                    }
                }

                includedLines.Add(fileLines[i]);
            }

            // Prepare the macros list into pattern matchable structs
            // Revise this later to not do so many string ops
            foreach (string macroString in macrosList)
            {
                string m = macroString.TrimStart();
                Macro macro = new Macro();

                if (!m.StartsWith("#define", StringComparison.Ordinal)) continue;
                m = m.Remove(0, "#define".Length).TrimStart();

                string allArgs = "";
                if (m.Contains('('))
                {
                    macro.name = m.Split('(')[0];
                    m = m.Remove(0, macro.name.Length + "(".Length);
                    allArgs = m.Split(')')[0];
                    allArgs = allArgs.Trim().Replace(" ","").Replace("\t","");
                    macro.args = allArgs.Split(',');
                    m = m.Remove(0, allArgs.Length + ")".Length).TrimStart();
                    macro.contents = m;
                }
                else continue;
                macros.Add(macro);
            }

            resultLines = includedLines.ToArray();
            return true;
        }

        static bool BlockCommentClosesOnLine(string line)
        {
            int close = line.LastIndexOf("*/", StringComparison.Ordinal);
            return close >= 2 && line.LastIndexOf("/*", StringComparison.Ordinal) < close;
        }

        // error CS1501: No overload for method 'Path.GetFullPath' takes 2 arguments
        // Thanks Unity
        // Could be made more efficent with stringbuilder
        public static string GetFullPath(string relativePath, string basePath)
        {
            while (relativePath.StartsWith("./"))
                relativePath = relativePath.Remove(0, "./".Length);
            while (relativePath.StartsWith("../"))
            {
                basePath = basePath.Remove(basePath.LastIndexOf(Path.DirectorySeparatorChar), basePath.Length - basePath.LastIndexOf(Path.DirectorySeparatorChar));
                relativePath = relativePath.Remove(0, "../".Length);
            }
            return basePath + '/' + relativePath;
        }

        // The file an #include "X" is inlined from, or null for Unity's own includes, which stay #include lines.
        static string GetInlinedIncludePath(string includeFilename, string includingFilePath)
        {
            if (DefaultUnityShaderIncludes.Contains(includeFilename)) return null;

            string includeFullpath = includeFilename;
            if (includeFilename.StartsWith("Assets/", StringComparison.Ordinal) == false && includeFilename.StartsWith("Packages/", StringComparison.Ordinal) == false) // not absolute
                includeFullpath = GetFullPath(includeFilename, Path.GetDirectoryName(includingFilePath));
            // Convert Unity asset path to absolute filesystem path for Packages/
            if (includeFullpath.StartsWith("Packages/", StringComparison.Ordinal))
                includeFullpath = Path.GetFullPath(includeFullpath);
            return includeFullpath;
        }

        // Helper to read and process include file contents for inlining
        private static string[] GetInlinedIncludeLines(string filePath, List<Macro> macros, Material material, List<string> stripTextures, List<ParsedShaderFile> alreadyProcessed)
        {
            // Infinite recursion check
            if (alreadyProcessed.Exists(x => x.filePath == filePath))
                return new string[0];

            // Mark as open for the duration of this file's own includes, just in case.
            ParsedShaderFile marker = new ParsedShaderFile();
            marker.filePath = filePath;
            marker.lines = new string[0]; // Empty - we're inlining, not writing separately
            alreadyProcessed.Add(marker);
            try
            {
                return ReadInlinedIncludeLines(filePath, macros, material, stripTextures, alreadyProcessed);
            }
            finally
            {
                // Closed again: the next #include of this file, here or in a later pass, re-inlines it
                alreadyProcessed.Remove(marker);
            }
        }

        private static string[] ReadInlinedIncludeLines(string filePath, List<Macro> macros, Material material, List<string> stripTextures, List<ParsedShaderFile> alreadyProcessed)
        {
            string fileContents = null;
            try
            {
                using (StreamReader sr = new StreamReader(filePath)) fileContents = sr.ReadToEnd();
            }
            catch (FileNotFoundException e)
            {
                ThryLogger.LogErr("Include file " + filePath + " not found. " + e.ToString());
                return null;
            }
            catch (IOException e)
            {
                ThryLogger.LogErr("Error reading include file. " + e.ToString());
                return null;
            }

            string[] fileLines = fileContents.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            List<string> resultLines = new List<string>();

            bool isCommentedOut = false;
            int currentExcludeDepth = 0;
            bool doExclude = false;
            int excludeStartDepth = 0;

            for (int i = 0; i < fileLines.Length; i++)
            {
                string lineParsed = fileLines[i].TrimStart();

                // Handle comments
                if (lineParsed.StartsWith("//", StringComparison.Ordinal))
                {
                    if (lineParsed.StartsWith("//ifex", StringComparison.Ordinal))
                    {
                        if (!doExclude)
                        {
                            var condition = DefineableCondition.ParseForLock(lineParsed.Substring(6), material);
                            if (condition.Test())
                            {
                                doExclude = true;
                                excludeStartDepth = currentExcludeDepth;
                            }
                        }
                        currentExcludeDepth++;
                    }
                    else if (lineParsed.StartsWith("//endex", StringComparison.Ordinal))
                    {
                        if (currentExcludeDepth > 0)
                        {
                            currentExcludeDepth--;
                            if (currentExcludeDepth == excludeStartDepth) doExclude = false;
                        }
                    }
                    continue;
                }
                if (doExclude) continue;
                if (string.IsNullOrEmpty(lineParsed)) continue;

                // Handle block comments
                if (isCommentedOut && lineParsed.EndsWith("*/", StringComparison.OrdinalIgnoreCase))
                {
                    isCommentedOut = false;
                    continue;
                }
                else if (lineParsed.StartsWith("/*", StringComparison.OrdinalIgnoreCase))
                {
                    isCommentedOut = !BlockCommentClosesOnLine(lineParsed);
                    continue;
                }
                if (isCommentedOut) continue;

                // Handle nested includes - inline them too
                if (lineParsed.StartsWith("#include", StringComparison.Ordinal))
                {
                    int firstQuotation = lineParsed.IndexOf('\"', 0);
                    int lastQuotation = lineParsed.IndexOf('\"', firstQuotation + 1);
                    string includeFilename = lineParsed.Substring(firstQuotation + 1, lastQuotation - firstQuotation - 1);

                    string includeFullpath = GetInlinedIncludePath(includeFilename, filePath);
                    if (includeFullpath != null)
                    {
                        string[] nestedLines = GetInlinedIncludeLines(includeFullpath, macros, material, stripTextures, alreadyProcessed);
                        if (nestedLines == null)
                            return null;
                        resultLines.Add($"// [Inlined] {includeFilename}");
                        resultLines.AddRange(nestedLines);
                        resultLines.Add($"// [End Inlined] {includeFilename}");
                        continue;
                    }
                }

                resultLines.Add(fileLines[i]);
            }

            return resultLines.ToArray();
        }

        // Replace properties! The meat of the shader optimization process
        // For each constantProp, pattern match and find each instance of the property that isn't a declaration
        // most of these args could be private static members of the class
        private static void ReplaceShaderValues(Material material, string[] lines, int startLine, int endLine,
        MaterialProperty[] props, Dictionary<string,PropertyData> constants, Dictionary<string,int> vectorSizes, Macro[] macros, GrabPassReplacement[] grabPassVariables)
        {
#if DEBUG_IF_DEF_REMOVAL
            // print macros and constants
            string c = string.Join("\n" , constants.Select(m => m.Key + " : " + m.Value));
            GUIUtility.systemCopyBuffer = c;
#endif

            Dictionary<string,int> localVectorSizes = new Dictionary<string,int>();
            CollectVectorSizes(lines, startLine, endLine, constants, localVectorSizes);
            foreach (PropertyData constant in constants.Values)
            {
                if (constant.type != PropertyType.Vector) continue;
                if (!localVectorSizes.TryGetValue(constant.name, out constant.declaredSize))
                    vectorSizes.TryGetValue(constant.name, out constant.declaredSize);
            }

            // Outside loop is each line
            for (int i=startLine;i<endLine;i++)
            {
                string lineTrimmed = lines[i].TrimStart();
                // tokenize line
                string[] tokens = lineTrimmed.Split(new char[]{' ', '\t', '(', ')', '[', ']', '+', '-', '*', '/', '.', ',', ';', '=', '!'}, StringSplitOptions.RemoveEmptyEntries);

                if (lineTrimmed.StartsWith("#pragma geometry", StringComparison.Ordinal))
                {
                    if (!UseGeometry)
                        lines[i] = "//" + lines[i];
                    else
                    {
                        switch (CurrentLightmode)
                        {
                            case LightModeType.ForwardBase:
                                if (!UseGeometryForwardBase)
                                    lines[i] = "//" + lines[i];
                                break;
                            case LightModeType.ForwardAdd:
                                if (!UseGeometryForwardAdd)
                                    lines[i] = "//" + lines[i];
                                break;
                            case LightModeType.ShadowCaster:
                                if (!UseGeometryShadowCaster)
                                    lines[i] = "//" + lines[i];
                                break;
                            case LightModeType.Meta:
                                if (!UseGeometryMeta)
                                    lines[i] = "//" + lines[i];
                                break;
                        }
                    }
                }
                else if (lineTrimmed.StartsWith("#pragma hull", StringComparison.Ordinal) || lineTrimmed.StartsWith("#pragma domain", StringComparison.Ordinal))
                {
                    if (!UseTessellation)
                        lines[i] = "//" + lines[i];
                    else
                    {
                        switch (CurrentLightmode)
                        {
                            case LightModeType.ForwardBase:
                                if (!UseTessellationForwardBase)
                                    lines[i] = "//" + lines[i];
                                break;
                            case LightModeType.ForwardAdd:
                                if (!UseTessellationForwardAdd)
                                    lines[i] = "//" + lines[i];
                                break;
                            case LightModeType.ShadowCaster:
                                if (!UseTessellationShadowCaster)
                                    lines[i] = "//" + lines[i];
                                break;
                            case LightModeType.Meta:
                                if (!UseTessellationMeta)
                                    lines[i] = "//" + lines[i];
                                break;
                        }
                    }
                }
                else if (lineTrimmed.StartsWith("[maxtessfactor(", StringComparison.Ordinal))
                {
                    MaterialProperty maxTessFactorProperty = Array.Find(props, x => x.name == TessellationMaxFactorPropertyName);
                    if (maxTessFactorProperty != null)
                    {
                        float maxTessellation = maxTessFactorProperty.GetNumber();
                        string animateTag = material.GetTag(TessellationMaxFactorPropertyName + AnimatedTagSuffix, false, "0");
                        if (animateTag != "" && animateTag == "1")
                            maxTessellation = 64.0f;
                        lines[i] = "[maxtessfactor(" + maxTessellation.ToString(".0######") + ")]";
                    }
                }

                // then replace macros
                foreach (Macro macro in macros)
                {
                    // Expects only one instance of a macro per line!
                    int macroIndex;
                    if ((macroIndex = lines[i].IndexOf(macro.name + "(", StringComparison.Ordinal)) != -1)
                    {
                        // Macro exists on this line, make sure its not the definition
                        string lineParsed = lineTrimmed.Replace(" ","").Replace("\t","");
                        if (lineParsed.StartsWith("#define", StringComparison.Ordinal)) continue;

                        // parse args between first '(' and first ')'
                        int firstParenthesis = macroIndex + macro.name.Length;
                        int lastParenthesis = lines[i].IndexOf(')', macroIndex + macro.name.Length+1);
                        string allArgs = lines[i].Substring(firstParenthesis+1, lastParenthesis-firstParenthesis-1);
                        string[] args = allArgs.Split(',');

                        // Replace macro parts
                        string newContents = macro.contents;
                        for (int j=0; j<args.Length;j++)
                        {
                            args[j] = args[j].Trim();
                            int argIndex;
                            int lastIndex = 0;
                            while ((argIndex = newContents.IndexOf(macro.args[j], lastIndex, StringComparison.Ordinal)) != -1)
                            {
                                lastIndex = argIndex+1;
                                char charLeft = ' ';
                                if (argIndex-1 >= 0)
                                    charLeft = newContents[argIndex-1];
                                char charRight = ' ';
                                if (argIndex+macro.args[j].Length < newContents.Length)
                                    charRight = newContents[argIndex+macro.args[j].Length];
                                if (ValidSeparators.Contains(charLeft) && ValidSeparators.Contains(charRight))
                                {
                                    // Replcae the arg!
                                    StringBuilder sbm = new StringBuilder(newContents.Length - macro.args[j].Length + args[j].Length);
                                    sbm.Append(newContents, 0, argIndex);
                                    sbm.Append(args[j]);
                                    sbm.Append(newContents, argIndex + macro.args[j].Length, newContents.Length - argIndex - macro.args[j].Length);
                                    newContents = sbm.ToString();
                                }
                            }
                        }
                        newContents = newContents.Replace("##", ""); // Remove token pasting separators
                        // Replace the line with the evaluated macro
                        StringBuilder sb = new StringBuilder(lines[i].Length + newContents.Length);
                        sb.Append(lines[i], 0, macroIndex);
                        sb.Append(newContents);
                        sb.Append(lines[i], lastParenthesis+1, lines[i].Length - lastParenthesis-1);
                        lines[i] = sb.ToString();
                    }
                }

                // Don't replace #define names or macro parameters
                int defineNameStart = -1, defineNameEnd = -1;
                if (lineTrimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    Match define = DefineDeclarationRegex.Match(lines[i]);
                    if (define.Success)
                    {
                        defineNameStart = define.Groups[1].Index;
                        defineNameEnd = define.Index + define.Length;
                    }
                }

                for(int t=0;t<tokens.Length;t++)
                {
                    string token = tokens[t];
                    if (constants.ContainsKey(token))
                    {
                        PropertyData constant = constants[token];
                        bool rounded = constant.type == PropertyType.RoundedUniform;
                        if (rounded && lineTrimmed.StartsWith("#", StringComparison.Ordinal))
                            continue;

                        int constantIndex;
                        int lastIndex = 0;
                        bool declarationFound = false;
                        while ((constantIndex = lines[i].IndexOf(constant.name, lastIndex, StringComparison.Ordinal)) != -1)
                        {
                            lastIndex = constantIndex + 1;
                            if (constantIndex >= defineNameStart && constantIndex < defineNameEnd)
                                continue;
                            char charLeft = ' ';
                            if (constantIndex - 1 >= 0)
                                charLeft = lines[i][constantIndex - 1];
                            char charRight = ' ';
                            if (constantIndex + constant.name.Length < lines[i].Length)
                                charRight = lines[i][constantIndex + constant.name.Length];
                            // Skip invalid matches (probably a subname of another symbol)
                            if (!(ValidSeparators.Contains(charLeft) && ValidSeparators.Contains(charRight)))
                                continue;
                            // Skip inline comments
                            if (charLeft == '*' && charRight == '*' && constantIndex >= 2 && lines[i][constantIndex - 2] == '/')
                                continue;

                            // Skip basic declarations of unity shader properties i.e. "uniform float4 _Color;"
                            if (!declarationFound && t > 0)
                            {
                                if (ValidPropertyDataTypes.Contains(tokens[t-1]) && lines[i].Substring(constantIndex + constant.name.Length).TrimStart().StartsWith(";", StringComparison.Ordinal)
                                    && lines[i].Substring(0, constantIndex).TrimEnd().EndsWith(tokens[t-1], StringComparison.Ordinal))
                                {
                                    constant.lastDeclarationType = tokens[t-1];
                                    declarationFound = true;
                                    continue;
                                }
                            }

                            if (rounded && !CanRoundUse(lines[i], constantIndex, constant))
                                continue;

                            // Replace with constant!
                            // This could technically be more efficient by being outside the IndexOf loop
                            StringBuilder sb = new StringBuilder(lines[i].Length * 2);
                            sb.Append(lines[i], 0, constantIndex);
                            constant.ToCode(sb);
                            // round(_Name) still holds the name, so the search resumes after it
                            lastIndex = sb.Length;
                            sb.Append(lines[i], constantIndex + constant.name.Length, lines[i].Length - constantIndex - constant.name.Length);
                            lines[i] = sb.ToString();

                            // Check for Unity branches on previous line here?
                        }
                    }
                }

                // Then replace grabpass variable names
                foreach (GrabPassReplacement gpr in grabPassVariables)
                {
                    // find indexes of all instances of gpr.originalName that exist on this line
                    int lastIndex = 0;
                    int gbIndex;
                    while ((gbIndex = lines[i].IndexOf(gpr.originalName, lastIndex, StringComparison.Ordinal)) != -1)
                    {
                        lastIndex = gbIndex+1;
                        char charLeft = ' ';
                        if (gbIndex-1 >= 0)
                            charLeft = lines[i][gbIndex-1];
                        char charRight = ' ';
                        if (gbIndex + gpr.originalName.Length < lines[i].Length)
                            charRight = lines[i][gbIndex + gpr.originalName.Length];
                        // Skip invalid matches (probably a subname of another symbol)
                        if (!(ValidSeparators.Contains(charLeft) && ValidSeparators.Contains(charRight)))
                            continue;

                        // Replace with new variable name
                        // This could technically be more efficient by being outside the IndexOf loop
                        StringBuilder sb = new StringBuilder(lines[i].Length * 2);
                        sb.Append(lines[i], 0, gbIndex);
                        sb.Append(gpr.newName);
                        sb.Append(lines[i], gbIndex+gpr.originalName.Length, lines[i].Length-gbIndex-gpr.originalName.Length);
                        lines[i] = sb.ToString();
                    }
                }

                // Then remove Unity branches
                if (RemoveUnityBranches)
                    lines[i] = lines[i].Replace("UNITY_BRANCH", "").Replace("[branch]", "");
            }
        }

        // Macros can use a property above its declaration, so the sizes are read before anything is replaced.
        // Declarations that disagree give 0
        private static void CollectVectorSizes(string[] lines, int startLine, int endLine, Dictionary<string,PropertyData> constants, Dictionary<string,int> sizes)
        {
            for (int i = startLine; i < endLine; i++)
            {
                if (lines[i].IndexOf(';') < 0) continue;
                int comment = lines[i].IndexOf("//", StringComparison.Ordinal);
                for (Match match = VectorDeclarationRegex.Match(lines[i]); match.Success; match = match.NextMatch())
                {
                    if (comment >= 0 && match.Index > comment) break;
                    string name = match.Groups[2].Value;
                    if (!constants.TryGetValue(name, out PropertyData constant) || constant.type != PropertyType.Vector) continue;
                    int size = match.Groups[1].Length == 0 ? 1 : match.Groups[1].Value[0] - '0';
                    sizes[name] = sizes.TryGetValue(name, out int known) && known != size ? 0 : size;
                }
            }
        }

        // Only reads of a uniform declared float or half are rounded: not one that is already rounded, pasted
        // into another token or assigned to
        private static bool CanRoundUse(string line, int index, PropertyData uniform)
        {
            if (uniform.lastDeclarationType != "float" && uniform.lastDeclarationType != "half") return false;
            int end = index + uniform.name.Length;
            if (index > 0 && line[index - 1] == '#') return false;
            if (end < line.Length && line[end] == '#') return false;
            if (index >= 6 && string.CompareOrdinal(line, index - 6, "round(", 0, 6) == 0) return false;

            while (end < line.Length && (line[end] == ' ' || line[end] == '\t')) end++;
            if (end >= line.Length) return true;
            char c = line[end];
            char next = end + 1 < line.Length ? line[end + 1] : ' ';
            if (c == '=') return next == '=';
            if (c == '+' || c == '-') return next != '=' && next != c;
            if (c == '*' || c == '/' || c == '%' || c == '&' || c == '|' || c == '^') return next != '=';
            return true;
        }
#endregion

#region Unlocking
        public enum UnlockSuccess { hasNoSavedShader, wasNotLocked, couldNotFindOriginalShader, couldNotDeleteLockedShader, success}
        private static UnlockSuccess Unlock(Material material, MaterialProperty shaderOptimizer = null)
        {
            //if unlock success set floats. not done for locking cause the sucess is checked later when applying the shaders
            UnlockSuccess success = UnlockConcrete(material);
            if (success == UnlockSuccess.success || success == UnlockSuccess.wasNotLocked
                || success == UnlockSuccess.couldNotDeleteLockedShader)
            {
                if (shaderOptimizer != null) shaderOptimizer.floatValue = 0;
                else material.SetNumber(GetOptimizerPropertyName(material.shader), 0);
            }
            return success;
        }

        public static bool GuessShader(Shader locked, out Shader shader)
        {
            return GuessShader(locked?.name, out shader);
        }

        static readonly Dictionary<string, (Shader shader, bool close)> s_guessedShaders = new Dictionary<string, (Shader, bool)>();
        internal static void ClearGuessedShaders() => s_guessedShaders.Clear();

        public static bool GuessShader(string name, out Shader shader)
        {
            shader = null;
            if (string.IsNullOrEmpty(name)) return false;

            if (name.StartsWith("Hidden/"))
                name = name.Substring(7); // Remove "Hidden/" prefix
            if (name.StartsWith("Locked/"))
                name = name.Substring(7); // Remove "Locked/" prefix
            name = Regex.Match(name, @".*(?=\/)").Value;

            if (s_guessedShaders.TryGetValue(name, out var known) && known.shader != null)
            {
                shader = known.shader;
                return known.close;
            }

            ShaderInfo[] allShaders = ShaderUtil.GetAllShaderInfo();
            int closestDistance = int.MaxValue;
            string closestShaderName = null;
            foreach (ShaderInfo s in allShaders)
            {
                if (!s.supported) continue;
                int d = Helper.LevenshteinDistance(s.name, name);
                if (d < closestDistance)
                {
                    closestDistance = d;
                    closestShaderName = s.name;
                }
            }

            // Debug.Log(closestDistance + " < " + (name.Length * 0.5f) + " " + closestShaderName + " " + name);
            shader = Shader.Find(closestShaderName);
            bool close = shader != null && closestDistance < name.Length * 0.5f;
            s_guessedShaders[name] = (shader, close);
            return close;
        }

        static string FormatTextureST(Vector4 st)
        {
            return string.Join(",", new float[] { st.x, st.y, st.z, st.w }.Select(f => f.ToString("R", CultureInfo.InvariantCulture)));
        }

        static bool TryParseTextureST(string s, out Vector4 st)
        {
            st = new Vector4(1, 1, 0, 0);
            string[] parts = s.Split(',');
            if (parts.Length != 4) return false;
            float[] values = new float[4];
            for (int i = 0; i < 4; i++)
            {
                if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i])) return false;
            }
            st = new Vector4(values[0], values[1], values[2], values[3]);
            return true;
        }

        private static UnlockSuccess UnlockConcrete(Material material)
        {
            Shader lockedShader = material.shader;
            bool brokenLockedShader = lockedShader.IsBroken();
            // Check if shader is locked
            if (!brokenLockedShader && !lockedShader.IsLocked())
            {
                ThryLogger.LogWarn("Shader " + lockedShader.name + " is not locked.");
                return UnlockSuccess.wasNotLocked;
            }

            Shader originalShader = GetOriginalShader(material);
            if (originalShader.IsBroken())
            {
                ThryLogger.LogErr("Original shader not saved to material, could not unlock shader");
                if (EditorUtility.DisplayDialog("Unlock Material", $"The original shader for {material.name} could not be resolved.\nPlease select a shader manually.", "Ok")) {}
                return UnlockSuccess.hasNoSavedShader;
            }

            // Build list of renamed properties. Prefer the suffix recorded at lock time: the default is
            // derived from the material name, which may have changed since (rename, duplicate).
            string lockedSuffix = material.GetTag(TAG_LOCKED_RENAME_SUFFIX, false, "");
            if (string.IsNullOrEmpty(lockedSuffix)) lockedSuffix = GetRenamedPropertySuffix(material);
            string animPropertySuffix = $"_{lockedSuffix}";
            List<MaterialProperty> renamedProperties = new List<MaterialProperty>();
            MaterialProperty[] props = MaterialEditor.GetMaterialProperties(new Object[] { material });
            foreach (MaterialProperty prop in props)
            {
                if (prop == null ||
                    !prop.name.EndsWith(animPropertySuffix, StringComparison.Ordinal)) continue;

                string propName = prop.name.Substring(0, prop.name.Length - animPropertySuffix.Length);

                string animateTag = material.GetTag(propName + AnimatedTagSuffix, false, "");
                if (string.IsNullOrEmpty(animateTag) || animateTag != "2" || // Property was not renamed.
                    !CanRename(propName) || // Skip over stuff that doesn't get renamed.
                    IllegalPropertyRenames.Contains(propName)) continue; // This stuff gets duplicated instead of renamed, should this still get reverted?

                renamedProperties.Add(prop); // Properties fetched now retain their value after switching to the unlocked shader.
            }

            // For some reason when shaders are swapped on a material the RenderType override tag gets completely deleted and render queue set back to -1
            // So these are saved as temp values and reassigned after switching shaders
            // The same happens to the material's own VRCFallback override, so that is carried over too.
            string renderType = material.GetTag("RenderType", false, "");
            int renderQueue = material.renderQueue;
            Dictionary<string, string> preservedTags = MaterialHelper.GetOwnOverrideTags(material, MaterialHelper.TagsPreservedAcrossShaderSwap);
            string unlockedMaterialGUID = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(material));
            DisableApplyMaterialPropertyDrawers();
            try
            {
                if (ShaderEditor.Active != null)
                {
                    ShaderEditor.Active.SetShader(originalShader);
                    ShaderEditor.Active.Reload();
                }
                material.shader = originalShader;
            }
            finally
            {
                RestoreApplyMaterialPropertyDrawers();
            }
            material.SetOverrideTag("RenderType", renderType);
            material.renderQueue = renderQueue;
            MaterialHelper.ApplyOverrideTags(material, preservedTags);
            material.shaderKeywords = material.GetTag("OriginalKeywords", false, string.Join(" ", material.shaderKeywords)).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            material.SetOverrideTag(TAG_LOCKED_RENAME_SUFFIX, "");

            // Restore stripped textures
            foreach (string tex in material.GetTexturePropertyNames())
            {
                string guid = material.GetTag("_stripped_tex_" + tex, false);
                if (!string.IsNullOrWhiteSpace(guid))
                {
                    material.SetOverrideTag("_stripped_tex_" + tex, "");
                    material.SetTexture(tex, LoadTextureReference(guid));
                }
                string st = material.GetTag("_stripped_st_" + tex, false);
                if (!string.IsNullOrWhiteSpace(st))
                {
                    material.SetOverrideTag("_stripped_st_" + tex, "");
                    if (TryParseTextureST(st, out Vector4 value))
                    {
                        material.SetTextureScale(tex, new Vector2(value.x, value.y));
                        material.SetTextureOffset(tex, new Vector2(value.z, value.w));
                    }
                }
            }
            RestoreMissingTextureSlots(material);

            // Restore values from renamed properties
            foreach (MaterialProperty prop in renamedProperties)
            {
                if (prop == null) continue; // Shouldn't happen but included just in case Unity decides otherwise, maybe raise a warning?

                string propName = prop.name.Substring(0, prop.name.Length - animPropertySuffix.Length);
                if (!material.HasProperty(propName))
                {
                    ThryLogger.LogErr($"The expected property ({propName}) for renamed property \"{prop.name}\" was not found on the unlocked shader ({originalShader.name}).");

                    continue;
                }

                CopyProperty(material, prop, propName);
            }
            string lockedShaderAssetPath = brokenLockedShader ? null : AssetDatabase.GetAssetPath(lockedShader);

            // Shaders that live in the cache are kept. That is the whole point: re-locking this material,
            // or locking any other material with the same settings, then costs nothing instead of a full
            // regenerate and recompile. LockedShaderCache trims what nothing references any more.
            if (LockedShaderCache.IsInCache(lockedShaderAssetPath))
            {
                string entryDirectory = Path.GetDirectoryName(lockedShaderAssetPath).Replace('\\', '/');
                LockedShaderCache.DeregisterUser(entryDirectory, unlockedMaterialGUID);
                material.SetOverrideTag(TAG_ALL_MATERIALS_GUIDS_USING_THIS_LOCKED_SHADER, string.Empty);
                // Siblings still list this material as a user of the shader. Reconciled after the batch.
                s_cacheEntriesTouchedThisBatch.Add(entryDirectory);
                return UnlockSuccess.success;
            }

            // A folder's shaders get exported with it, so one that nothing uses any more is moved to the central
            // cache rather than deleted. Locking with the same settings in this folder again moves it back.
            if (LockedShaderCache.IsFolderEntry(lockedShaderAssetPath))
            {
                string entryDirectory = Path.GetDirectoryName(lockedShaderAssetPath).Replace('\\', '/');
                string tagUsers = material.GetTag(TAG_ALL_MATERIALS_GUIDS_USING_THIS_LOCKED_SHADER, false, string.Empty);
                s_unlockedSinceScan.Add(AssetDatabase.GUIDToAssetPath(unlockedMaterialGUID));
                LockedShaderCache.DeregisterUser(entryDirectory, unlockedMaterialGUID);
                material.SetOverrideTag(TAG_ALL_MATERIALS_GUIDS_USING_THIS_LOCKED_SHADER, string.Empty);
                if (IsLockedShaderStillUsed(lockedShader, entryDirectory, tagUsers))
                    s_cacheEntriesTouchedThisBatch.Add(entryDirectory);
                else
                    s_entriesToParkThisBatch.Add(entryDirectory);
                return UnlockSuccess.success;
            }

            // Legacy path: shaders generated before the cache existed sit in per-material
            // OptimizedShaders folders next to the material. Nothing will ever reuse those, so keep
            // deleting them on unlock rather than leaving orphans scattered around the project.

            // Move the locked shader to trash or the whole folder if it's the only file in there
            // But only if no other material is using the locked shader
            string[] lockedMaterials = material.GetTag(TAG_ALL_MATERIALS_GUIDS_USING_THIS_LOCKED_SHADER, false, string.Empty).Split(',');
            string newTag = string.Join(",", lockedMaterials.Where(guid => guid != unlockedMaterialGUID).ToArray());
            // If the tag had no real GUIDs at all, this is a legacy material from before refcount tracking existed.
            // Defensively assume something else might still use the locked shader rather than risk turning a sibling pink.
            bool isOtherMaterialUsingLockedShader = !lockedMaterials.Any(g => !string.IsNullOrWhiteSpace(g));
            foreach(string guid in lockedMaterials)
            {
                if (string.IsNullOrWhiteSpace(guid)) continue;
                Material m = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
                if (m != null)
                {
                    isOtherMaterialUsingLockedShader |= m.shader == lockedShader;
                    m.SetOverrideTag(TAG_ALL_MATERIALS_GUIDS_USING_THIS_LOCKED_SHADER, newTag);
                }
            }
            // Ensure the tag is cleared on the current material
            material.SetOverrideTag(TAG_ALL_MATERIALS_GUIDS_USING_THIS_LOCKED_SHADER, string.Empty);

            if (!isOtherMaterialUsingLockedShader && !brokenLockedShader)
            {
	            try
	            {
		            string lockedShaderPath = lockedShaderAssetPath;
		            string lockedFolder = Path.GetDirectoryName(lockedShaderPath);

		            // If this is the only asset in a folder that isn't the root of the assets folder, send whole folder to trash
		            if(!lockedFolder.Equals("Assets", StringComparison.CurrentCultureIgnoreCase)
		               && AssetDatabase.FindAssets("*", new string[] { lockedFolder }).Length == 1)
		            {
			            AssetDatabase.MoveAssetToTrash(lockedFolder);
		            }
		            else
		            {
			            AssetDatabase.MoveAssetToTrash(lockedShaderPath);
		            }
	            }
	            catch(Exception ex)
	            {
		            Debug.LogException(ex);
		            return UnlockSuccess.couldNotDeleteLockedShader;
	            }
            }

            return UnlockSuccess.success;
        }

        // The user lists can miss a material, so the ones in the shader's folder are checked as well
        static bool IsLockedShaderStillUsed(Shader lockedShader, string entryDirectory, string tagUsers)
        {
            string owner = LockedShaderCache.GetOwnerFolder(entryDirectory);
            IEnumerable<string> listed = tagUsers.Split(',')
                .Concat(LockedShaderCache.ReadEntry(entryDirectory)?.UserGuids ?? new List<string>())
                .Where(guid => !string.IsNullOrWhiteSpace(guid))
                .Select(AssetDatabase.GUIDToAssetPath);
            IEnumerable<string> inFolder = AssetDatabase.FindAssets("t:Material", new[] { owner })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => string.Equals(Path.GetDirectoryName(path).Replace('\\', '/'), owner, StringComparison.OrdinalIgnoreCase));

            foreach (string path in listed.Concat(inFolder).Distinct())
            {
                Material other = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (other != null && other.shader == lockedShader) return true;
            }
            return false;
        }

        // A copy of a material in another folder can still be on one of these shaders. Must run after
        // StopAssetEditing, since parking moves assets.
        static void ParkUnusedFolderEntries()
        {
            if (s_entriesToParkThisBatch.Count == 0) return;
            if (s_materialsByShaderGuid == null)
            {
                s_materialsByShaderGuid = LockedShaderCache.GetMaterialPathsByShaderGuid();
                EditorApplication.delayCall += () => { s_materialsByShaderGuid = null; s_unlockedSinceScan.Clear(); };
            }
            string[] loadedShaderPaths = Resources.FindObjectsOfTypeAll<Material>().Where(m => m != null && m.shader != null)
                .Select(m => AssetDatabase.GetAssetPath(m.shader)).Distinct().ToArray();
            int parked = 0;
            foreach (string entryDirectory in s_entriesToParkThisBatch)
            {
                string prefix = entryDirectory + "/";
                bool used = loadedShaderPaths.Any(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    || AssetDatabase.FindAssets("t:Shader", new[] { entryDirectory }).Any(shaderGuid =>
                        s_materialsByShaderGuid.TryGetValue(shaderGuid, out List<string> users) && users.Any(path => !s_unlockedSinceScan.Contains(path)));
                if (!used && LockedShaderCache.ParkEntry(entryDirectory)) parked++;
            }
            s_entriesToParkThisBatch.Clear();
            if (parked > 0)
                ThryLogger.LogDetail("Kept " + parked + " unused locked shader" + (parked == 1 ? "" : "s") + " in " + LockedShaderCache.CacheRoot + " for the next lock.");
        }

        private static Shader GetOriginalShaderByName(Material material, bool log = true)
        {
            string originalShaderName = material.GetTag(TAG_ORIGINAL_SHADER, false, string.Empty);
            if (string.IsNullOrEmpty(originalShaderName))
            {
                if (log) ThryLogger.LogWarn($"Original shader name not saved to material ({material.name}).");

                return null;
            }

            Shader originalShader = Shader.Find(originalShaderName);
            if (originalShader == null && log) ThryLogger.LogWarn($"Original shader name \"{originalShaderName}\" could not be found for material \"{material.name}\".");

            return originalShader;
        }

        private static Shader GetOriginalShaderByGUID(Material material, bool log = true)
        {
            string originalShaderGUID = material.GetTag(TAG_ORIGINAL_SHADER_GUID, false, string.Empty);
            if (string.IsNullOrEmpty(originalShaderGUID))
            {
                if (log) ThryLogger.LogWarn($"Original shader GUID not saved to material ({material.name}).");

                return null;
            }

            Shader originalShader = null;

            string originalShaderPath = AssetDatabase.GUIDToAssetPath(originalShaderGUID);
            if (!string.IsNullOrWhiteSpace(originalShaderPath))
                originalShader = AssetDatabase.LoadAssetAtPath<Shader>(originalShaderPath);

            if (originalShader == null && log)
                ThryLogger.LogWarn($"Original shader GUID {originalShaderGUID} could not be found for material \"{material.name}\".");

            return originalShader;
        }

        // Maintain old method signature for compiled code to still execute correctly
        public static Shader GetOriginalShader(Material material)
        {
            return GetOriginalShader(material, true);
        }

        public static Shader GetOriginalShader(Material material, bool log)
        {
            if (material == null) return null;

            // Check for original shader by GUID
            Shader originalShader = GetOriginalShaderByGUID(material, log);
            if (originalShader != null) return originalShader;

            // Check for original shader by exact name
            originalShader = GetOriginalShaderByName(material, log);
            if (originalShader != null) return originalShader;

            // Nothing to go by.
            if (material.shader.IsBroken())
            {
                if (log) ThryLogger.LogWarn($"Original shader for material ({material.name}) was not found and the current shader is missing.");

                return null;
            }

            // Check for original shader by guessing name
            bool guessed = GuessShader(material.shader, out originalShader);
            if (log) ThryLogger.LogWarn($"[Shader Optimizer] Original shader for material ({material.name}) was not found.\n" +
                (guessed ? $"Guessed shader name from current shader ({material.shader.name}) to be \"{originalShader.name}\"."
                : $"Guessing shader name from current shader ({material.shader.name}) failed."));

            // A failed guess is only the closest name, often an unrelated shader.
            return guessed ? originalShader : null;
        }
        #endregion

        public static void DeleteTags(Material[] materials)
        {
            foreach(Material m in materials)
            {
                var it = new SerializedObject(m).GetIterator();
                while (it.Next(true))
                {
                    if (it.name != "stringTagMap") continue;

                    for (int i = 0; i < it.arraySize; i++)
                    {
                        string tagName = it.GetArrayElementAtIndex(i).displayName;
                        if (!tagName.EndsWith(AnimatedTagSuffix)) continue;

                        m.SetOverrideTag(tagName, "");
                    }
                }
            }
        }

#region Upgrade
        public static void UpgradeAnimatedPropertiesToTagsOnAllMaterials()
        {
            IEnumerable<Material> materials = Resources.FindObjectsOfTypeAll<Material>();
            UpgradeAnimatedPropertiesToTags(materials);
            ThryLogger.Log("Updated animated properties of all materials to tags.");
        }

        public static void UpgradeAnimatedPropertiesToTags(IEnumerable<Material> iMaterials)
        {
            IEnumerable<Material> materialsToChange = iMaterials.Where(m => m != null &&
                !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(m)) && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(m.shader))
                && IsShaderUsingThryOptimizer(m.shader)).Distinct().OrderBy(m => m.shader.name);

            int i = 0;
            foreach (Material m in materialsToChange)
            {
                if(EditorUtility.DisplayCancelableProgressBar("Upgrading Materials", "Upgrading animated tags of " + m.name, (float)i / materialsToChange.Count()))
                {
                    break;
                }

                string path = AssetDatabase.GetAssetPath(m);
                using (StreamReader reader = new StreamReader(path))
                {
                    string line;
                    while((line = reader.ReadLine()) != null)
                    {
                        if (line.Contains(AnimatedPropertySuffix) && line.Length > 6)
                        {
                            string[] parts = line.Substring(6, line.Length - 6).Split(':');
                            float f;
                            if (float.TryParse(parts[1], out f) && f != 0)
                            {
                                string name = parts[0].Substring(0, parts[0].Length - AnimatedPropertySuffix.Length);
                                m.SetOverrideTag(name + AnimatedTagSuffix, "" + f);
                            }
                        }
                    }
                }
                i++;
            }

            EditorUtility.ClearProgressBar();
        }

#endregion

#region Animator Clip Checkers

#if VRC_SDK_VRCSDK3 && UNITY_EDITOR
        private static IEnumerable<AnimationClip> GetClipsFromRuntimeController(RuntimeAnimatorController controller)
        {
            if (controller == null) yield break;

            // Unity supplies the effective clips, including overrides. Replaced
            // originals cannot run and must not cause unrelated materials to lock.
            foreach (AnimationClip c in controller.animationClips)
            {
                if (c != null) yield return c;
            }
        }

        private static IEnumerable<Material> GetMaterialsReferencedByClips(IEnumerable<AnimationClip> clips)
        {
            if (clips == null) yield break;

            foreach (AnimationClip clip in clips)
            {
                if (clip == null) continue;

                foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                {
                    if (!binding.isPPtrCurve) continue;
                    if (binding.type == null || !typeof(Renderer).IsAssignableFrom(binding.type)) continue;
                    if (!binding.propertyName.StartsWith("m_Materials")) continue;

                    foreach (var key in AnimationUtility.GetObjectReferenceCurve(clip, binding))
                    {
                        Material mat = key.value as Material;
                        if (mat != null) yield return mat;
                    }
                }
            }
        }
#endif

#endregion

#region VRC Callbacks

        //----VRChat Callback to force Locking on upload

#if VRC_SDK_VRCSDK3
        // Avatar optimizers such as d4rk's run before the lock and bake unlocked materials as their keywords say,
        // so texture keywords have to be right before they do.
        public class SyncTextureKeywordsOnUpload : IVRCSDKPreprocessAvatarCallback
        {
            public int callbackOrder => -1026;

            public bool OnPreprocessAvatar(GameObject avatarGameObject)
            {
                foreach (Material material in LockMaterialsOnUpload.GetAvatarMaterials(avatarGameObject)) TextureKeywords.Sync(material);
                return true;
            }
        }

        public class LockMaterialsOnUpload : IVRCSDKPreprocessAvatarCallback, IVRCSDKPostprocessAvatarCallback
        {
            // Holds the flattened variant copies the SDK's prefab save would otherwise drop
            const string TempFolder = LockedShaderCache.UploadMaterialsFolder;
            static readonly List<(string folder, string folderGuid, string path, string guid)> uploadCopies =
                new List<(string, string, string, string)>();
            static string createdRootGuid;
            const string MeshStrippingDisabledKey = "MeshStrippingDisabledForUpload";

            public int callbackOrder => 100;

            public bool OnPreprocessAvatar(GameObject avatarGameObject)
            {
                if (Application.isPlaying) return true;
                CleanupUploadCopies(); // A failed SDK build can skip postprocessing.
                bool ready = false;
                try
                {
                    AnimatedPropertyCheck.LogUnmarked(avatarGameObject);
                    if (!FlattenVariants(avatarGameObject)) return false;
                    var materials = GetAvatarMaterials(avatarGameObject);
                    if (!SetLockedForAllMaterialsInternal(materials, 1, showProgressbar: true,
                        showDialog: PersistentData.Get<bool>("ShowLockInDialog", true), allowCancel: false)) return false;
                    DisableMeshStripping();
                    ready = true;
                    return true;
                }
                finally
                {
                    if (!ready) CleanupUploadCopies();
                }
            }

            internal static List<Material> GetAvatarMaterials(GameObject avatarGameObject)
            {
                List<Material> materials = avatarGameObject.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).ToList();
#if VRC_SDK_VRCSDK3 && !UDON
                VRCAvatarDescriptor descriptor = avatarGameObject.GetComponent<VRCAvatarDescriptor>();
                if (descriptor != null)
                {
                    IEnumerable<AnimationClip> clips = descriptor.baseAnimationLayers.Concat(descriptor.specialAnimationLayers).Select(l => l.animatorController).Where(a => a != null).SelectMany(a => a.animationClips).Distinct();
                    foreach (AnimationClip clip in clips)
                    {
                        IEnumerable<Material> clipMaterials = AnimationUtility.GetObjectReferenceCurveBindings(clip).Where(b => b.isPPtrCurve && b.type != null && typeof(Renderer).IsAssignableFrom(b.type) && b.propertyName.StartsWith("m_Materials"))
                            .SelectMany(b => AnimationUtility.GetObjectReferenceCurve(clip, b)).Select(r => r.value as Material);
                        materials.AddRange(clipMaterials);
                    }
                }
#if UNITY_EDITOR
                // Scan all Animator components under the Avatar Root to catch material-swap animations
                // that aren't part of the VRCAvatarDescriptor layer list (generic Unity approach).
                IEnumerable<AnimationClip> animatorClips = avatarGameObject.GetComponentsInChildren<Animator>(true).Select(a => a.runtimeAnimatorController).Where(c => c != null).SelectMany(GetClipsFromRuntimeController).Distinct();

                materials.AddRange(GetMaterialsReferencedByClips(animatorClips));
#endif
#endif
                return materials;
            }

            public void OnPostprocessAvatar()
            {
                RestoreMeshStripping();
                CleanupUploadCopies();
            }

            static void DeleteEmptyUploadFolder(string folder, string guid)
            {
                if (!string.IsNullOrEmpty(guid) && AssetDatabase.AssetPathToGUID(folder) == guid
                    && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                    LockedShaderCache.DeleteCollected(folder);
            }

            static void CleanupUploadCopies()
            {
                if (uploadCopies.Count == 0 && string.IsNullOrEmpty(createdRootGuid)) return;
                foreach (var (folder, folderGuid, path, guid) in uploadCopies)
                {
                    // Leave renamed, replaced and unrelated files alone.
                    if (!string.IsNullOrEmpty(guid) && AssetDatabase.AssetPathToGUID(path) == guid)
                    {
                        Material copy = AssetDatabase.LoadAssetAtPath<Material>(path);
                        string shaderPath = copy != null && copy.shader != null ? AssetDatabase.GetAssetPath(copy.shader) : null;
                        if (LockedShaderCache.DeleteCollected(path) && LockedShaderCache.IsInCache(shaderPath))
                        {
                            string entryDirectory = Path.GetDirectoryName(shaderPath).Replace('\\', '/');
                            LockedShaderCache.DeregisterUser(entryDirectory, guid);
                            s_cacheEntriesTouchedThisBatch.Add(entryDirectory);
                        }
                    }
                    DeleteEmptyUploadFolder(folder, folderGuid);
                }
                uploadCopies.Clear();
                ReconcileSharedShaderTags();
                DeleteEmptyUploadFolder(TempFolder, createdRootGuid);
                createdRootGuid = null;
            }

            // Unity would strip mesh channels that only animated material swaps read. The SDK skips postprocess
            // when a build fails, so the delay call restores the setting then.
            static void DisableMeshStripping()
            {
                if (!PlayerSettings.stripUnusedMeshComponents) return;
                PlayerSettings.stripUnusedMeshComponents = false;
                PersistentData.Set(MeshStrippingDisabledKey, true);
                EditorApplication.delayCall += RestoreMeshStripping;
            }

            [InitializeOnLoadMethod]
            static void RestoreMeshStripping()
            {
                if (!PersistentData.Get(MeshStrippingDisabledKey, false)) return;
                PersistentData.Set(MeshStrippingDisabledKey, false);
                PlayerSettings.stripUnusedMeshComponents = true;
            }

            // Variants can't be locked, so the avatar clone gets flattened copies and the project keeps its variants
            static Material CreateUploadCopy(Material source)
            {
                if (!AssetDatabase.IsValidFolder(TempFolder))
                {
                    createdRootGuid = AssetDatabase.CreateFolder("Assets", TempFolder.Substring("Assets/".Length));
                    if (AssetDatabase.GUIDToAssetPath(createdRootGuid) != TempFolder)
                        throw new IOException("Could not create the temporary material folder.");
                }
                // A separate folder preserves the variant's name and animation suffix.
                string folderGuid = AssetDatabase.CreateFolder(TempFolder, uploadCopies.Count.ToString());
                string folder = AssetDatabase.GUIDToAssetPath(folderGuid);
                if (string.IsNullOrEmpty(folder)) throw new IOException("Could not create a temporary variant folder.");
                string path = folder + "/" + source.name + ".mat";
                Material copy = Object.Instantiate(source);
                try
                {
                    if (source.name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                        throw new IOException("Invalid material file name: " + source.name);
                    AssetDatabase.CreateAsset(copy, path);
                    if (AssetDatabase.GetAssetPath(copy) != path || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(copy, out string guid, out long _))
                        throw new IOException("Could not create " + path);
                    uploadCopies.Add((folder, folderGuid, path, guid));
                    copy.parent = null;
                    return copy;
                }
                catch
                {
                    if (copy != null && !EditorUtility.IsPersistent(copy)) Object.DestroyImmediate(copy);
                    DeleteEmptyUploadFolder(folder, folderGuid);
                    throw;
                }
            }

            static bool FlattenVariants(GameObject avatarGameObject)
            {
                Renderer[] renderers = avatarGameObject.GetComponentsInChildren<Renderer>(true);
                Dictionary<Material, Material> copies = new Dictionary<Material, Material>();
                List<Material> baked = new List<Material>();
                foreach (Material m in renderers.SelectMany(r => r.sharedMaterials).Distinct())
                {
                    if (m == null || !m.isVariant || m.shader.IsBroken() || !IsShaderUsingThryOptimizer(m.shader)) continue;
                    copies.Add(m, CreateUploadCopy(m));
                    if (m.IsLocked()) baked.Add(m);
                }
                if (!UnlockBakedCopies(copies, baked)) return false;

                foreach (Renderer renderer in renderers)
                {
                    Material[] sharedMaterials = renderer.sharedMaterials;
                    bool changed = false;
                    for (int i = 0; i < sharedMaterials.Length; i++)
                    {
                        if (sharedMaterials[i] == null || !copies.TryGetValue(sharedMaterials[i], out Material copy)) continue;
                        sharedMaterials[i] = copy;
                        changed = true;
                    }
                    if (changed) renderer.sharedMaterials = sharedMaterials;
                }
                return true;
            }

            // A variant of a locked material carries the parent's shader, with the parent's values baked in. Its
            // copy goes back to the original shader so the lock that follows bakes the variant's own values. A copy
            // that would bake to the parent's shader anyway is dropped: that variant already looks right.
            static bool UnlockBakedCopies(Dictionary<Material, Material> copies, List<Material> baked)
            {
                foreach (Material m in baked) CopyLockTags(m, copies[m]);
                // Without a saved original shader the unlock would stop on a dialog
                foreach (Material m in baked)
                {
                    if (!GetOriginalShader(copies[m], false).IsBroken()) continue;
                    ThryLogger.LogErr($"Cannot prepare variant {m.name} because its original shader is missing.");
                    return false;
                }
                if (baked.Count == 0) return true;
                if (!SetLockedForAllMaterialsInternal(baked.Select(m => copies[m]).ToList(), 0)) return false;
                foreach (Material m in baked)
                {
                    Material copy = copies[m];
                    string parentHash = Path.GetFileName(Path.GetDirectoryName(AssetDatabase.GetAssetPath(m.shader)));
                    if (copy.IsLocked()) return false;
                    if (MaterialToShaderPropertyHash(copy, MaterialEditor.GetMaterialProperties(new Object[] { copy })) == parentHash)
                        copies.Remove(m);
                }
                return true;
            }

            // A variant does not see its parent's override tags, and those hold the lock's state: the original
            // shader, the textures the lock took out and which properties are animated
            static void CopyLockTags(Material variant, Material copy)
            {
                HashSet<string> own = new HashSet<string>(OwnTagNames(copy));
                HashSet<string> assigned = new HashSet<string>();
                SerializedProperty textures = new SerializedObject(copy).FindProperty("m_SavedProperties.m_TexEnvs");
                for (int i = 0; i < textures.arraySize; i++)
                {
                    SerializedProperty slot = textures.GetArrayElementAtIndex(i);
                    if (slot.FindPropertyRelative("second.m_Texture").objectReferenceValue != null) assigned.Add(slot.FindPropertyRelative("first").stringValue);
                }

                for (Material parent = variant.parent; parent != null; parent = parent.parent)
                {
                    foreach (string tag in OwnTagNames(parent))
                    {
                        string slot = tag.StartsWith("_stripped_tex_", StringComparison.Ordinal) ? tag.Substring("_stripped_tex_".Length)
                            : tag.StartsWith("_stripped_st_", StringComparison.Ordinal) ? tag.Substring("_stripped_st_".Length) : null;
                        // A texture the variant assigns itself wins over the one the parent's lock put away
                        if (slot != null && assigned.Contains(slot)) continue;
                        bool lockState = slot != null || tag == TAG_ORIGINAL_SHADER || tag == TAG_ORIGINAL_SHADER_GUID || tag == TAG_LOCKED_RENAME_SUFFIX
                            || tag == "OriginalKeywords" || tag.EndsWith(AnimatedTagSuffix, StringComparison.Ordinal);
                        if (lockState && own.Add(tag)) copy.SetOverrideTag(tag, parent.GetTag(tag, false, string.Empty));
                    }
                }
            }

            static List<string> OwnTagNames(Material material)
            {
                List<string> names = new List<string>();
                SerializedProperty it = new SerializedObject(material).GetIterator();
                while (it.Next(true))
                {
                    if (it.name != "stringTagMap") continue;
                    for (int i = 0; i < it.arraySize; i++) names.Add(it.GetArrayElementAtIndex(i).displayName);
                    break;
                }
                return names;
            }
        }
#endif

#if VRC_SDK_VRCSDK3
        public class LockMaterialsOnWorldUpload : IVRCSDKBuildRequestedCallback
        {
            public int callbackOrder => 100;

            bool IVRCSDKBuildRequestedCallback.OnBuildRequested(VRCSDKRequestedBuildType requestedBuildType)
            {
                if (Config.Instance.enableDeveloperMode && Config.Instance.disableUnlockedShaderStrippingOnBuild)
                    return true;
                List<Material> materials = new List<Material>();
                if (requestedBuildType == VRCSDKRequestedBuildType.Scene)
                {
                    if (Helpers.ObjectExtensions.FindObjects<VRC_SceneDescriptor>(false).Length > 0){
                        // Include inactive objects and animation-swapped materials
                        IEnumerable<GameObject> roots = Enumerable.Range(0, UnityEngine.SceneManagement.SceneManager.sceneCount)
                            .Select(UnityEngine.SceneManagement.SceneManager.GetSceneAt)
                            .Where(scene => scene.isLoaded)
                            .SelectMany(scene => scene.GetRootGameObjects());
                        materials.AddRange(global::Thry.ThryEditor.TexturePacker.PackedTextureBuildPreparation.CollectMaterials(roots));
                        if (RenderSettings.skybox != null) materials.Add(RenderSettings.skybox);
                    }
                    return SetLockedForAllMaterialsInternal(materials, 1, showProgressbar: true, showDialog: PersistentData.Get<bool>("ShowLockInDialog", true), allowCancel: false);
                }
                return true;
            }
        }
#endif
#endregion

#region Stripping
        
        // Traceback shaders that failed to lock. Used in Console Output in an event Unlocked Shaders were removed. Helps with debugging.
        private static readonly Dictionary<string, HashSet<string>> s_strippedSceneMaterialTrace = new Dictionary<string, HashSet<string>>();
        private static string GetHierarchyPath(Transform t)
        {
            if (t == null) return "<null>";
            string path = t.name;
            while (t.parent != null)
            {
                t = t.parent;
                path = t.name + "/" + path;
            }
            return path;
        }
        private static void CaptureSceneMaterials(Shader shader)
        {
            if (shader == null) return;

            // Runs per snippet; scan the renderers once per shader
            if (s_strippedSceneMaterialTrace.ContainsKey(shader.name)) return;
            var set = new HashSet<string>();
            s_strippedSceneMaterialTrace.Add(shader.name, set);

            var renderers = Resources.FindObjectsOfTypeAll<Renderer>();
            foreach (var r in renderers)
            {
                if (r == null) continue;
                if (!r.gameObject.scene.IsValid() || !r.gameObject.scene.isLoaded) continue;

                var mats = r.sharedMaterials;
                if (mats == null) continue;

                foreach (var m in mats)
                {
                    if (m == null) continue;
                    if (m.shader != shader) continue;

                    string matPath = AssetDatabase.GetAssetPath(m);
                    string matInfo = string.IsNullOrEmpty(matPath) ? $"{m.name} (Instance)" : $"{m.name} ({matPath})";

                    set.Add($"{GetHierarchyPath(r.transform)} -> {matInfo}");
                }
            }
        }

        const string DidStripUnlockedShadersSessionStateKey = "ShaderOptimizerDidStripUnlockedShaders";
        public class StripUnlockedShadersFromBuild : UnityEditor.Build.IPreprocessShaders
        {
            // Thanks to z3y for this function
            public int callbackOrder => 4;

            public void OnProcessShader(Shader shader, UnityEditor.Rendering.ShaderSnippetData snippet, IList<UnityEditor.Rendering.ShaderCompilerData> data)
            {
                // Don't strip if the user disabled it (developer mode only)
                if(Config.Instance.enableDeveloperMode && Config.Instance.disableUnlockedShaderStrippingOnBuild)
                    return;

                // Strip shaders from the build under the following conditions:
                // - Has the property "shader_is_using_thry_editor", which should be present on all shaders using ThryEditor (even if it's not using the optimizer)
                // - Has the property "_ShaderOptimizerEnabled", indicating the shader is using the optimizer
                // - Doesn't have a name starting with "Hidden/Locked/", indicating the shader is unlocked
                bool shouldStrip = shader.FindPropertyIndex("shader_is_using_thry_editor") >= 0 && shader.FindPropertyIndex("_ShaderOptimizerEnabled") >= 0 && !shader.IsLocked();

                if (shouldStrip)
                {
                    CaptureSceneMaterials(shader); // Catch unlocked materials.
                    // Try to warn the user if there's an unlocked shader
                    if (!SessionState.GetBool(DidStripUnlockedShadersSessionStateKey, false))
                    {
                        EditorUtility.DisplayDialog("Shader Optimizer: Unlocked Shader",
                            "An Unlocked shader was found and was removed from the build. This will cause pink materials.\n" +
                            "Please check the Console for more details.\n" +
                            "If this happens again, please report the issue via GitHub or Discord!",
                            "OK");
                        SessionState.SetBool(DidStripUnlockedShadersSessionStateKey, true);
                    }

                    data.Clear();
                }
            }
        }

        [InitializeOnLoad]
        public static class ResetStrippedShaderWarning
        {
            static ResetStrippedShaderWarning()
            {
                EditorApplication.update -= ResetWarning;
                EditorApplication.update += ResetWarning;
            }

            private static void ResetWarning()
            {
                if (SessionState.GetBool(DidStripUnlockedShadersSessionStateKey, false))
                {
                    foreach (var kvp in s_strippedSceneMaterialTrace)
                    {
                        string shaderName = kvp.Key;
                        var entries = kvp.Value;

                        if (entries == null || entries.Count == 0) continue;

                        ThryLogger.LogErr($"Unlocked shader, {shaderName}, found in\n" + string.Join("\n", entries.OrderBy(e => e)));
                    }
                    s_strippedSceneMaterialTrace.Clear();

                    ThryLogger.LogErr($"Unlocked shaders were found and removed from the build. Materials will be pink. Please open the Console for instructions and traceback details.\n" + "Try using Thry -> Materials -> Lock All on hierarchy items to ensure all materials are locked. Some materials may get overlooked if you are doing material swap animations!\n" + "If this happens again, please take a full screenshot of the Console with the traceback messages printed here and report the issue via GitHub or Discord!");

                    SessionState.SetBool(DidStripUnlockedShadersSessionStateKey, false);
                }
            }
        }
#endregion

        public static string GetOptimizerPropertyName(Shader shader)
        {
            if (IsShaderUsingThryOptimizer(shader) == false) return null;

            return shaderThryOptimizerPropertyName[shader];
        }

        private static Dictionary<Shader, string> shaderThryOptimizerPropertyName = new Dictionary<Shader, string>();
        private static Dictionary<Shader, bool> isShaderUsingThryOptimizer = new Dictionary<Shader, bool>();
        public static bool IsShaderUsingThryOptimizer(Shader shader)
        {
            if (shader == null) return false;
            
            if (isShaderUsingThryOptimizer.ContainsKey(shader))
            {
                return isShaderUsingThryOptimizer[shader];
            }
            SerializedObject shaderObject = new SerializedObject(shader);
            SerializedProperty props = shaderObject.FindProperty("m_ParsedForm.m_PropInfo.m_Props");
            if (props != null)
            {
                foreach (SerializedProperty p in props)
                {
                    SerializedProperty at = p.FindPropertyRelative("m_Attributes");
                    if (at.arraySize > 0)
                    {
                        if (at.GetArrayElementAtIndex(0).stringValue == "ThryShaderOptimizerLockButton")
                        {
                            //Debug.Log(shader.name + " found to use optimizer ");
                            isShaderUsingThryOptimizer[shader] = true;
                            shaderThryOptimizerPropertyName[shader] = p.displayName;
                            return true;
                        }
                    }
                }
            }
            isShaderUsingThryOptimizer[shader] = false;
            return false;
        }

        /// <summary>
        /// Determines whether the specified shader is broken.
        /// </summary>
        /// <returns><see langword="true"/> if the shader is <see langword="null"/> or its name is "Hidden/InternalErrorShader";
        /// otherwise, <see langword="false"/>.</returns>
        public static bool IsShaderBroken(Shader shader)
        {
            return shader == null || shader.name == "Hidden/InternalErrorShader";
        }

        private static bool IsShaderLockedInternal(Shader shader)
        {
            string propertyName = GetOptimizerPropertyName(shader);

            // Shader optimizer property is set to 1 on locked variants
            return propertyName != null &&
                shader.GetPropertyDefaultFloatValue(shader.FindPropertyIndex(propertyName)) == 1;
        }

        /// <summary>
        /// Determines whether the specified shader is locked based on its optimizer property.
        /// </summary>
        public static bool IsShaderLocked(Shader shader)
        {
            // If null or broken, there's nothing we can test
            if (shader.IsBroken()) return false;

            // Check optimizer property
            return IsShaderLockedInternal(shader);
        }

        /// <summary>
        /// Check if a material's shader is locked, or if it's missing but the material indicates it was locked.
        /// </summary>
        public static bool IsMaterialLocked(Material material)
        {
            if (material == null) return false;

            // The material is using a broken shader, test tags to tell if it was locked
            if (material.shader.IsBroken())
            {
                // Lost its section shader, which bakes nothing. SectionLock.RepairIfBroken puts the original back.
                // A material that was really locked also has the users tag, whatever the section tag says.
                if (!string.IsNullOrEmpty(material.GetTag(SectionLock.TAG_SECTION_SOURCE, false, string.Empty))
                    && string.IsNullOrEmpty(material.GetTag(TAG_ALL_MATERIALS_GUIDS_USING_THIS_LOCKED_SHADER, false, string.Empty))) return false;

                Shader originalShader = GetOriginalShader(material, false);
                // The original shader was not found (or somehow returned the internal error shader), check if
                // the material has the locked GUIDs tag
                if (originalShader.IsBroken())
                    return !string.IsNullOrEmpty(material.GetTag(TAG_ALL_MATERIALS_GUIDS_USING_THIS_LOCKED_SHADER, false, string.Empty));

                // The original shader was found, test if it is a thry-optimizer shader since the original
                // shader tags sometimes contain erroneous data pointing to Unity shaders
                return IsShaderUsingThryOptimizer(originalShader);
            }

            // Internal call to skip checking "IsBroken"
            return IsShaderLockedInternal(material.shader);
        }
    }
}
