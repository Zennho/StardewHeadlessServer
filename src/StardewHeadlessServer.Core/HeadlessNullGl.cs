using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StardewHeadlessServer.Core;

/// <summary>
/// 纯 C# 托管内存 OpenGL 无头后端（零 Xvfb / 零 Mesa / 零 libGL / 零 libEGL / 零 libX11 依赖）。
/// 通过反射接管 MonoGame 的 Sdl+Window（剥离 SDL_WINDOW_OPENGL 与禁用 Show）及 Sdl+GL 委托，
/// 并向 MonoGame 原生 GL.LoadEntryPoints() 提供基于 UnmanagedCallersOnly 的内存 GL 函数指针表。
/// 完整维护内存纹理（含未压缩像素与 DXT 压缩块、行对齐与子矩形更新）、VBO/IBO 缓冲与 Shader/FBO 状态，
/// 确保 VolcanoDungeon.ApplyPixels、BuildingPainter、FarmerRenderer 与 SMAPI Mod 的 SetData/GetData 行为一致。
/// </summary>
public static unsafe class HeadlessNullGl
{
    private const int SdlWindowOpenGlFlag = 0x00000002;

    // OpenGL 常量
    private const int GlNoError = 0;
    private const int GlVendor = 0x1F00;
    private const int GlRenderer = 0x1F01;
    private const int GlVersion = 0x1F02;
    private const int GlExtensions = 0x1F03;

    private const int GlTexture2D = 0x0DE1;
    private const int GlTextureCubeMap = 0x8513;
    private const int GlTextureCubeMapPositiveX = 0x8515;
    private const int GlTextureCubeMapNegativeZ = 0x851A;
    private const int GlTexture0 = 0x84C0;
    private const int GlMaxTextureUnits = 16;

    private const int GlUnpackAlignment = 0x0CF5;
    private const int GlPackAlignment = 0x0D05;

    private const int GlMaxTextureSize = 0x0D33;
    private const int GlMaxCombinedTextureImageUnits = 0x8B4D;
    private const int GlMaxVertexAttribs = 0x8869;
    private const int GlMaxDrawBuffers = 0x8824;
    private const int GlMaxTextureMaxAnisotropyExt = 0x84FF;
    private const int GlMaxSamples = 0x8D57;
    private const int GlTextureBinding2D = 0x8069;

    private const int GlInfoLogLength = 0x8B84;
    private const int GlFramebufferComplete = 0x8CD5;

    // PixelFormat 常量
    private const int GlRed = 0x1903;
    private const int GlAlpha = 0x1906;
    private const int GlRgb = 0x1907;
    private const int GlRgba = 0x1908;
    private const int GlLuminance = 0x1909;
    private const int GlLuminanceAlpha = 0x190A;
    private const int GlBgr = 0x80E0;
    private const int GlBgra = 0x80E1;
    private const int GlRg = 0x8227;
    private const int GlRgInteger = 0x8228;
    private const int GlRedInteger = 0x8D94;
    private const int GlRgbaInteger = 0x8D99;

    // PixelType 常量
    private const int GlByte = 0x1400;
    private const int GlUnsignedByte = 0x1401;
    private const int GlShort = 0x1402;
    private const int GlUnsignedShort = 0x1403;
    private const int GlInt = 0x1404;
    private const int GlUnsignedInt = 0x1405;
    private const int GlFloat = 0x1406;
    private const int GlHalfFloat = 0x140B;
    private const int GlUnsignedShort4444 = 0x8033;
    private const int GlUnsignedShort5551 = 0x8034;
    private const int GlUnsignedShort565 = 0x8363;
    private const int GlUnsignedShort565Rev = 0x8364;
    private const int GlUnsignedShort4444Rev = 0x8365;
    private const int GlUnsignedShort1555Rev = 0x8366;
    private const int GlUnsignedInt8888 = 0x8035;
    private const int GlUnsignedInt8888Rev = 0x8367;
    private const int GlUnsignedInt2101010Rev = 0x8368;
    private const int GlUnsignedInt1010102 = 0x8036;

    // 压缩纹理内部格式（DXT1 = 8 字节/块，DXT3/DXT5 等 = 16 字节/块）
    private const int GlCompressedRgbS3tcDxt1Ext = 0x83F0;
    private const int GlCompressedRgbaS3tcDxt1Ext = 0x83F1;
    private const int GlCompressedSrgbS3tcDxt1Ext = 0x8C4C;
    private const int GlCompressedSrgbAlphaS3tcDxt1Ext = 0x8C4D;

    private const string ExtensionsText =
        "GL_ARB_framebuffer_object GL_EXT_framebuffer_object GL_EXT_texture_filter_anisotropic " +
        "GL_EXT_texture_compression_s3tc GL_EXT_texture_compression_dxt1 GL_EXT_texture_compression_dxt3 " +
        "GL_EXT_texture_compression_dxt5 GL_EXT_texture_sRGB GL_EXT_framebuffer_sRGB " +
        "GL_ARB_draw_buffers_blend GL_ARB_depth_clamp GL_ARB_half_float_pixel GL_ARB_texture_float";

    private sealed class TextureLevel
    {
        public int Width;
        public int Height;
        public int BytesPerPixel;
        public int InternalFormat;
        public bool IsCompressed;
        public int BlockBytes;
        public byte[] Data = Array.Empty<byte>();
    }

    private sealed class BufferEntry
    {
        public byte[] Data = Array.Empty<byte>();
        public GCHandle PinnedHandle;
        public bool IsPinned;

        public void ReleasePin()
        {
            if (IsPinned)
            {
                PinnedHandle.Free();
                IsPinned = false;
            }
        }
    }

    private static readonly object InstallLock = new();
    private static readonly object StateLock = new();

    private static bool _installed;
    private static Delegate? _originalCreateWindow;

    // SDL 伪上下文状态
    private static int _nextContextId;
    private static IntPtr _currentContext;
    private static int _swapInterval;

    // 常驻非托管字符串指针
    private static readonly IntPtr VendorStringPtr = Marshal.StringToHGlobalAnsi("StardewHeadlessServer");
    private static readonly IntPtr RendererStringPtr = Marshal.StringToHGlobalAnsi("HeadlessNullGL");
    private static readonly IntPtr VersionStringPtr = Marshal.StringToHGlobalAnsi("3.3.0 HeadlessNullGL");
    private static readonly IntPtr ExtensionsStringPtr = Marshal.StringToHGlobalAnsi(ExtensionsText);

    // GL 函数指针表
    private static readonly Dictionary<string, IntPtr> ProcTable = BuildProcTable();

    // GL 托管内存状态
    private static int _nextTextureId = 1;
    private static int _nextBufferId = 1;
    private static int _nextShaderId = 1;
    private static int _nextProgramId = 1;
    private static int _nextFramebufferId = 1;
    private static int _nextRenderbufferId = 1;
    private static int _nextQueryId = 1;

    private static int _activeTextureUnit;
    private static int _unpackAlignment = 4;
    private static int _packAlignment = 4;

    private static readonly int[] BoundTexture2D = new int[GlMaxTextureUnits];
    private static readonly Dictionary<(int Unit, int Target), int> BoundTextureByTarget = new();
    private static readonly Dictionary<int, Dictionary<(int Target, int Level), TextureLevel>> Textures = new();

    private static readonly Dictionary<int, int> BoundBufferByTarget = new();
    private static readonly Dictionary<int, BufferEntry> Buffers = new();

    private static readonly HashSet<int> Shaders = new();
    private static readonly HashSet<int> Programs = new();
    private static readonly HashSet<int> Framebuffers = new();
    private static readonly HashSet<int> Renderbuffers = new();
    private static readonly HashSet<int> Queries = new();

    private static readonly Dictionary<int, Dictionary<string, int>> AttribLocations = new();
    private static readonly Dictionary<int, int> NextAttribSlot = new();
    private static readonly Dictionary<int, Dictionary<string, int>> UniformLocations = new();
    private static readonly Dictionary<int, int> NextUniformSlot = new();

    private static long _texUploads;
    private static long _texReads;

    /// <summary>
    /// 在 MonoGame.Framework 程序集上安装 HeadlessNullGL 后端（线程安全且幂等）。
    /// 注意：调用前必须确保环境变量 SDL_VIDEODRIVER=dummy 已设置，以免触发 Sdl+Window/Sdl+GL .cctor 时初始化原生显示驱动。
    /// </summary>
    public static bool Install(Assembly monoGameAssembly, Action<string>? logInfo = null, Action<string>? logWarn = null)
    {
        if (monoGameAssembly == null)
        {
            throw new ArgumentNullException(nameof(monoGameAssembly));
        }

        lock (InstallLock)
        {
            if (_installed)
            {
                return true;
            }

            try
            {
                // 再次确保无头视频驱动环境变量已就位（早于访问 Sdl+Window / Sdl+GL 静态构造）
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SDL_VIDEODRIVER")))
                {
                    Environment.SetEnvironmentVariable("SDL_VIDEODRIVER", "dummy");
                }

                var windowType = monoGameAssembly.GetType("Sdl+Window");
                var glType = monoGameAssembly.GetType("Sdl+GL");
                if (windowType == null || glType == null)
                {
                    logWarn?.Invoke("HeadlessNullGL 安装失败：未在 MonoGame.Framework 中找到 Sdl+Window 或 Sdl+GL 类型。");
                    return false;
                }

                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

                // 1. 禁用 Sdl+Window.Show，保持隐藏
                var showField = windowType.GetField("Show", flags);
                if (showField != null)
                {
                    var noopShow = typeof(HeadlessNullGl).GetMethod(nameof(NoopShowWindow), flags)!;
                    showField.SetValue(null, Delegate.CreateDelegate(showField.FieldType, noopShow));
                }
                else
                {
                    logWarn?.Invoke("HeadlessNullGL 告警：未找到 Sdl+Window.Show 字段。");
                }

                // 2. 包装 Sdl+Window.SDL_CreateWindow，清除 SDL_WINDOW_OPENGL 标志以便 SDL dummy 驱动创建窗口
                var createWindowField = windowType.GetField("SDL_CreateWindow", flags);
                if (createWindowField == null)
                {
                    logWarn?.Invoke("HeadlessNullGL 安装失败：未找到 Sdl+Window.SDL_CreateWindow 字段。");
                    return false;
                }
                _originalCreateWindow = createWindowField.GetValue(null) as Delegate;
                if (_originalCreateWindow == null)
                {
                    logWarn?.Invoke("HeadlessNullGL 安装失败：原始 Sdl+Window.SDL_CreateWindow 委托为空。");
                    return false;
                }
                var wrappedCreate = typeof(HeadlessNullGl).GetMethod(nameof(CreateWindowWithoutOpenGl), flags)!;
                createWindowField.SetValue(null, Delegate.CreateDelegate(createWindowField.FieldType, wrappedCreate));

                // 3. 接管 Sdl+GL 全部 9 个静态委托字段
                BindGlField(glType, "SDL_GL_CreateContext", nameof(FakeCreateContext), flags);
                BindGlField(glType, "DeleteContext", nameof(FakeDeleteContext), flags);
                BindGlField(glType, "SDL_GL_GetCurrentContext", nameof(FakeGetCurrentContext), flags);
                BindGlField(glType, "GetProcAddress", nameof(GetProcAddress), flags);
                BindGlField(glType, "GetSwapInterval", nameof(FakeGetSwapInterval), flags);
                BindGlField(glType, "SetSwapInterval", nameof(FakeSetSwapInterval), flags);
                BindGlField(glType, "MakeCurrent", nameof(FakeMakeCurrent), flags);
                BindGlField(glType, "SwapWindow", nameof(FakeSwapWindow), flags);

                // SDL_GL_SetAttribute 第 1 参数是 MonoGame 内部枚举 Sdl+GL+Attribute，需用 Expression 动态构造精确匹配委托
                var setAttrField = glType.GetField("SDL_GL_SetAttribute", flags)
                    ?? throw new MissingFieldException("Sdl+GL", "SDL_GL_SetAttribute");
                setAttrField.SetValue(null, CreateConstantIntDelegate(setAttrField.FieldType, 0));

                _installed = true;
                logInfo?.Invoke("已启用零依赖无头图形后端 HeadlessNullGL (SDL_VIDEODRIVER=dummy，已接管 Sdl+Window 与 Sdl+GL，无需 Xvfb/Mesa/X11)。");
                return true;
            }
            catch (Exception ex)
            {
                logWarn?.Invoke($"HeadlessNullGL 安装失败: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>
    /// 按 OpenGL 函数名查询纯 C# 内存 GL 函数指针（未命中返回 IntPtr.Zero）。
    /// </summary>
    public static IntPtr GetProcAddress(string procName)
    {
        if (string.IsNullOrEmpty(procName))
        {
            return IntPtr.Zero;
        }
        return ProcTable.TryGetValue(procName, out var ptr) ? ptr : IntPtr.Zero;
    }

    /// <summary>
    /// 获取当前内存 GL 运行统计（用于诊断与测试）。
    /// </summary>
    public static (long TexUploads, long TexReads, int LiveTextures, int LiveBuffers) GetStats()
    {
        lock (StateLock)
        {
            return (_texUploads, _texReads, Textures.Count, Buffers.Count);
        }
    }

    /// <summary>
    /// 重置全部内存 GL 状态（仅供单元测试隔离使用）。
    /// </summary>
    internal static void ResetStateForTests()
    {
        lock (StateLock)
        {
            foreach (var entry in Buffers.Values)
            {
                entry.ReleasePin();
            }
            _nextTextureId = 1;
            _nextBufferId = 1;
            _nextShaderId = 1;
            _nextProgramId = 1;
            _nextFramebufferId = 1;
            _nextRenderbufferId = 1;
            _nextQueryId = 1;
            _activeTextureUnit = 0;
            _unpackAlignment = 4;
            _packAlignment = 4;
            Array.Clear(BoundTexture2D, 0, BoundTexture2D.Length);
            BoundTextureByTarget.Clear();
            Textures.Clear();
            BoundBufferByTarget.Clear();
            Buffers.Clear();
            Shaders.Clear();
            Programs.Clear();
            Framebuffers.Clear();
            Renderbuffers.Clear();
            Queries.Clear();
            AttribLocations.Clear();
            NextAttribSlot.Clear();
            UniformLocations.Clear();
            NextUniformSlot.Clear();
            _texUploads = 0;
            _texReads = 0;
            _currentContext = IntPtr.Zero;
            _swapInterval = 0;
        }
    }

    private static void BindGlField(Type glType, string fieldName, string targetMethodName, BindingFlags flags)
    {
        var field = glType.GetField(fieldName, flags)
            ?? throw new MissingFieldException(glType.FullName, fieldName);
        var method = typeof(HeadlessNullGl).GetMethod(targetMethodName, flags)
            ?? throw new MissingMethodException(typeof(HeadlessNullGl).FullName, targetMethodName);
        field.SetValue(null, Delegate.CreateDelegate(field.FieldType, method));
    }

    private static Delegate CreateConstantIntDelegate(Type delegateType, int returnValue)
    {
        var invoke = delegateType.GetMethod("Invoke")
            ?? throw new MissingMethodException(delegateType.FullName, "Invoke");
        var methodParams = invoke.GetParameters();
        var exprParams = new ParameterExpression[methodParams.Length];
        for (int i = 0; i < methodParams.Length; i++)
        {
            exprParams[i] = Expression.Parameter(methodParams[i].ParameterType, methodParams[i].Name ?? $"p{i}");
        }
        var lambda = Expression.Lambda(delegateType, Expression.Constant(returnValue, typeof(int)), exprParams);
        return lambda.Compile();
    }

    // ==================== SDL 代理方法 ====================

    private static void NoopShowWindow(IntPtr _window)
    {
    }

    private static IntPtr CreateWindowWithoutOpenGl(string title, int x, int y, int w, int h, int flags)
    {
        var original = _originalCreateWindow
            ?? throw new InvalidOperationException("原始 Sdl+Window.SDL_CreateWindow 委托未保存。");
        int maskedFlags = flags & ~SdlWindowOpenGlFlag;
        var result = original.DynamicInvoke(title, x, y, w, h, maskedFlags);
        return result is IntPtr ptr ? ptr : IntPtr.Zero;
    }

    private static IntPtr FakeCreateContext(IntPtr _window)
    {
        lock (StateLock)
        {
            _nextContextId++;
            _currentContext = new IntPtr(_nextContextId);
            return _currentContext;
        }
    }

    private static void FakeDeleteContext(IntPtr context)
    {
        lock (StateLock)
        {
            if (_currentContext == context)
            {
                _currentContext = IntPtr.Zero;
            }
        }
    }

    private static IntPtr FakeGetCurrentContext()
    {
        lock (StateLock)
        {
            return _currentContext;
        }
    }

    private static int FakeGetSwapInterval()
    {
        lock (StateLock)
        {
            return _swapInterval;
        }
    }

    private static int FakeSetSwapInterval(int interval)
    {
        lock (StateLock)
        {
            _swapInterval = interval;
            return 0;
        }
    }

    private static int FakeMakeCurrent(IntPtr _window, IntPtr context)
    {
        lock (StateLock)
        {
            _currentContext = context;
            return 0;
        }
    }

    private static void FakeSwapWindow(IntPtr _window)
    {
    }

    // ==================== GL 函数指针表构造 ====================

    private static Dictionary<string, IntPtr> BuildProcTable()
    {
        IntPtr noop0 = (IntPtr)(delegate* unmanaged[Cdecl]<void>)&Noop0;
        IntPtr noop1i = (IntPtr)(delegate* unmanaged[Cdecl]<int, void>)&Noop1i;
        IntPtr noop1p = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, void>)&Noop1p;
        IntPtr noop1f = (IntPtr)(delegate* unmanaged[Cdecl]<float, void>)&Noop1f;
        IntPtr noop2i = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, void>)&Noop2i;
        IntPtr noop2f = (IntPtr)(delegate* unmanaged[Cdecl]<float, float, void>)&Noop2f;
        IntPtr noop2d = (IntPtr)(delegate* unmanaged[Cdecl]<double, double, void>)&Noop2d;
        IntPtr noop2ip = (IntPtr)(delegate* unmanaged[Cdecl]<int, IntPtr, void>)&Noop2ip;
        IntPtr noop3i = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, void>)&Noop3i;
        IntPtr noop2if = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, float, void>)&Noop2if;
        IntPtr noop2ipf = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, float*, void>)&Noop2ipf;
        IntPtr noop4i = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, int, void>)&Noop4i;
        IntPtr noop4f = (IntPtr)(delegate* unmanaged[Cdecl]<float, float, float, float, void>)&Noop4f;
        IntPtr noop5i = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, int, int, void>)&Noop5i;
        IntPtr noop6i = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, int, int, int, void>)&Noop6i;
        IntPtr noop10i = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, int, void>)&Noop10i;
        IntPtr noopDrawElements = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, IntPtr, void>)&NoopDrawElements;
        IntPtr noopDrawElementsInst = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, IntPtr, int, void>)&NoopDrawElementsInstanced;
        IntPtr noopDrawElementsInstBase = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, IntPtr, int, int, void>)&NoopDrawElementsInstancedBaseInstance;
        IntPtr noopVertexAttribPtr = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, int, int, IntPtr, void>)&NoopVertexAttribPointer;
        IntPtr noopShaderSource = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, IntPtr, int*, void>)&NoopShaderSource;
        IntPtr noopTexImage3D = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, IntPtr, void>)&NoopTexImage3D;
        IntPtr noopTexSubImage3D = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, int, IntPtr, void>)&NoopTexSubImage3D;
        IntPtr noopDiscardFb = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, IntPtr, void>)&NoopDiscardFramebuffer;
        IntPtr noopEnableDisable = (IntPtr)(delegate* unmanaged[Cdecl]<int, int>)&GlEnableOrDisable;

        IntPtr glCheckFb = (IntPtr)(delegate* unmanaged[Cdecl]<int, int>)&GlCheckFramebufferStatus;
        IntPtr glGetQueryObj = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int*, void>)&GlGetQueryObject;

        return new Dictionary<string, IntPtr>(StringComparer.Ordinal)
        {
            // 基础查询与状态
            ["glGetError"] = (IntPtr)(delegate* unmanaged[Cdecl]<int>)&GlGetError,
            ["glGetString"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, IntPtr>)&GlGetString,
            ["glGetIntegerv"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlGetIntegerv,
            ["glViewport"] = noop4i,
            ["glScissor"] = noop4i,
            ["glMakeCurrent"] = noop1p,
            ["glFlush"] = noop0,
            ["glFinish"] = noop0,
            ["glEnable"] = noopEnableDisable,
            ["glDisable"] = noopEnableDisable,
            ["glCullFace"] = noop1i,
            ["glFrontFace"] = noop1i,
            ["glPolygonMode"] = noop2i,
            ["glPolygonOffset"] = noop2f,
            ["glClearDepth"] = noop1f,
            ["glClearDepthf"] = noop1f,
            ["glDepthRange"] = noop2d,
            ["glDepthRangef"] = noop2f,
            ["glClear"] = noop1i,
            ["glClearColor"] = noop4f,
            ["glClearStencil"] = noop1i,
            ["glReadBuffer"] = noop1i,
            ["glDrawBuffer"] = noop1i,
            ["glDrawBuffers"] = noop2ip,
            ["glDrawArrays"] = noop3i,
            ["glDrawElements"] = noopDrawElements,
            ["glDrawElementsInstanced"] = noopDrawElementsInst,
            ["glDrawElementsInstancedBaseInstance"] = noopDrawElementsInstBase,
            ["glEnableVertexAttribArray"] = noop1i,
            ["glDisableVertexAttribArray"] = noop1i,
            ["glVertexAttribPointer"] = noopVertexAttribPtr,
            ["glVertexAttribDivisor"] = noop2i,
            ["glUniform1i"] = noop2i,
            ["glUniform4fv"] = noop2ipf,
            ["glReadPixels"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, int, int, int, IntPtr, void>)&GlReadPixels,

            // 混合、深度、模板与颜色掩码
            ["glBlendColor"] = noop4f,
            ["glBlendEquationSeparate"] = noop2i,
            ["glBlendEquationSeparatei"] = noop3i,
            ["BlendEquationSeparateiARB"] = noop3i,
            ["glBlendFuncSeparate"] = noop4i,
            ["glBlendFuncSeparatei"] = noop5i,
            ["BlendFuncSeparateiARB"] = noop5i,
            ["glColorMask"] = noop4i,
            ["glDepthFunc"] = noop1i,
            ["glDepthMask"] = noop1i,
            ["glStencilFuncSeparate"] = noop4i,
            ["glStencilOpSeparate"] = noop4i,
            ["glStencilFunc"] = noop3i,
            ["glStencilOp"] = noop3i,
            ["glStencilMask"] = noop1i,

            // 内存纹理子系统
            ["glActiveTexture"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, void>)&GlActiveTexture,
            ["glPixelStorei"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, void>)&GlPixelStorei,
            ["glGenTextures"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlGenTextures,
            ["glBindTexture"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, void>)&GlBindTexture,
            ["glDeleteTextures"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlDeleteTextures,
            ["glTexParameterf"] = noop2if,
            ["glTexParameterfv"] = noop2ipf,
            ["glTexParameteri"] = noop3i,
            ["glTexImage2D"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, IntPtr, void>)&GlTexImage2D,
            ["glTexSubImage2D"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, IntPtr, void>)&GlTexSubImage2D,
            ["glCompressedTexImage2D"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, IntPtr, void>)&GlCompressedTexImage2D,
            ["glCompressedTexSubImage2D"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, IntPtr, void>)&GlCompressedTexSubImage2D,
            ["glGetTexImage"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int, int, IntPtr, void>)&GlGetTexImage,
            ["glGetCompressedTexImage"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, IntPtr, void>)&GlGetCompressedTexImage,
            ["glTexImage3D"] = noopTexImage3D,
            ["glTexSubImage3D"] = noopTexSubImage3D,
            ["glGenerateMipmap"] = noop1i,
            ["glGenerateMipmapEXT"] = noop1i,

            // 内存 Buffer（VBO / IBO）子系统
            ["glGenBuffers"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlGenBuffers,
            ["glBindBuffer"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, void>)&GlBindBuffer,
            ["glBufferData"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, IntPtr, IntPtr, int, void>)&GlBufferData,
            ["glBufferSubData"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, IntPtr, IntPtr, IntPtr, void>)&GlBufferSubData,
            ["glMapBuffer"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, IntPtr>)&GlMapBuffer,
            ["glUnmapBuffer"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, void>)&GlUnmapBuffer,
            ["glDeleteBuffers"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlDeleteBuffers,

            // Shader & Program
            ["glCreateShader"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int>)&GlCreateShader,
            ["glShaderSource"] = noopShaderSource,
            ["glCompileShader"] = noop1i,
            ["glGetShaderiv"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int*, void>)&GlGetShaderOrProgramIv,
            ["glGetShaderInfoLog"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, IntPtr, IntPtr, void>)&GlGetInfoLog,
            ["glIsShader"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int>)&GlIsShader,
            ["glDeleteShader"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, void>)&GlDeleteShader,
            ["glCreateProgram"] = (IntPtr)(delegate* unmanaged[Cdecl]<int>)&GlCreateProgram,
            ["glAttachShader"] = noop2i,
            ["glDetachShader"] = noop2i,
            ["glLinkProgram"] = noop1i,
            ["glUseProgram"] = noop1i,
            ["glGetProgramiv"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int*, void>)&GlGetShaderOrProgramIv,
            ["glGetProgramInfoLog"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, IntPtr, IntPtr, void>)&GlGetInfoLog,
            ["glIsProgram"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int>)&GlIsProgram,
            ["glDeleteProgram"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, void>)&GlDeleteProgram,
            ["glGetAttribLocation"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, IntPtr, int>)&GlGetAttribLocation,
            ["glGetUniformLocation"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, IntPtr, int>)&GlGetUniformLocation,

            // Framebuffer & Renderbuffer（核心 + EXT/APPLE/IMG/NV 扩展）
            ["glGenFramebuffers"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlGenFramebuffers,
            ["glGenFramebuffersEXT"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlGenFramebuffers,
            ["glBindFramebuffer"] = noop2i,
            ["glBindFramebufferEXT"] = noop2i,
            ["glDeleteFramebuffers"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlDeleteFramebuffers,
            ["glDeleteFramebuffersEXT"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlDeleteFramebuffers,
            ["glFramebufferTexture2D"] = noop5i,
            ["glFramebufferTexture2DEXT"] = noop5i,
            ["glFramebufferTexture2DMultisampleEXT"] = noop6i,
            ["glFramebufferTexture2DMultisampleIMG"] = noop6i,
            ["glFramebufferRenderbuffer"] = noop4i,
            ["glFramebufferRenderbufferEXT"] = noop4i,
            ["glCheckFramebufferStatus"] = glCheckFb,
            ["glCheckFramebufferStatusEXT"] = glCheckFb,
            ["glBlitFramebuffer"] = noop10i,
            ["glBlitFramebufferEXT"] = noop10i,
            ["glBlitFramebufferNV"] = noop10i,
            ["glResolveMultisampleFramebufferAPPLE"] = noop10i,
            ["glDiscardFramebufferEXT"] = noopDiscardFb,

            ["glGenRenderbuffers"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlGenRenderbuffers,
            ["glGenRenderbuffersEXT"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlGenRenderbuffers,
            ["glBindRenderbuffer"] = noop2i,
            ["glBindRenderbufferEXT"] = noop2i,
            ["glDeleteRenderbuffers"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlDeleteRenderbuffers,
            ["glDeleteRenderbuffersEXT"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlDeleteRenderbuffers,
            ["glRenderbufferStorage"] = noop4i,
            ["glRenderbufferStorageEXT"] = noop4i,
            ["glRenderbufferStorageMultisample"] = noop5i,
            ["glRenderbufferStorageMultisampleEXT"] = noop5i,
            ["glRenderbufferStorageMultisampleAPPLE"] = noop5i,
            ["glRenderbufferStorageMultisampleIMG"] = noop5i,
            ["glRenderbufferStorageMultisampleNV"] = noop5i,

            // OcclusionQuery
            ["glGenQueries"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlGenQueries,
            ["glDeleteQueries"] = (IntPtr)(delegate* unmanaged[Cdecl]<int, int*, void>)&GlDeleteQueries,
            ["glBeginQuery"] = noop2i,
            ["glEndQuery"] = noop1i,
            ["glGetQueryObjectuiv"] = glGetQueryObj,
            ["glGetQueryObjectiv"] = glGetQueryObj,
            ["glGetQueryObjectivARB"] = glGetQueryObj
        };
    }

    // ==================== 辅助计算 ====================

    private static int NormalizeBindTarget(int target)
    {
        if (target >= GlTextureCubeMapPositiveX && target <= GlTextureCubeMapNegativeZ)
        {
            return GlTextureCubeMap;
        }
        return target;
    }

    private static int GetBoundTextureIdLocked(int target)
    {
        int bindTarget = NormalizeBindTarget(target);
        if (bindTarget == GlTexture2D)
        {
            return BoundTexture2D[_activeTextureUnit];
        }
        return BoundTextureByTarget.TryGetValue((_activeTextureUnit, bindTarget), out var id) ? id : 0;
    }

    private static int ClampAlignment(int value) => value switch
    {
        <= 1 => 1,
        2 => 2,
        4 => 4,
        _ => 8
    };

    private static int AlignRowBytes(int tightRowBytes, int alignment)
    {
        if (alignment <= 1)
        {
            return tightRowBytes;
        }
        int rem = tightRowBytes % alignment;
        return rem == 0 ? tightRowBytes : tightRowBytes + (alignment - rem);
    }

    private static int ComputeBytesPerPixel(int format, int pixelType)
    {
        // 先处理打包像素类型（每像素固定字节数）
        switch (pixelType)
        {
            case GlUnsignedShort565:
            case GlUnsignedShort565Rev:
            case GlUnsignedShort4444:
            case GlUnsignedShort4444Rev:
            case GlUnsignedShort5551:
            case GlUnsignedShort1555Rev:
                return 2;
            case GlUnsignedInt8888:
            case GlUnsignedInt8888Rev:
            case GlUnsignedInt2101010Rev:
            case GlUnsignedInt1010102:
                return 4;
        }

        int components = format switch
        {
            GlRed or GlRedInteger or GlAlpha or GlLuminance => 1,
            GlRg or GlRgInteger or GlLuminanceAlpha => 2,
            GlRgb or GlBgr => 3,
            GlRgba or GlRgbaInteger or GlBgra => 4,
            _ => 4
        };

        int componentBytes = pixelType switch
        {
            GlByte or GlUnsignedByte => 1,
            GlShort or GlUnsignedShort or GlHalfFloat => 2,
            GlInt or GlUnsignedInt or GlFloat => 4,
            _ => 1
        };

        return components * componentBytes;
    }

    private static int GetCompressedBlockBytes(int internalFormat)
    {
        return internalFormat switch
        {
            GlCompressedRgbS3tcDxt1Ext => 8,
            GlCompressedRgbaS3tcDxt1Ext => 8,
            GlCompressedSrgbS3tcDxt1Ext => 8,
            GlCompressedSrgbAlphaS3tcDxt1Ext => 8,
            _ => 16
        };
    }

    private static TextureLevel GetOrCreateTextureLevelLocked(int texId, int target, int level)
    {
        if (!Textures.TryGetValue(texId, out var levels))
        {
            levels = new Dictionary<(int Target, int Level), TextureLevel>();
            Textures[texId] = levels;
        }
        var key = (target, level);
        if (!levels.TryGetValue(key, out var texLevel))
        {
            texLevel = new TextureLevel();
            levels[key] = texLevel;
        }
        return texLevel;
    }

    // ==================== UnmanagedCallersOnly OpenGL 实现 ====================

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GlGetError() => GlNoError;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GlEnableOrDisable(int _cap) => 0;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GlGetString(int name) => name switch
    {
        GlVendor => VendorStringPtr,
        GlRenderer => RendererStringPtr,
        GlVersion => VersionStringPtr,
        GlExtensions => ExtensionsStringPtr,
        _ => IntPtr.Zero
    };

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlGetIntegerv(int param, int* data)
    {
        if (data == null)
        {
            return;
        }

        switch (param)
        {
            case GlMaxCombinedTextureImageUnits:
                *data = GlMaxTextureUnits;
                break;
            case GlMaxTextureSize:
                *data = 8192;
                break;
            case GlMaxVertexAttribs:
                *data = 16;
                break;
            case GlMaxDrawBuffers:
                *data = 4;
                break;
            case GlMaxTextureMaxAnisotropyExt:
                *data = 16;
                break;
            case GlMaxSamples:
                *data = 4;
                break;
            case GlTextureBinding2D:
                lock (StateLock)
                {
                    *data = BoundTexture2D[_activeTextureUnit];
                }
                break;
            default:
                *data = 0;
                break;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlReadPixels(int _x, int _y, int width, int height, int format, int pixelType, IntPtr data)
    {
        if (data == IntPtr.Zero || width <= 0 || height <= 0)
        {
            return;
        }
        int bpp = ComputeBytesPerPixel(format, pixelType);
        int align;
        lock (StateLock)
        {
            align = _packAlignment;
        }
        int rowStride = AlignRowBytes(width * bpp, align);
        long total = (long)rowStride * height;
        if (total > 0 && total <= int.MaxValue)
        {
            new Span<byte>((void*)data, (int)total).Clear();
        }
    }

    // -------------------- 内存纹理实现 --------------------

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlActiveTexture(int unit)
    {
        lock (StateLock)
        {
            _activeTextureUnit = Math.Clamp(unit - GlTexture0, 0, GlMaxTextureUnits - 1);
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlPixelStorei(int pname, int param)
    {
        lock (StateLock)
        {
            if (pname == GlUnpackAlignment)
            {
                _unpackAlignment = ClampAlignment(param);
            }
            else if (pname == GlPackAlignment)
            {
                _packAlignment = ClampAlignment(param);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlGenTextures(int count, int* ids)
    {
        if (ids == null || count <= 0)
        {
            return;
        }
        lock (StateLock)
        {
            for (int i = 0; i < count; i++)
            {
                int id = _nextTextureId++;
                ids[i] = id;
                Textures[id] = new Dictionary<(int Target, int Level), TextureLevel>();
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlBindTexture(int target, int id)
    {
        lock (StateLock)
        {
            int bindTarget = NormalizeBindTarget(target);
            if (bindTarget == GlTexture2D)
            {
                BoundTexture2D[_activeTextureUnit] = id;
            }
            BoundTextureByTarget[(_activeTextureUnit, bindTarget)] = id;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlDeleteTextures(int count, int* ids)
    {
        if (ids == null || count <= 0)
        {
            return;
        }
        lock (StateLock)
        {
            for (int i = 0; i < count; i++)
            {
                int id = ids[i];
                if (id <= 0)
                {
                    continue;
                }
                Textures.Remove(id);
                for (int u = 0; u < GlMaxTextureUnits; u++)
                {
                    if (BoundTexture2D[u] == id)
                    {
                        BoundTexture2D[u] = 0;
                    }
                }
                List<(int Unit, int Target)>? staleKeys = null;
                foreach (var kv in BoundTextureByTarget)
                {
                    if (kv.Value == id)
                    {
                        staleKeys ??= new List<(int Unit, int Target)>();
                        staleKeys.Add(kv.Key);
                    }
                }
                if (staleKeys != null)
                {
                    foreach (var key in staleKeys)
                    {
                        BoundTextureByTarget[key] = 0;
                    }
                }
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlTexImage2D(
        int target,
        int level,
        int internalFormat,
        int width,
        int height,
        int _border,
        int format,
        int pixelType,
        IntPtr data)
    {
        if (width < 0 || height < 0)
        {
            return;
        }

        lock (StateLock)
        {
            int texId = GetBoundTextureIdLocked(target);
            if (texId <= 0)
            {
                return;
            }

            int bpp = ComputeBytesPerPixel(format, pixelType);
            long tightRowLong = (long)width * bpp;
            long totalLong = tightRowLong * height;
            if (totalLong < 0 || totalLong > int.MaxValue)
            {
                return;
            }

            var texLevel = GetOrCreateTextureLevelLocked(texId, target, level);
            texLevel.Width = width;
            texLevel.Height = height;
            texLevel.BytesPerPixel = bpp;
            texLevel.InternalFormat = internalFormat;
            texLevel.IsCompressed = false;
            texLevel.BlockBytes = 0;
            texLevel.Data = totalLong == 0 ? Array.Empty<byte>() : new byte[(int)totalLong];

            if (data != IntPtr.Zero && width > 0 && height > 0)
            {
                int tightRow = (int)tightRowLong;
                int srcStride = AlignRowBytes(tightRow, _unpackAlignment);
                byte* srcBase = (byte*)data;
                fixed (byte* dstBase = texLevel.Data)
                {
                    if (srcStride == tightRow)
                    {
                        Buffer.MemoryCopy(srcBase, dstBase, totalLong, totalLong);
                    }
                    else
                    {
                        for (int row = 0; row < height; row++)
                        {
                            Buffer.MemoryCopy(
                                srcBase + ((long)row * srcStride),
                                dstBase + ((long)row * tightRow),
                                tightRow,
                                tightRow);
                        }
                    }
                }
            }
            _texUploads++;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlTexSubImage2D(
        int target,
        int level,
        int x,
        int y,
        int width,
        int height,
        int format,
        int pixelType,
        IntPtr data)
    {
        if (data == IntPtr.Zero || width <= 0 || height <= 0 || x < 0 || y < 0)
        {
            return;
        }

        lock (StateLock)
        {
            int texId = GetBoundTextureIdLocked(target);
            if (texId <= 0)
            {
                return;
            }

            int bpp = ComputeBytesPerPixel(format, pixelType);
            var texLevel = GetOrCreateTextureLevelLocked(texId, target, level);
            if (texLevel.IsCompressed || texLevel.Data.Length == 0 || texLevel.Width == 0 || texLevel.Height == 0)
            {
                // 目标层级未预先分配时，按当前子区域尺寸补建缓冲
                int allocW = x + width;
                int allocH = y + height;
                long allocSize = (long)allocW * bpp * allocH;
                if (allocSize <= 0 || allocSize > int.MaxValue)
                {
                    return;
                }
                texLevel.Width = allocW;
                texLevel.Height = allocH;
                texLevel.BytesPerPixel = bpp;
                texLevel.IsCompressed = false;
                texLevel.BlockBytes = 0;
                texLevel.Data = new byte[(int)allocSize];
            }

            int dstBpp = texLevel.BytesPerPixel > 0 ? texLevel.BytesPerPixel : bpp;
            int srcRowBytes = width * bpp;
            int srcStride = AlignRowBytes(srcRowBytes, _unpackAlignment);
            int dstRowBytes = texLevel.Width * dstBpp;

            int copyWidth = Math.Min(width, texLevel.Width - x);
            int copyHeight = Math.Min(height, texLevel.Height - y);
            if (copyWidth <= 0 || copyHeight <= 0)
            {
                return;
            }

            int copyBytesPerRow = Math.Min(copyWidth * bpp, (texLevel.Width - x) * dstBpp);
            if (copyBytesPerRow <= 0)
            {
                return;
            }

            byte* srcBase = (byte*)data;
            fixed (byte* dstBase = texLevel.Data)
            {
                for (int row = 0; row < copyHeight; row++)
                {
                    long dstOffset = ((long)(y + row) * dstRowBytes) + ((long)x * dstBpp);
                    long srcOffset = (long)row * srcStride;
                    if (dstOffset >= 0 && dstOffset + copyBytesPerRow <= texLevel.Data.Length)
                    {
                        Buffer.MemoryCopy(
                            srcBase + srcOffset,
                            dstBase + dstOffset,
                            copyBytesPerRow,
                            copyBytesPerRow);
                    }
                }
            }
            _texUploads++;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlGetTexImage(int target, int level, int format, int pixelType, IntPtr pixels)
    {
        if (pixels == IntPtr.Zero)
        {
            return;
        }

        lock (StateLock)
        {
            int texId = GetBoundTextureIdLocked(target);
            if (texId <= 0 || !Textures.TryGetValue(texId, out var levels) || !levels.TryGetValue((target, level), out var texLevel))
            {
                return;
            }
            if (texLevel.IsCompressed || texLevel.Data.Length == 0 || texLevel.Width <= 0 || texLevel.Height <= 0)
            {
                return;
            }

            int storedBpp = texLevel.BytesPerPixel > 0 ? texLevel.BytesPerPixel : ComputeBytesPerPixel(format, pixelType);
            int outBpp = ComputeBytesPerPixel(format, pixelType);
            int tightSrcRow = texLevel.Width * storedBpp;
            int tightDstRow = texLevel.Width * outBpp;
            int dstStride = AlignRowBytes(tightDstRow, _packAlignment);
            int copyBytesPerRow = Math.Min(tightSrcRow, tightDstRow);

            byte* dstBase = (byte*)pixels;
            fixed (byte* srcBase = texLevel.Data)
            {
                if (dstStride == tightSrcRow && copyBytesPerRow == tightSrcRow)
                {
                    Buffer.MemoryCopy(srcBase, dstBase, texLevel.Data.Length, texLevel.Data.Length);
                }
                else
                {
                    for (int row = 0; row < texLevel.Height; row++)
                    {
                        long srcOffset = (long)row * tightSrcRow;
                        long dstOffset = (long)row * dstStride;
                        if (srcOffset + copyBytesPerRow <= texLevel.Data.Length)
                        {
                            Buffer.MemoryCopy(
                                srcBase + srcOffset,
                                dstBase + dstOffset,
                                copyBytesPerRow,
                                copyBytesPerRow);
                        }
                    }
                }
            }
            _texReads++;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlCompressedTexImage2D(
        int target,
        int level,
        int internalFormat,
        int width,
        int height,
        int _border,
        int imageSize,
        IntPtr data)
    {
        if (width < 0 || height < 0 || imageSize < 0)
        {
            return;
        }

        lock (StateLock)
        {
            int texId = GetBoundTextureIdLocked(target);
            if (texId <= 0)
            {
                return;
            }

            var texLevel = GetOrCreateTextureLevelLocked(texId, target, level);
            texLevel.Width = width;
            texLevel.Height = height;
            texLevel.BytesPerPixel = 0;
            texLevel.InternalFormat = internalFormat;
            texLevel.IsCompressed = true;
            texLevel.BlockBytes = GetCompressedBlockBytes(internalFormat);
            texLevel.Data = imageSize == 0 ? Array.Empty<byte>() : new byte[imageSize];

            if (data != IntPtr.Zero && imageSize > 0)
            {
                fixed (byte* dstBase = texLevel.Data)
                {
                    Buffer.MemoryCopy((void*)data, dstBase, imageSize, imageSize);
                }
            }
            _texUploads++;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlCompressedTexSubImage2D(
        int target,
        int level,
        int xOffset,
        int yOffset,
        int width,
        int height,
        int format,
        int imageSize,
        IntPtr data)
    {
        if (data == IntPtr.Zero || imageSize <= 0 || width <= 0 || height <= 0)
        {
            return;
        }

        lock (StateLock)
        {
            int texId = GetBoundTextureIdLocked(target);
            if (texId <= 0)
            {
                return;
            }

            var texLevel = GetOrCreateTextureLevelLocked(texId, target, level);
            int blockBytes = texLevel.BlockBytes > 0 ? texLevel.BlockBytes : GetCompressedBlockBytes(format);
            if (!texLevel.IsCompressed || texLevel.Data.Length == 0)
            {
                texLevel.Width = Math.Max(texLevel.Width, xOffset + width);
                texLevel.Height = Math.Max(texLevel.Height, yOffset + height);
                texLevel.InternalFormat = format;
                texLevel.IsCompressed = true;
                texLevel.BlockBytes = blockBytes;
                int blocksX = Math.Max(1, (texLevel.Width + 3) / 4);
                int blocksY = Math.Max(1, (texLevel.Height + 3) / 4);
                texLevel.Data = new byte[Math.Max(imageSize, blocksX * blocksY * blockBytes)];
            }

            int dstBlocksX = Math.Max(1, (texLevel.Width + 3) / 4);
            int subBlocksX = Math.Max(1, (width + 3) / 4);
            int subBlocksY = Math.Max(1, (height + 3) / 4);
            int dstRowBytes = dstBlocksX * blockBytes;
            int subRowBytes = subBlocksX * blockBytes;

            byte* srcBase = (byte*)data;
            fixed (byte* dstBase = texLevel.Data)
            {
                if (xOffset == 0 && yOffset == 0 && imageSize == texLevel.Data.Length)
                {
                    Buffer.MemoryCopy(srcBase, dstBase, imageSize, imageSize);
                }
                else
                {
                    int startBlockX = xOffset / 4;
                    int startBlockY = yOffset / 4;
                    for (int by = 0; by < subBlocksY; by++)
                    {
                        long srcOffset = (long)by * subRowBytes;
                        long dstOffset = ((long)(startBlockY + by) * dstRowBytes) + ((long)startBlockX * blockBytes);
                        if (srcOffset + subRowBytes <= imageSize && dstOffset >= 0 && dstOffset + subRowBytes <= texLevel.Data.Length)
                        {
                            Buffer.MemoryCopy(srcBase + srcOffset, dstBase + dstOffset, subRowBytes, subRowBytes);
                        }
                    }
                }
            }
            _texUploads++;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlGetCompressedTexImage(int target, int level, IntPtr pixels)
    {
        if (pixels == IntPtr.Zero)
        {
            return;
        }

        lock (StateLock)
        {
            int texId = GetBoundTextureIdLocked(target);
            if (texId <= 0 || !Textures.TryGetValue(texId, out var levels) || !levels.TryGetValue((target, level), out var texLevel))
            {
                return;
            }
            if (!texLevel.IsCompressed || texLevel.Data.Length == 0)
            {
                return;
            }
            fixed (byte* srcBase = texLevel.Data)
            {
                Buffer.MemoryCopy(srcBase, (void*)pixels, texLevel.Data.Length, texLevel.Data.Length);
            }
            _texReads++;
        }
    }

    // -------------------- 内存 Buffer（VBO / IBO）实现 --------------------

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlGenBuffers(int count, int* ids)
    {
        if (ids == null || count <= 0)
        {
            return;
        }
        lock (StateLock)
        {
            for (int i = 0; i < count; i++)
            {
                int id = _nextBufferId++;
                ids[i] = id;
                Buffers[id] = new BufferEntry();
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlBindBuffer(int target, int buffer)
    {
        lock (StateLock)
        {
            BoundBufferByTarget[target] = buffer;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlBufferData(int target, IntPtr size, IntPtr data, int _usage)
    {
        long len = size.ToInt64();
        if (len < 0 || len > int.MaxValue)
        {
            return;
        }

        lock (StateLock)
        {
            if (!BoundBufferByTarget.TryGetValue(target, out int id) || id <= 0)
            {
                return;
            }
            if (!Buffers.TryGetValue(id, out var entry))
            {
                entry = new BufferEntry();
                Buffers[id] = entry;
            }
            entry.ReleasePin();
            entry.Data = len == 0 ? Array.Empty<byte>() : new byte[(int)len];
            if (data != IntPtr.Zero && len > 0)
            {
                fixed (byte* dstBase = entry.Data)
                {
                    Buffer.MemoryCopy((void*)data, dstBase, len, len);
                }
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlBufferSubData(int target, IntPtr offset, IntPtr size, IntPtr data)
    {
        long off = offset.ToInt64();
        long len = size.ToInt64();
        if (data == IntPtr.Zero || off < 0 || len <= 0)
        {
            return;
        }

        lock (StateLock)
        {
            if (!BoundBufferByTarget.TryGetValue(target, out int id) || id <= 0 || !Buffers.TryGetValue(id, out var entry))
            {
                return;
            }
            if (off + len > entry.Data.Length)
            {
                return;
            }
            fixed (byte* dstBase = entry.Data)
            {
                Buffer.MemoryCopy((void*)data, dstBase + off, len, len);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GlMapBuffer(int target, int _access)
    {
        lock (StateLock)
        {
            if (!BoundBufferByTarget.TryGetValue(target, out int id) || id <= 0 || !Buffers.TryGetValue(id, out var entry))
            {
                return IntPtr.Zero;
            }
            if (entry.Data.Length == 0)
            {
                return IntPtr.Zero;
            }
            if (!entry.IsPinned)
            {
                entry.PinnedHandle = GCHandle.Alloc(entry.Data, GCHandleType.Pinned);
                entry.IsPinned = true;
            }
            return entry.PinnedHandle.AddrOfPinnedObject();
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlUnmapBuffer(int target)
    {
        lock (StateLock)
        {
            if (BoundBufferByTarget.TryGetValue(target, out int id) && id > 0 && Buffers.TryGetValue(id, out var entry))
            {
                entry.ReleasePin();
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlDeleteBuffers(int count, int* ids)
    {
        if (ids == null || count <= 0)
        {
            return;
        }
        lock (StateLock)
        {
            for (int i = 0; i < count; i++)
            {
                int id = ids[i];
                if (id <= 0)
                {
                    continue;
                }
                if (Buffers.Remove(id, out var entry))
                {
                    entry.ReleasePin();
                }
                List<int>? stale = null;
                foreach (var kv in BoundBufferByTarget)
                {
                    if (kv.Value == id)
                    {
                        stale ??= new List<int>();
                        stale.Add(kv.Key);
                    }
                }
                if (stale != null)
                {
                    foreach (var key in stale)
                    {
                        BoundBufferByTarget[key] = 0;
                    }
                }
            }
        }
    }

    // -------------------- Shader / Program / FBO / Query --------------------

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GlCreateShader(int _type)
    {
        lock (StateLock)
        {
            int id = _nextShaderId++;
            Shaders.Add(id);
            return id;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GlIsShader(int shaderId)
    {
        lock (StateLock)
        {
            return Shaders.Contains(shaderId) ? 1 : 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlDeleteShader(int shaderId)
    {
        lock (StateLock)
        {
            Shaders.Remove(shaderId);
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GlCreateProgram()
    {
        lock (StateLock)
        {
            int id = _nextProgramId++;
            Programs.Add(id);
            return id;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GlIsProgram(int programId)
    {
        lock (StateLock)
        {
            return Programs.Contains(programId) ? 1 : 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlDeleteProgram(int programId)
    {
        lock (StateLock)
        {
            Programs.Remove(programId);
            AttribLocations.Remove(programId);
            NextAttribSlot.Remove(programId);
            UniformLocations.Remove(programId);
            NextUniformSlot.Remove(programId);
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlGetShaderOrProgramIv(int _id, int pname, int* value)
    {
        if (value == null)
        {
            return;
        }
        *value = pname == GlInfoLogLength ? 0 : 1;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlGetInfoLog(int _id, int bufSize, IntPtr length, IntPtr infoLog)
    {
        if (length != IntPtr.Zero)
        {
            *(int*)length = 0;
        }
        if (infoLog != IntPtr.Zero && bufSize > 0)
        {
            *(byte*)infoLog = 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GlGetAttribLocation(int programId, IntPtr namePtr)
    {
        var name = namePtr != IntPtr.Zero ? (Marshal.PtrToStringAnsi(namePtr) ?? string.Empty) : string.Empty;
        lock (StateLock)
        {
            if (!AttribLocations.TryGetValue(programId, out var map))
            {
                map = new Dictionary<string, int>(StringComparer.Ordinal);
                AttribLocations[programId] = map;
            }
            if (map.TryGetValue(name, out int existing))
            {
                return existing;
            }
            // 必须控制在 0..15 范围内，防止 GraphicsDevice._newEnabledVertexAttributes[loc] 越界
            int next = NextAttribSlot.TryGetValue(programId, out int cur) ? cur : 0;
            int assigned = next < 16 ? next : (next % 16);
            NextAttribSlot[programId] = next + 1;
            map[name] = assigned;
            return assigned;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GlGetUniformLocation(int programId, IntPtr namePtr)
    {
        var name = namePtr != IntPtr.Zero ? (Marshal.PtrToStringAnsi(namePtr) ?? string.Empty) : string.Empty;
        lock (StateLock)
        {
            if (!UniformLocations.TryGetValue(programId, out var map))
            {
                map = new Dictionary<string, int>(StringComparer.Ordinal);
                UniformLocations[programId] = map;
            }
            if (map.TryGetValue(name, out int existing))
            {
                return existing;
            }
            int next = NextUniformSlot.TryGetValue(programId, out int cur) ? cur : 0;
            NextUniformSlot[programId] = next + 1;
            map[name] = next;
            return next;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlGenFramebuffers(int count, int* ids)
    {
        if (ids == null || count <= 0)
        {
            return;
        }
        lock (StateLock)
        {
            for (int i = 0; i < count; i++)
            {
                int id = _nextFramebufferId++;
                ids[i] = id;
                Framebuffers.Add(id);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlDeleteFramebuffers(int count, int* ids)
    {
        if (ids == null || count <= 0)
        {
            return;
        }
        lock (StateLock)
        {
            for (int i = 0; i < count; i++)
            {
                Framebuffers.Remove(ids[i]);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GlCheckFramebufferStatus(int _target) => GlFramebufferComplete;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlGenRenderbuffers(int count, int* ids)
    {
        if (ids == null || count <= 0)
        {
            return;
        }
        lock (StateLock)
        {
            for (int i = 0; i < count; i++)
            {
                int id = _nextRenderbufferId++;
                ids[i] = id;
                Renderbuffers.Add(id);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlDeleteRenderbuffers(int count, int* ids)
    {
        if (ids == null || count <= 0)
        {
            return;
        }
        lock (StateLock)
        {
            for (int i = 0; i < count; i++)
            {
                Renderbuffers.Remove(ids[i]);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlGenQueries(int count, int* ids)
    {
        if (ids == null || count <= 0)
        {
            return;
        }
        lock (StateLock)
        {
            for (int i = 0; i < count; i++)
            {
                int id = _nextQueryId++;
                ids[i] = id;
                Queries.Add(id);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlDeleteQueries(int count, int* ids)
    {
        if (ids == null || count <= 0)
        {
            return;
        }
        lock (StateLock)
        {
            for (int i = 0; i < count; i++)
            {
                Queries.Remove(ids[i]);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GlGetQueryObject(int _queryId, int _pname, int* ready)
    {
        if (ready != null)
        {
            *ready = 1;
        }
    }

    // -------------------- No-op 桩函数（严格匹配 MonoGame 委托签名） --------------------

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop0() { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop1i(int _a) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop1p(IntPtr _a) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop1f(float _a) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop2i(int _a, int _b) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop2f(float _a, float _b) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop2d(double _a, double _b) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop2ip(int _a, IntPtr _b) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop3i(int _a, int _b, int _c) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop2if(int _a, int _b, float _c) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop2ipf(int _a, int _b, float* _c) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop4i(int _a, int _b, int _c, int _d) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop4f(float _a, float _b, float _c, float _d) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop5i(int _a, int _b, int _c, int _d, int _e) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop6i(int _a, int _b, int _c, int _d, int _e, int _f) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Noop10i(int _a, int _b, int _c, int _d, int _e, int _f, int _g, int _h, int _i, int _j) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void NoopDrawElements(int _prim, int _count, int _elemType, IntPtr _offset) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void NoopDrawElementsInstanced(int _prim, int _count, int _elemType, IntPtr _offset, int _instances) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void NoopDrawElementsInstancedBaseInstance(int _prim, int _count, int _elemType, IntPtr _offset, int _instances, int _baseInst) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void NoopVertexAttribPointer(int _loc, int _elemCount, int _type, int _normalize, int _stride, IntPtr _data) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void NoopShaderSource(int _shader, int _count, IntPtr _code, int* _length) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void NoopTexImage3D(int _target, int _level, int _internalFmt, int _w, int _h, int _d, int _border, int _fmt, int _type, IntPtr _data) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void NoopTexSubImage3D(int _target, int _level, int _x, int _y, int _z, int _w, int _h, int _d, int _fmt, int _type, IntPtr _data) { }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void NoopDiscardFramebuffer(int _target, int _numAttachments, IntPtr _attachments) { }
}
