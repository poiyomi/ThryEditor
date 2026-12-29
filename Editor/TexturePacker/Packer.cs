using System;
using System.IO;
using System.Linq;
using Thry.ThryEditor.Helpers;
using UnityEditor;
using UnityEngine;

namespace Thry.ThryEditor.TexturePacker
{
    public class Packer
    {
        static ComputeShader s_computeShader;
        static ComputeShader PackShader
        {
            get
            {
                if (s_computeShader == null)
                {
                    s_computeShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(AssetDatabase.GUIDToAssetPath("56f54c5664777a747b2552701571174d"));
                }
                return s_computeShader;
            }
        }

        public static Color GetColor(TextureChannelIn c)
        {
            switch (c)
            {
                case TextureChannelIn.R: return Color.red;
                case TextureChannelIn.G: return Color.green;
                case TextureChannelIn.B: return Color.blue;
                case TextureChannelIn.A: return Color.white;
                case TextureChannelIn.Max: return Color.yellow;
                default: return Color.black;
            }
        }

        public static Color GetColor(TextureChannelOut c)
        {
            switch (c)
            {
                case TextureChannelOut.R: return Color.red;
                case TextureChannelOut.G: return Color.green;
                case TextureChannelOut.B: return Color.blue;
                case TextureChannelOut.A: return Color.white;
                default: return Color.black;
            }
        }

        public static void DetermineOutputResolution(TexturePackerConfig config)
        {
            if (config.FileOutput.CustomResolution)
            {
                int maximum = Mathf.Min(8192, Mathf.Max(1, SystemInfo.maxTextureSize));
                config.FileOutput.Resolution = new Vector2Int(Mathf.Clamp(config.FileOutput.Resolution.x, 1, maximum),
                    Mathf.Clamp(config.FileOutput.Resolution.y, 1, maximum));
                return;
            }
            int width = 0;
            int height = 0;
            int sizeSource = config.FileOutput.SizeSource;
            if (sizeSource > 0 && sizeSource <= config.Sources.Length)
            {
                config.Sources[sizeSource - 1].FindMaxSize(ref width, ref height);
                if (width > 0)
                {
                    float scale = Mathf.Min(1, 8192f / Mathf.Max(width, height));
                    config.FileOutput.Resolution = new Vector2Int(Mathf.Max(1, Mathf.RoundToInt(width * scale)), Mathf.Max(1, Mathf.RoundToInt(height * scale)));
                    return;
                }
            }
            foreach (PackerSource source in config.Sources)
            {
                source.FindMaxSize(ref width, ref height);
            }
            if (width == 0 && config.Sources.Any(source => source.InputType == InputType.Gradient)) width = height = 512;
            // round up to nearest power of 2
            width = Mathf.NextPowerOfTwo(width);
            height = Mathf.NextPowerOfTwo(height);
            // clamp to max size of 4096
            width = Mathf.Clamp(width, 16, 4096);
            height = Mathf.Clamp(height, 16, 4096);
            config.FileOutput.Resolution = new Vector2Int(width, height);
        }

        public static void DeterminePathAndFileNameIfEmpty(TexturePackerConfig config, bool forceOverwrite = false)
        {
            foreach (PackerSource s in config.Sources)
            {
                if (s.Texture != null)
                {
                    string path = AssetDatabase.GetAssetPath(s.Texture);
                    if (string.IsNullOrWhiteSpace(path))
                        continue;
                    if (string.IsNullOrWhiteSpace(config.FileOutput.SaveFolder) || forceOverwrite)
                        config.FileOutput.SaveFolder = Path.GetDirectoryName(path);
                    if (string.IsNullOrWhiteSpace(config.FileOutput.FileName) || forceOverwrite)
                        config.FileOutput.FileName = Path.GetFileNameWithoutExtension(path) + "_packed";
                    break;
                }
            }
        }

        public static void DetermineImportSettings(TexturePackerConfig config)
        {
            config.FileOutput.ColorSpace = ColorSpace.Gamma;
            config.FileOutput.FilterMode = FilterMode.Bilinear;
            foreach (PackerSource s in config.Sources)
            {
                if (DetermineImportSettings(config, s))
                    break;
            }
        }

        static bool DetermineImportSettings(TexturePackerConfig config, PackerSource s)
        {
            if (s.Texture != null)
            {
                string path = AssetDatabase.GetAssetPath(s.Texture);
                if (path == null)
                    return false;
                TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer != null)
                {
                    config.FileOutput.ColorSpace = importer.sRGBTexture ? ColorSpace.Gamma : ColorSpace.Linear;
                    config.FileOutput.FilterMode = importer.filterMode;
                    // Match the source; enabling it dilates RGB under clear alpha
                    config.FileOutput.AlphaIsTransparency = importer.alphaIsTransparency;
                    return true;
                }
            }
            return false;
        }

        internal static Texture2D BakeGradient(Gradient gradient, Vector2Int size, bool radial, float angle, bool evenLab)
        {
            RequireSupportedHardware();
            int width = Mathf.Clamp(size.x, 1, 8192), height = Mathf.Clamp(size.y, 1, 8192), steps = Mathf.Max(width, height);
            Texture2D ramp = Converter.GradientToTexture(gradient, steps, 1, false, linear: true, evenLab: evenLab);
            RenderTexture target = RenderTexture.GetTemporary(new RenderTextureDescriptor(width, height, RenderTextureFormat.ARGB64, 0) { sRGB = false, enableRandomWrite = true });
            RenderTexture previousActive = RenderTexture.active;
            try
            {
                int kernel = PackShader.FindKernel("CS_Gradient");
                PackShader.SetTexture(kernel, "Result", target);
                PackShader.SetTexture(kernel, "Gradient_Ramp", ramp);
                PackShader.SetFloat("Width", width);
                PackShader.SetFloat("Height", height);
                PackShader.SetFloat("Gradient_Steps", steps);
                PackShader.SetFloat("Gradient_Radial", radial ? 1 : 0);
                PackShader.SetVector("Gradient_Direction", new Vector2(Mathf.Cos(angle * Mathf.Deg2Rad), Mathf.Sin(angle * Mathf.Deg2Rad)));
                PackShader.Dispatch(kernel, (width + 7) / 8, (height + 7) / 8, 1);
                RenderTexture.active = target;
                var texture = new Texture2D(width, height, TextureFormat.RGBA64, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                texture.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                texture.Apply();
                return texture;
            }
            finally
            {
                RenderTexture.active = previousActive;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.DestroyImmediate(ramp);
            }
        }

        public static Texture2D Pack(TexturePackerConfig config)
        {
            using (PackerSource.KeepDecodedSources(config.Sources)) return PackInternal(config);
        }

        static Texture2D PackInternal(TexturePackerConfig config)
        {
            RequireSupportedHardware();
            DetermineOutputResolution(config);
            foreach (PackerSource source in config.Sources)
            {
                source.UpdateGradientTexture(config.FileOutput.Resolution);
                source.UpdateColorTexture();
            }

            if (config.ImageAdjust == null)
            {
                config.ImageAdjust = new ImageAdjust();
            }
            int width = config.FileOutput.Resolution.x;
            int height = config.FileOutput.Resolution.y;


            RenderTexture target = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB64, RenderTextureReadWrite.Linear);
            target.enableRandomWrite = true;
            target.filterMode = config.FileOutput.FilterMode;

            RenderTexture filterInput = null;
            RenderTexture ownedTarget = target;
            RenderTexture ownedFilter = null;
            RenderTexture previousActive = RenderTexture.active;
            Texture2D atlas = null;
            bool completed = false;
            ComputeBuffer connectionsBuffer = null;
            ComputeBuffer outputsBuffer = null;
            Texture2D[] inputs = new Texture2D[config.Sources.Length];
            FilterMode[] inputFilters = new FilterMode[inputs.Length];
            TextureWrapMode[] inputWraps = new TextureWrapMode[inputs.Length];
            Vector4[] inputFits = new Vector4[16];

            // Must wrap the following in a try/finally to prevent memory leaks. Otherwise,
            // connectionsBuffer and outputsBuffer are released into memory, which can
            // stack up very quickly. Additionally, RenderTextures target and optional
            // filterInput can also be leaked if left unpatched. Yikes!
            try
            {
                target.Create();
                PackShader.SetTexture(0, "Result", target);
                PackShader.SetFloat("Width", width);
                PackShader.SetFloat("Height", height);

                PackShader.SetFloat("Rotation", config.ImageAdjust.Rotation / 360f * 2f * Mathf.PI);
                PackShader.SetVector("Scale", config.ImageAdjust.Scale);
                PackShader.SetVector("Offset", config.ImageAdjust.Offset);
                PackShader.SetFloat("Hue", config.ImageAdjust.Hue);
                PackShader.SetFloat("Saturation", config.ImageAdjust.Saturation);
                PackShader.SetFloat("Brightness", config.ImageAdjust.Brightness);

                // Set Compute Shader Properties
                connectionsBuffer = new ComputeBuffer(config.Connections.Count + 1, System.Runtime.InteropServices.Marshal.SizeOf(typeof(Connection)));
                connectionsBuffer.SetData(config.Connections.ToArray());
                PackShader.SetBuffer(0, "Connections", connectionsBuffer);
                PackShader.SetInt("ConnectionCount", config.Connections.Count);

                outputsBuffer = new ComputeBuffer(config.Targets.Length, System.Runtime.InteropServices.Marshal.SizeOf(typeof(OutputTarget)));
                outputsBuffer.SetData(config.Targets);
                PackShader.SetBuffer(0, "OutputChannels", outputsBuffer);

                string inputNameFormat = GetInputsNameFormat();
                for (int i = 0; i < config.Sources.Length; i++)
                {
                    Texture2D input = config.Sources[i].ComputeShaderTexture;
                    if (input != null && input != Texture2D.whiteTexture)
                    {
                        inputs[i] = input; inputFilters[i] = input.filterMode; inputWraps[i] = input.wrapMode;
                        input.filterMode = config.Sources[i].FilterMode;
                        if (config.Sources[i].InputType == InputType.Texture && config.Sources[i].Fit != SourceFit.Stretch)
                        {
                            inputFits[i] = new Vector4((int)config.Sources[i].Fit, input.width, input.height, 0);
                            if (config.Sources[i].Fit == SourceFit.Tile) input.wrapMode = TextureWrapMode.Repeat;
                        }
                    }
                    PackShader.SetTexture(0, string.Format(inputNameFormat, i), input);
                }
                for (int i = config.Sources.Length; i < 16; i++)
                {
                    PackShader.SetTexture(0, string.Format(inputNameFormat, i), Texture2D.blackTexture); // dummy textures for unused slots
                }
                PackShader.SetVectorArray("InputFit", inputFits);
                // Vectors because int and float arrays are broken in compute shaders
                PackShader.SetVectorArray("InputTextureIsValid", config.Sources.Select(s => s.ComputeShaderTextureIsValid ? Vector4.one : Vector4.zero).ToArray());

                PackShader.Dispatch(0, width / 8 + 1, height / 8 + 1, 1);

                if (config.KernelPreset != KernelPreset.None && config.KernelSettings != null && config.KernelSettings.Loops > 0)
                {
                    // Settings Vector4s instead of floats because the SetFloats function is broken
                    float[] kernelNone = KernelSettings.GetKernelPreset(KernelPreset.None, false);
                    PackShader.SetVectorArray("Kernel_X", config.KernelSettings.X.Select((f, i) => new Vector4(Mathf.Lerp(kernelNone[i], f, config.KernelSettings.Strength), 0, 0, 0)).ToArray());
                    var kernelY = config.KernelSettings.SplitVerticalHorizontal ? config.KernelSettings.Y : config.KernelSettings.X;
                    PackShader.SetVectorArray("Kernel_Y", kernelY.Select((f, i) => new Vector4(Mathf.Lerp(kernelNone[i], f, config.KernelSettings.Strength), 0, 0, 0)).ToArray());
                    PackShader.SetBool("Kernel_Grayscale", config.KernelSettings.GrayScale);
                    PackShader.SetBool("Kernel_TwoPass", config.KernelSettings.TwoPass);
                    PackShader.SetVector("Kernel_Channels", new Vector4(config.KernelSettings.Channels[0] ? 1 : 0, config.KernelSettings.Channels[1] ? 1 : 0, config.KernelSettings.Channels[2] ? 1 : 0, config.KernelSettings.Channels[3] ? 1 : 0));

                    // define the opposite way, because each loop flips it
                    RenderTexture filterTarget = target;

                    filterInput = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB64, RenderTextureReadWrite.Linear);
                    ownedFilter = filterInput;
                    filterInput.enableRandomWrite = true;
                    filterInput.filterMode = config.FileOutput.FilterMode;
                    filterInput.Create();

                    for (int i = 0; i < config.KernelSettings.Loops; i++)
                    {
                        RenderTexture temp = filterInput;
                        filterInput = filterTarget;
                        filterTarget = temp;

                        PackShader.SetTexture(1, "Kernel_Input", filterInput);
                        PackShader.SetTexture(1, "Result", filterTarget);
                        PackShader.Dispatch(1, width / 8 + 1, height / 8 + 1, 1);
                    }

                    target = filterTarget;
                }

                atlas = new Texture2D(width, height, TextureFormat.RGBA64, true, config.FileOutput.ColorSpace == ColorSpace.Linear);
                RenderTexture.active = target;
                atlas.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                atlas.filterMode = config.FileOutput.FilterMode;
                atlas.wrapMode = TextureWrapMode.Clamp;
                atlas.alphaIsTransparency = config.FileOutput.AlphaIsTransparency;
                atlas.Apply();
                completed = true;
                return atlas;
            }
            finally
            {
                connectionsBuffer?.Release();
                outputsBuffer?.Release();
                for (int i = inputs.Length - 1; i >= 0; i--) if (inputs[i] != null) { inputs[i].filterMode = inputFilters[i]; inputs[i].wrapMode = inputWraps[i]; }
                RenderTexture.active = previousActive;
                if (!completed && atlas != null) UnityEngine.Object.DestroyImmediate(atlas);
                if (ownedTarget != null) { ownedTarget.Release(); UnityEngine.Object.DestroyImmediate(ownedTarget); }
                if (ownedFilter != null) { ownedFilter.Release(); UnityEngine.Object.DestroyImmediate(ownedFilter); }
            }
        }

        static string GetInputsNameFormat()
        {
            switch (SystemInfo.graphicsDeviceType)
            {
                case UnityEngine.Rendering.GraphicsDeviceType.Metal:
                case UnityEngine.Rendering.GraphicsDeviceType.Vulkan:
                case UnityEngine.Rendering.GraphicsDeviceType.OpenGLCore:
#if !UNITY_2023_1_OR_NEWER
                case UnityEngine.Rendering.GraphicsDeviceType.OpenGLES2:
#endif
                case UnityEngine.Rendering.GraphicsDeviceType.OpenGLES3:
                    return "Inputs_{0}_";
                default:
                    return "Inputs[{0}]";
            }
        }

        #region Channel Unpacker



        static void ExportChannel(Texture2D input, RenderTexture renderTex, Vector4 lerpR, Vector4 lerpG, Vector4 lerpB, Vector4 lerpA, Vector4 add, string namePostfix, TexturePackerConfig config)
        {
            PackShader.SetVector("Channels_Strength_R", lerpR);
            PackShader.SetVector("Channels_Strength_G", lerpG);
            PackShader.SetVector("Channels_Strength_B", lerpB);
            PackShader.SetVector("Channels_Strength_A", lerpA);
            PackShader.SetVector("Channels_Add", add);
            PackShader.Dispatch(2, (input.width + 7) / 8, (input.height + 7) / 8, 1);

            Texture2D tex = new Texture2D(renderTex.width, renderTex.height, TextureFormat.RGBA64, true, config.FileOutput.ColorSpace == ColorSpace.Linear);
            var previousActive = RenderTexture.active;
            try
            {
            RenderTexture.active = renderTex;
            tex.ReadPixels(new Rect(0, 0, renderTex.width, renderTex.height), 0, 0);
            tex.filterMode = renderTex.filterMode;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.alphaIsTransparency = false;
            tex.Apply();

            Save(tex, config, overwriteName: config.FileOutput.FileName + namePostfix, storeConfig: false);
            }
            finally { RenderTexture.active = previousActive; UnityEngine.Object.DestroyImmediate(tex); }
        }

        public static void ExportChannels(Texture2D input, TexturePackerConfig config, bool[] exportChannels, bool exportAsBlackAndWhite)
        {
            RequireSupportedHardware();
            RenderTexture target = new RenderTexture(input.width, input.height, 24, RenderTextureFormat.ARGB64, RenderTextureReadWrite.Linear);
            target.enableRandomWrite = true;
            target.filterMode = input.filterMode;
            var previousActive = RenderTexture.active;
            try
            {
                target.Create();
                PackShader.SetTexture(2, "Unpacker_Input", input);
                PackShader.SetTexture(2, "Result", target);

                Vector4 r = new Vector4(1, 0, 0, 0);
                Vector4 g = new Vector4(0, 1, 0, 0);
                Vector4 b = new Vector4(0, 0, 1, 0);
                Vector4 a = new Vector4(0, 0, 0, 1);
                Vector4 none = new Vector4(0, 0, 0, 0);
                Vector4 addAlpha = new Vector4(0, 0, 0, 1);
                if (exportAsBlackAndWhite)
                {
                    if (exportChannels[0])
                        ExportChannel(input, target, r, r, r, none, addAlpha, "_R", config);
                    if (exportChannels[1])
                        ExportChannel(input, target, g, g, g, none, addAlpha, "_G", config);
                    if (exportChannels[2])
                        ExportChannel(input, target, b, b, b, none, addAlpha, "_B", config);
                    if (exportChannels[3])
                        ExportChannel(input, target, a, a, a, none, addAlpha, "_A", config);
                }
                else
                {
                    if (exportChannels[0])
                        ExportChannel(input, target, r, none, none, none, addAlpha, "_R", config);
                    if (exportChannels[1])
                        ExportChannel(input, target, none, g, none, none, addAlpha, "_G", config);
                    if (exportChannels[2])
                        ExportChannel(input, target, none, none, b, none, addAlpha, "_B", config);
                    if (exportChannels[3])
                        ExportChannel(input, target, none, none, none, a, none, "_A", config);
                }
            }
            finally
            {
                RenderTexture.active = previousActive;
                target.Release(); UnityEngine.Object.DestroyImmediate(target);
            }
        }

        #endregion

        #region Save

        public static void RequireSupportedHardware()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGB64)
                || !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGB64))
                throw new NotSupportedException("Texture packing requires compute shaders and a writable 16-bit RGBA render texture. Use a supported graphics device/API.");
            if (PackShader == null) throw new InvalidOperationException("The texture packing shader is missing. Reimport the shader package before packing textures.");
        }

        public static TextureImporter Save(Texture2D texture, TexturePackerConfig config, string overwriteName = null, bool storeConfig = true, Action<int, int> onPngShrunk = null)
        {
            config.RequireResolvedSources();
            string path;
            if (!string.IsNullOrWhiteSpace(overwriteName))
            {
                path = Path.Combine(config.FileOutput.SaveFolder, overwriteName + config.FileOutput.SaveType.GetTypeEnding());
            }
            else
            {
                path = Path.Combine(config.FileOutput.SaveFolder, config.FileOutput.FileName + config.FileOutput.SaveType.GetTypeEnding());
            }
            path = path.Replace('\\', '/');
            var absolute = Path.GetFullPath(path);
            var assets = Path.GetFullPath(Application.dataPath) + Path.DirectorySeparatorChar;
            if (!absolute.StartsWith(assets, Application.platform == RuntimePlatform.WindowsEditor ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                EditorUtility.DisplayDialog("Choose an asset folder", "Save the packed texture inside this project's Assets folder.", "OK");
                return null;
            }
            path = CanonicalAssetPath("Assets/" + absolute.Substring(assets.Length).Replace('\\', '/'));
            if (File.Exists(path))
            {
                // open dialog
                if (!EditorUtility.DisplayDialog("File already exists", "Do you want to overwrite the file?", "Yes", "No"))
                {
                    return null;
                }
            }
            byte[] bytes = null;
            switch (config.FileOutput.SaveType)
            {
                case SaveType.PNG:
                    bytes = texture.EncodeToPNG();
                    if (config.FileOutput.SmallerPng)
                    {
                        int before = bytes.Length;
                        bytes = PngOptimizer.Shrink(bytes);
                        if (bytes.Length < before) onPngShrunk?.Invoke(before, bytes.Length);
                    }
                    break;
                case SaveType.JPG: bytes = texture.EncodeToJPG(config.FileOutput.SaveQuality); break;
                case SaveType.EXR: bytes = texture.EncodeToEXR(); break;
                case SaveType.TGA: bytes = texture.EncodeToTGA(); break;
            }
            return AtomicTextureExport.Write(path, bytes, assetPath =>
            {
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
                if (importer == null) throw new IOException("No texture importer was created for " + assetPath + ".");
                importer.streamingMipmaps = true;
                importer.sRGBTexture = config.FileOutput.ColorSpace == ColorSpace.Gamma;
                importer.filterMode = config.FileOutput.FilterMode;
                importer.alphaIsTransparency = config.FileOutput.AlphaIsTransparency;
                importer.textureCompression = TextureImporterCompression.Compressed;
                int maximum = Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.Max(texture.width, texture.height)), 32, 16384);
                importer.maxTextureSize = maximum;
                TextureImporterFormat format = importer.DoesSourceTextureHaveAlpha() ?
                    Config.Instance.texturePackerCompressionWithAlphaOverwrite : Config.Instance.texturePackerCompressionNoAlphaOverwrite;
                importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings
                { name = "Standalone", overridden = format != TextureImporterFormat.Automatic, maxTextureSize = maximum, format = format });
                if (storeConfig) config.SaveToImporter(importer);
                // Channel exports must not reopen as the pack
                else if (importer.userData.StartsWith("ThryTexturePackerConfig:")) importer.userData = "";
                importer.SaveAndReimport();
                if (AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath) == null) throw new IOException("The exported texture could not be loaded at " + assetPath + ".");
                return importer;
            });
        }

        static string CanonicalAssetPath(string path)
        {
            // Unity resolves asset paths without case sensitivity, even on Linux.
            // Reuse existing spelling before creating any directories or checking for overwrite.
            string existing = AssetDatabase.GetAssetPath(AssetDatabase.LoadMainAssetAtPath(path));
            if (!string.IsNullOrEmpty(existing)) return existing;
            string suffix = Path.GetFileName(path);
            string folder = Path.GetDirectoryName(path).Replace('\\', '/');
            while (!string.IsNullOrEmpty(folder))
            {
                existing = AssetDatabase.GetAssetPath(AssetDatabase.LoadMainAssetAtPath(folder));
                if (!string.IsNullOrEmpty(existing) && AssetDatabase.IsValidFolder(existing)) return existing + "/" + suffix;
                suffix = Path.GetFileName(folder) + "/" + suffix;
                folder = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            }
            return path;
        }
        #endregion
    }
}
