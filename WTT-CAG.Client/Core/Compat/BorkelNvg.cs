using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using BepInEx.Bootstrap;
using UnityEngine;

namespace WTT_CAG.Client.Core.Compat;

// Link to Borkel's Realistic NVGs, by reflection so CAG loads without it. Api: his external API is there. Available
// without Api: an older version, where tube positions are read from his material and CAG draws the iris itself.
// Never patches his plugin or writes to his fields.
internal static class BorkelNvg
{
    public const string Guid = "com.borkel.nvgmasks";
    public const int MaxTubes = 4;

    // The API version CAG is written against.
    private const int SupportedApiVersion = 1;

    private const string RendererTypeName = "BorkelRNVG.Controllers.RealisticNightVisionRenderer";

    // One tube on screen. Center is in screen UV (0-1), Radius in screen heights.
    public struct Tube
    {
        public bool Enabled;
        public Vector2 Center;
        public float Radius;
    }

    private static bool _checked;
    private static Type? _rendererType;
    private static Func<Component, Material>? _material;
    private static Func<Component, bool>? _nightVisionEnabled;

    // His public API, compiled into direct calls (no allocation per call).
    private static Func<Component, Camera, Vector4[], int[], int>? _getLensScreenCircles;
    private static Action<Component, object, int, float>? _setLensTransmission;
    private static Action<Component, object, int, float>? _setLensRelativeAperture;
    private static Action<Component, object, Texture>? _setDisplayTexture;
    private static Action<Component, object, int, float, float>? _setLensDisplay;
    private static Action<Component, object, Texture>? _setInjectionTexture;
    private static Action<Component, object, int, float, float, float>? _setLensInjection;
    private static Action<Component, object>? _clearOwner;

    // API 2: the goggle's own geometry (objective offsets, see-through eyepieces). Optional.
    private static Action<Component, object, int, Vector3>? _setLensObjectiveOffset;
    private static Action<Component, object, int, float, float>? _setLensSeeThrough;
    private static Action<Component, object, Color>? _setSeeThroughTint;
    private static Action<Component, object, Vector2>? _setViewOffset;
    private static readonly int ApiObjectiveId = Shader.PropertyToID("_LensObjectiveEnabled");

    private static readonly int LensCenter = Shader.PropertyToID("_LensCenter");
    private static readonly int OpticTextureScale = Shader.PropertyToID("_OpticTextureScale");
    private static readonly int OpticTextureAspect = Shader.PropertyToID("_OpticTextureAspect");
    private static readonly int LensEnabled = Shader.PropertyToID("_LensDefinitionEnabled");

    private static readonly int[] LensDefinition =
    [
        Shader.PropertyToID("_LensDefinition0"),
        Shader.PropertyToID("_LensDefinition1"),
        Shader.PropertyToID("_LensDefinition2"),
        Shader.PropertyToID("_LensDefinition3"),
    ];

    private static readonly Vector4[] Circles = new Vector4[MaxTubes];

    // Properties only the API's shader declares. His DLL and his shader bundle ship separately, so
    // a DLL with the API can still be drawing with an old bundle that ignores everything CAG sends.
    private static readonly int ApiTransmissionId = Shader.PropertyToID("_LensTransmission");
    private static readonly int ApiDisplayTexId = Shader.PropertyToID("_LensDisplayTex");
    private static readonly int ApiApertureMinId = Shader.PropertyToID("_LensApertureMin");
    private static int _checkedShaderId;
    private static bool _shaderHasApi;

    // Read-only, for the iris report: is his near-focus blur running, and its distances.
    private static PropertyInfo? _nearPassActive;
    private static FieldInfo? _sharpDistance;
    private static FieldInfo? _fullBlurDistance;

    // The renderer on each camera, by instance ID (null if that camera has none).
    private static readonly Dictionary<int, Component?> Renderers = new();

    // True once Check() found Borkel loaded and readable.
    public static bool Available { get; private set; }

    // True when his renderer has the external API CAG supports.
    public static bool Api { get; private set; }

    // True when his renderer also has API 2 (objective offsets, see-through eyepieces).
    public static bool GeometryApi { get; private set; }

    // Called once from Plugin.Awake, before any config is bound. CAG declares a soft dependency on
    // Borkel's GUID, so when he is installed BepInEx has already loaded him by now.
    public static bool Check()
    {
        if (_checked) { return Available; }

        _checked = true;
        Available = false;
        Api = false;

        if (!Chainloader.PluginInfos.TryGetValue(Guid, out var info) || info?.Instance == null)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Borkel's Realistic NVGs ({Guid}) is not installed - the Tarsier iris is turned off.");
            return false;
        }

        _rendererType = info.Instance.GetType().Assembly.GetType(RendererTypeName);

        if (_rendererType == null)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Borkel's Realistic NVGs {info.Metadata.Version} has no {RendererTypeName} - the Tarsier iris is turned off.");
            return false;
        }

        const BindingFlags instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        _nightVisionEnabled = Getter<bool>(_rendererType.GetProperty("NightVisionEnabled", instance));
        Api = BindApi(_rendererType);

        // Without the API, the tube layout is read from his material.
        _material = Getter<Material>(_rendererType.GetField("material", instance));

        _nearPassActive = _rendererType.GetProperty("NearPassActive", instance);
        _sharpDistance = _rendererType.GetField("sharpDistance", instance);
        _fullBlurDistance = _rendererType.GetField("fullBlurDistance", instance);

        var readable = _nightVisionEnabled != null && (Api || _material != null);

        if (!readable)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Borkel's Realistic NVGs {info.Metadata.Version} is a version CAG can't read - the Tarsier iris is turned off.");
            _rendererType = null;
            Api = false;
            return false;
        }

        Available = true;
        Plugin.logger!.LogInfo(Api
            ? $"[WTT-CAG] Borkel's Realistic NVGs {info.Metadata.Version} found with its external API - the Tarsier iris and the fused goggles' display go through his renderer."
            : $"[WTT-CAG] Borkel's Realistic NVGs {info.Metadata.Version} found without the external API - CAG reads his tube layout and draws the Tarsier iris itself.");
        return true;
    }

    // Binds the public API if his renderer declares ExternalApiVersion >= SupportedApiVersion and
    // every method CAG calls is there with the expected signature.
    private static bool BindApi(Type renderer)
    {
        var versionField = renderer.GetField("ExternalApiVersion", BindingFlags.Public | BindingFlags.Static);

        if (versionField?.IsLiteral != true || versionField.GetRawConstantValue() is not int version || version < SupportedApiVersion)
        {
            return false;
        }

        try
        {
            _getLensScreenCircles = Bind<Func<Component, Camera, Vector4[], int[], int>>(renderer, "GetLensScreenCircles", typeof(Camera), typeof(Vector4[]), typeof(int[]));
            _setLensTransmission = Bind<Action<Component, object, int, float>>(renderer, "SetLensTransmission", typeof(object), typeof(int), typeof(float));
            _setLensRelativeAperture = Bind<Action<Component, object, int, float>>(renderer, "SetLensRelativeAperture", typeof(object), typeof(int), typeof(float));
            _setDisplayTexture = Bind<Action<Component, object, Texture>>(renderer, "SetDisplayTexture", typeof(object), typeof(Texture));
            _setLensDisplay = Bind<Action<Component, object, int, float, float>>(renderer, "SetLensDisplay", typeof(object), typeof(int), typeof(float), typeof(float));
            _setInjectionTexture = Bind<Action<Component, object, Texture>>(renderer, "SetInjectionTexture", typeof(object), typeof(Texture));
            _setLensInjection = Bind<Action<Component, object, int, float, float, float>>(renderer, "SetLensInjection", typeof(object), typeof(int), typeof(float), typeof(float), typeof(float));
            _clearOwner = Bind<Action<Component, object>>(renderer, "ClearOwner", typeof(object));
            BindGeometryApi(renderer, version);
            return true;
        }
        catch (Exception e)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Borkel's renderer says API version {version} but a method didn't match ({e.Message}) - using the read-only fallback.");
            return false;
        }
    }

    // API 2 is optional: without it the goggles just keep their objectives in line and their
    // eyepieces opaque.
    private static void BindGeometryApi(Type renderer, int version)
    {
        GeometryApi = false;

        if (version < 2) { return; }

        try
        {
            _setLensObjectiveOffset = Bind<Action<Component, object, int, Vector3>>(renderer, "SetLensObjectiveOffset", typeof(object), typeof(int), typeof(Vector3));
            _setLensSeeThrough = Bind<Action<Component, object, int, float, float>>(renderer, "SetLensSeeThrough", typeof(object), typeof(int), typeof(float), typeof(float));
            _setSeeThroughTint = Bind<Action<Component, object, Color>>(renderer, "SetSeeThroughTint", typeof(object), typeof(Color));
            _setViewOffset = Bind<Action<Component, object, Vector2>>(renderer, "SetViewOffset", typeof(object), typeof(Vector2));
            GeometryApi = true;
        }
        catch (Exception e)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Borkel's renderer says API version {version} but a geometry method didn't match ({e.Message}) - offset objectives and see-through eyepieces are off.");
        }
    }

    // True when the shader he is drawing with reads the geometry API (his bundle can be older than his DLL).
    public static bool ShaderHasGeometryApi(Component renderer)
    {
        return _material?.Invoke(renderer) is { } material && material && material.HasProperty(ApiObjectiveId);
    }

    // Compiles renderer => ((RealisticNightVisionRenderer)renderer).Member. Null if it isn't there or isn't a T.
    private static Func<Component, T>? Getter<T>(MemberInfo? member)
    {
        if (member == null) { return null; }

        var target = Expression.Parameter(typeof(Component), "renderer");
        var read = Expression.MakeMemberAccess(Expression.Convert(target, member.DeclaringType!), member);

        return read.Type == typeof(T) ? Expression.Lambda<Func<Component, T>>(read, target).Compile() : null;
    }

    // Compiles (Component renderer, args...) => ((RealisticNightVisionRenderer)renderer).Method(args...).
    private static T Bind<T>(Type renderer, string name, params Type[] parameters) where T : Delegate
    {
        var method = renderer.GetMethod(name, BindingFlags.Instance | BindingFlags.Public, null, parameters, null)
                     ?? throw new MissingMethodException(renderer.Name, name);

        var target = Expression.Parameter(typeof(Component), "renderer");
        var arguments = new ParameterExpression[parameters.Length];

        for (var i = 0; i < parameters.Length; i++)
        {
            arguments[i] = Expression.Parameter(parameters[i], $"a{i}");
        }

        var call = Expression.Call(Expression.Convert(target, renderer), method, arguments);
        var lambdaParameters = new ParameterExpression[arguments.Length + 1];
        lambdaParameters[0] = target;
        Array.Copy(arguments, 0, lambdaParameters, 1, arguments.Length);

        return Expression.Lambda<T>(call, lambdaParameters).Compile();
    }

    // Borkel's renderer on this camera, if it is there and drawing night vision this frame.
    public static Component? ActiveRenderer(Camera camera)
    {
        if (!Available || !camera) { return null; }

        var id = camera.GetInstanceID();

        if (!Renderers.TryGetValue(id, out var renderer) || !renderer)
        {
            if (Renderers.Count > 16) { Renderers.Clear(); }

            renderer = camera.GetComponent(_rendererType!);
            Renderers[id] = renderer ? renderer : null;
        }

        if (!renderer || renderer is not Behaviour { isActiveAndEnabled: true }) { return null; }

        return _nightVisionEnabled!(renderer) ? renderer : null;
    }

    // True when his renderer is drawing with a shader that reads the API's values. False until his
    // material exists (he builds it on his first frame), and false with an old brnvg_shaders.bundle:
    // then CAG draws the iris and the fused display itself, as without the API.
    public static bool ShaderHasApi(Component renderer)
    {
        if (!Api || _material?.Invoke(renderer) is not { } material || !material || !material.shader) { return false; }

        var id = material.shader.GetInstanceID();

        if (id == _checkedShaderId) { return _shaderHasApi; }

        _checkedShaderId = id;
        _shaderHasApi = material.HasProperty(ApiTransmissionId) && material.HasProperty(ApiDisplayTexId);

        Plugin.logger!.LogInfo(_shaderHasApi
            ? "[WTT-CAG] Borkel's night vision shader reads the external API - the Tarsier iris and the fused display are drawn inside his night vision."
            : "[WTT-CAG] Borkel's DLL has the external API but his loaded brnvg_shaders.bundle is an older one without it - CAG draws the Tarsier iris and the fused display itself. Rebuild the bundle from the PR's CustomNightVision.shader to use his renderer.");

        return _shaderHasApi;
    }

    // What the iris can do to focus on this renderer, for the log. Null when it can't be read.
    public static string? DescribeNearFocus(Component renderer, float smallestAperture)
    {
        if (_nearPassActive?.GetValue(renderer) is not bool active) { return null; }

        var shaderFixed = _material?.Invoke(renderer) is { } material && material && material.HasProperty(ApiApertureMinId);

        if (!active)
        {
            return "Borkel's near-focus blur is off for this goggle (his 'Enable near focus' setting, globally or per goggle), so the iris only cuts light. Turn it on to see the iris deepen focus.";
        }

        var sharp = _sharpDistance?.GetValue(renderer) is float s ? s : float.NaN;
        var full = _fullBlurDistance?.GetValue(renderer) is float f ? f : float.NaN;
        var report = $"Borkel's near focus is on: wide open, sharp from {sharp:F2} m (fully blurred at {full:F2} m); at {smallestAperture * 100f:F0}% open, sharp from {sharp * smallestAperture:F2} m.";

        return shaderFixed
            ? report
            : report + " His loaded brnvg_shaders.bundle predates the iris depth-of-field fix (no _LensApertureMin): mid-distance objects keep part of their blur. Rebuild it from the PR's CustomNightVision.shader.";
    }

    // Fills tubes with his current tube layout. Returns how many are enabled; 0 when there is no
    // layout yet. Read-only either way.
    public static int TryGetTubes(Component renderer, Camera camera, Tube[] tubes)
    {
        Array.Clear(tubes, 0, tubes.Length);

        return Api ? TubesFromApi(renderer, camera, tubes) : TubesFromMaterial(renderer, camera, tubes);
    }

    private static int TubesFromApi(Component renderer, Camera camera, Tube[] tubes)
    {
        _getLensScreenCircles!(renderer, camera, Circles, null!);

        var count = 0;

        for (var i = 0; i < MaxTubes && i < tubes.Length; i++)
        {
            var circle = Circles[i];

            if (circle.w < 0.5f || circle.z <= 0.0001f) { continue; }

            tubes[i] = new Tube { Enabled = true, Center = new Vector2(circle.x, circle.y), Radius = circle.z };
            count++;
        }

        return count;
    }

    private static int TubesFromMaterial(Component renderer, Camera camera, Tube[] tubes)
    {
        if (_material?.Invoke(renderer) is not { } material || !material) { return 0; }

        var scale = Mathf.Max(material.GetFloat(OpticTextureScale), 0.0001f);
        var opticAspect = Mathf.Max(material.GetFloat(OpticTextureAspect), 0.0001f);
        var center = material.GetVector(LensCenter);
        var enabled = material.GetVector(LensEnabled);
        var screenAspect = camera.pixelHeight > 0 ? (float)camera.pixelWidth / camera.pixelHeight : 16f / 9f;
        var count = 0;

        for (var i = 0; i < MaxTubes && i < tubes.Length; i++)
        {
            var lens = material.GetVector(LensDefinition[i]);

            if (enabled[i] < 0.5f || lens.z <= 0.0001f) { continue; }

            tubes[i] = new Tube
            {
                Enabled = true,
                Center = new Vector2(
                    (lens.x - 0.5f) * scale * opticAspect / screenAspect + center.x,
                    (lens.y - 0.5f) * scale + center.y),
                Radius = lens.z * scale,
            };

            count++;
        }

        return count;
    }

    // ---- API calls. Only valid when Api is true; values are per owner and are cleared by his
    // renderer whenever a goggle's settings are applied, so callers resend them every frame. ----

    public static void SetLensTransmission(Component renderer, object owner, int lens, float transmission)
    {
        _setLensTransmission?.Invoke(renderer, owner, lens, transmission);
    }

    public static void SetLensRelativeAperture(Component renderer, object owner, int lens, float diameterFraction)
    {
        _setLensRelativeAperture?.Invoke(renderer, owner, lens, diameterFraction);
    }

    public static void SetDisplayTexture(Component renderer, object owner, Texture image)
    {
        _setDisplayTexture?.Invoke(renderer, owner, image);
    }

    public static void SetLensDisplay(Component renderer, object owner, int lens, float brightness, float combinerTransmission)
    {
        _setLensDisplay?.Invoke(renderer, owner, lens, brightness, combinerTransmission);
    }

    public static void SetLensObjectiveOffset(Component renderer, object owner, int lens, Vector3 offsetMetres)
    {
        _setLensObjectiveOffset?.Invoke(renderer, owner, lens, offsetMetres);
    }

    public static void SetLensSeeThrough(Component renderer, object owner, int lens, float directTransmission, float brightCutoff)
    {
        _setLensSeeThrough?.Invoke(renderer, owner, lens, directTransmission, brightCutoff);
    }

    public static void SetSeeThroughTint(Component renderer, object owner, Color linearTint)
    {
        _setSeeThroughTint?.Invoke(renderer, owner, linearTint);
    }

    // Moves the goggle view across the screen, in screen heights.
    public static void SetViewOffset(Component renderer, object owner, Vector2 screenHeights)
    {
        _setViewOffset?.Invoke(renderer, owner, screenHeights);
    }

    // Light added to one tube's input, amplified by the tube like the scene: a clip-on in front of it.
    public static void SetInjectionTexture(Component renderer, object owner, Texture image)
    {
        _setInjectionTexture?.Invoke(renderer, owner, image);
    }

    public static void SetLensInjection(Component renderer, object owner, int lens, float radiusFraction, float edgeSoftness, float strength)
    {
        _setLensInjection?.Invoke(renderer, owner, lens, radiusFraction, edgeSoftness, strength);
    }

    public static void ClearOwner(Component? renderer, object owner)
    {
        if (renderer) { _clearOwner?.Invoke(renderer!, owner); }
    }
}
