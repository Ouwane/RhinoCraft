using System;
using System.Runtime.InteropServices;

namespace RhinoCraft
{
    /// <summary>
    /// Minimal, zero-dependency OpenGL 3.3+ bindings via opengl32.dll + wglGetProcAddress.
    /// Used inside Rhino 8's OpenGL DisplayConduit context.
    /// </summary>
    internal static class GL
    {
        // Constants
        public const int GL_TRIANGLES = 0x0004;
        public const int GL_DEPTH_BUFFER_BIT = 0x00000100;
        public const int GL_COLOR_BUFFER_BIT = 0x00004000;
        public const int GL_FALSE = 0;
        public const int GL_TRUE = 1;
        public const int GL_LESS = 0x0201;
        public const int GL_LEQUAL = 0x0203;
        public const int GL_SRC_ALPHA = 0x0302;
        public const int GL_ONE_MINUS_SRC_ALPHA = 0x0303;
        public const int GL_DST_COLOR = 0x0306;
        public const int GL_ZERO = 0;
        public const int GL_ONE = 1;

        public const int GL_CULL_FACE = 0x0B44;
        public const int GL_DEPTH_TEST = 0x0B71;
        public const int GL_DEPTH_WRITEMASK = 0x0B72;
        public const int GL_DEPTH_FUNC = 0x0B74;
        public const int GL_VIEWPORT = 0x0BA2;
        public const int GL_BLEND = 0x0BE2;
        public const int GL_SCISSOR_TEST = 0x0C11;
        public const int GL_COLOR_WRITEMASK = 0x0C23;
        public const int GL_UNPACK_ALIGNMENT = 0x0CF5;
        public const int GL_TEXTURE_2D = 0x0DE1;
        public const int GL_TEXTURE_BINDING_2D = 0x8069;

        public const int GL_UNSIGNED_BYTE = 0x1401;
        public const int GL_UNSIGNED_INT = 0x1405;
        public const int GL_FLOAT = 0x1406;
        public const int GL_DEPTH_COMPONENT = 0x1902;
        public const int GL_RGBA = 0x1908;
        public const int GL_RENDERER = 0x1F01;
        public const int GL_VERSION = 0x1F02;

        public const int GL_NEAREST = 0x2600;
        public const int GL_LINEAR = 0x2601;
        public const int GL_TEXTURE_MAG_FILTER = 0x2800;
        public const int GL_TEXTURE_MIN_FILTER = 0x2801;
        public const int GL_TEXTURE_WRAP_S = 0x2802;
        public const int GL_TEXTURE_WRAP_T = 0x2803;
        public const int GL_CLAMP_TO_BORDER = 0x812D;
        public const int GL_CLAMP_TO_EDGE = 0x812F;
        public const int GL_TEXTURE_BORDER_COLOR = 0x1004;
        public const int GL_TEXTURE_COMPARE_MODE = 0x884C;
        public const int GL_TEXTURE_COMPARE_FUNC = 0x884D;
        public const int GL_COMPARE_REF_TO_TEXTURE = 0x884E;

        public const int GL_RGBA8 = 0x8058;
        public const int GL_DEPTH_COMPONENT24 = 0x81A6;
        public const int GL_DEPTH_COMPONENT32F = 0x8CAC;
        public const int GL_DEPTH24_STENCIL8 = 0x88F0;
        public const int GL_DEPTH_STENCIL = 0x84F9;
        public const int GL_UNSIGNED_INT_24_8 = 0x84FA;

        public const int GL_TEXTURE0 = 0x84C0;
        public const int GL_ACTIVE_TEXTURE = 0x84E0;
        public const int GL_DEPTH_CLAMP = 0x864F;
        public const int GL_ARRAY_BUFFER = 0x8892;
        public const int GL_ARRAY_BUFFER_BINDING = 0x8894;
        public const int GL_STATIC_DRAW = 0x88E4;
        public const int GL_DYNAMIC_DRAW = 0x88E8;

        public const int GL_FRAGMENT_SHADER = 0x8B30;
        public const int GL_VERTEX_SHADER = 0x8B31;
        public const int GL_COMPILE_STATUS = 0x8B81;
        public const int GL_LINK_STATUS = 0x8B82;
        public const int GL_INFO_LOG_LENGTH = 0x8B84;
        public const int GL_CURRENT_PROGRAM = 0x8B8D;

        public const int GL_VERTEX_ARRAY_BINDING = 0x85B5;
        public const int GL_READ_FRAMEBUFFER = 0x8CA8;
        public const int GL_DRAW_FRAMEBUFFER = 0x8CA9;
        public const int GL_DRAW_FRAMEBUFFER_BINDING = 0x8CA6;
        public const int GL_READ_FRAMEBUFFER_BINDING = 0x8CAA;
        public const int GL_COLOR_ATTACHMENT0 = 0x8CE0;
        public const int GL_DEPTH_ATTACHMENT = 0x8D00;
        public const int GL_DEPTH_STENCIL_ATTACHMENT = 0x821A;
        public const int GL_FRAMEBUFFER = 0x8D40;
        public const int GL_FRAMEBUFFER_COMPLETE = 0x8CD5;

        public const int GL_CLIP_DEPTH_MODE = 0x935D;
        public const int GL_ZERO_TO_ONE = 0x935F;

        // Core OpenGL 1.1 exports from opengl32.dll
        [DllImport("opengl32.dll")] public static extern IntPtr wglGetCurrentContext();
        [DllImport("opengl32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr wglGetProcAddress(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr LoadLibrary(string lpFileName);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [DllImport("opengl32.dll")] public static extern int glGetError();
        [DllImport("opengl32.dll")] public static extern IntPtr glGetString(int name);
        [DllImport("opengl32.dll")] public static extern void glGetIntegerv(int pname, int[] data);
        [DllImport("opengl32.dll")] public static extern void glGetIntegerv(int pname, out int data);
        [DllImport("opengl32.dll")] public static extern void glGetBooleanv(int pname, byte[] data);
        [DllImport("opengl32.dll")] public static extern byte glIsEnabled(int cap);
        [DllImport("opengl32.dll")] public static extern void glEnable(int cap);
        [DllImport("opengl32.dll")] public static extern void glDisable(int cap);
        [DllImport("opengl32.dll")] public static extern void glDepthFunc(int func);
        [DllImport("opengl32.dll")] public static extern void glDepthMask(byte flag);
        [DllImport("opengl32.dll")] public static extern void glColorMask(byte r, byte g, byte b, byte a);
        [DllImport("opengl32.dll")] public static extern void glBlendFunc(int sfactor, int dfactor);
        [DllImport("opengl32.dll")] public static extern void glViewport(int x, int y, int width, int height);
        [DllImport("opengl32.dll")] public static extern void glClear(int mask);
        [DllImport("opengl32.dll")] public static extern void glClearDepth(double depth);
        [DllImport("opengl32.dll")] public static extern void glDrawBuffer(int buf);
        [DllImport("opengl32.dll")] public static extern void glReadBuffer(int mode);
        [DllImport("opengl32.dll")] public static extern void glGenTextures(int n, out uint textures);
        [DllImport("opengl32.dll")] public static extern void glDeleteTextures(int n, ref uint textures);
        [DllImport("opengl32.dll")] public static extern void glBindTexture(int target, uint texture);
        [DllImport("opengl32.dll")] public static extern void glTexImage2D(int target, int level, int internalformat, int width, int height, int border, int format, int type, IntPtr pixels);
        [DllImport("opengl32.dll")] public static extern void glTexParameteri(int target, int pname, int param);
        [DllImport("opengl32.dll")] public static extern void glTexParameterfv(int target, int pname, float[] param);
        [DllImport("opengl32.dll")] public static extern void glDrawArrays(int mode, int first, int count);

        // OpenGL 2.0 / 3.3 extension delegates
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void ActiveTextureDel(int texture);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void GenBuffersDel(int n, out uint buffers);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void DeleteBuffersDel(int n, ref uint buffers);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void BindBufferDel(int target, uint buffer);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void BufferDataFloatDel(int target, IntPtr size, float[] data, int usage);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void GenVertexArraysDel(int n, out uint arrays);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void DeleteVertexArraysDel(int n, ref uint arrays);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void BindVertexArrayDel(uint array);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void EnableVertexAttribArrayDel(uint index);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void DisableVertexAttribArrayDel(uint index);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void VertexAttribPointerDel(uint index, int size, int type, byte normalized, int stride, IntPtr pointer);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void GenFramebuffersDel(int n, out uint ids);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void DeleteFramebuffersDel(int n, ref uint ids);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void BindFramebufferDel(int target, uint framebuffer);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void FramebufferTexture2DDel(int target, int attachment, int textarget, uint texture, int level);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int CheckFramebufferStatusDel(int target);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void BlitFramebufferDel(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, int mask, int filter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate uint CreateShaderDel(int type);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void DeleteShaderDel(uint shader);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void ShaderSourceDel(uint shader, int count, string[] strings, int[] lengths);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void CompileShaderDel(uint shader);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void GetShaderivDel(uint shader, int pname, out int param);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] public delegate void GetShaderInfoLogDel(uint shader, int maxLength, out int length, System.Text.StringBuilder infoLog);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate uint CreateProgramDel();
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void DeleteProgramDel(uint program);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void AttachShaderDel(uint program, uint shader);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void LinkProgramDel(uint program);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void GetProgramivDel(uint program, int pname, out int param);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] public delegate void GetProgramInfoLogDel(uint program, int maxLength, out int length, System.Text.StringBuilder infoLog);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void UseProgramDel(uint program);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] public delegate int GetUniformLocationDel(uint program, string name);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void Uniform1iDel(int location, int v0);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void Uniform1fDel(int location, float v0);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void Uniform2fDel(int location, float v0, float v1);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void Uniform3fDel(int location, float v0, float v1, float v2);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void UniformMatrix4fvDel(int location, int count, byte transpose, float[] value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void BindSamplerDel(uint unit, uint sampler);

        public static ActiveTextureDel ActiveTexture;
        public static GenBuffersDel GenBuffers;
        public static DeleteBuffersDel DeleteBuffers;
        public static BindBufferDel BindBuffer;
        public static BufferDataFloatDel BufferDataFloat;
        public static GenVertexArraysDel GenVertexArrays;
        public static DeleteVertexArraysDel DeleteVertexArrays;
        public static BindVertexArrayDel BindVertexArray;
        public static EnableVertexAttribArrayDel EnableVertexAttribArray;
        public static DisableVertexAttribArrayDel DisableVertexAttribArray;
        public static VertexAttribPointerDel VertexAttribPointer;

        public static GenFramebuffersDel GenFramebuffers;
        public static DeleteFramebuffersDel DeleteFramebuffers;
        public static BindFramebufferDel BindFramebuffer;
        public static FramebufferTexture2DDel FramebufferTexture2D;
        public static CheckFramebufferStatusDel CheckFramebufferStatus;
        public static BlitFramebufferDel BlitFramebuffer;

        public static CreateShaderDel CreateShader;
        public static DeleteShaderDel DeleteShader;
        public static ShaderSourceDel ShaderSource;
        public static CompileShaderDel CompileShader;
        public static GetShaderivDel GetShaderiv;
        public static GetShaderInfoLogDel GetShaderInfoLog;

        public static CreateProgramDel CreateProgram;
        public static DeleteProgramDel DeleteProgram;
        public static AttachShaderDel AttachShader;
        public static LinkProgramDel LinkProgram;
        public static GetProgramivDel GetProgramiv;
        public static GetProgramInfoLogDel GetProgramInfoLog;
        public static UseProgramDel UseProgram;
        public static GetUniformLocationDel GetUniformLocation;

        public static Uniform1iDel Uniform1i;
        public static Uniform1fDel Uniform1f;
        public static Uniform2fDel Uniform2f;
        public static Uniform3fDel Uniform3f;
        public static UniformMatrix4fvDel UniformMatrix4fv;
        public static BindSamplerDel BindSampler;

        private static bool _loaded;
        private static IntPtr _glModule;

        public static bool EnsureLoaded()
        {
            if (_loaded) return true;
            if (wglGetCurrentContext() == IntPtr.Zero) return false;

            _glModule = LoadLibrary("opengl32.dll");
            try
            {
                ActiveTexture = Load<ActiveTextureDel>("glActiveTexture");
                GenBuffers = Load<GenBuffersDel>("glGenBuffers");
                DeleteBuffers = Load<DeleteBuffersDel>("glDeleteBuffers");
                BindBuffer = Load<BindBufferDel>("glBindBuffer");
                BufferDataFloat = Load<BufferDataFloatDel>("glBufferData");
                GenVertexArrays = Load<GenVertexArraysDel>("glGenVertexArrays");
                DeleteVertexArrays = Load<DeleteVertexArraysDel>("glDeleteVertexArrays");
                BindVertexArray = Load<BindVertexArrayDel>("glBindVertexArray");
                EnableVertexAttribArray = Load<EnableVertexAttribArrayDel>("glEnableVertexAttribArray");
                DisableVertexAttribArray = Load<DisableVertexAttribArrayDel>("glDisableVertexAttribArray");
                VertexAttribPointer = Load<VertexAttribPointerDel>("glVertexAttribPointer");

                GenFramebuffers = Load<GenFramebuffersDel>("glGenFramebuffers");
                DeleteFramebuffers = Load<DeleteFramebuffersDel>("glDeleteFramebuffers");
                BindFramebuffer = Load<BindFramebufferDel>("glBindFramebuffer");
                FramebufferTexture2D = Load<FramebufferTexture2DDel>("glFramebufferTexture2D");
                CheckFramebufferStatus = Load<CheckFramebufferStatusDel>("glCheckFramebufferStatus");
                BlitFramebuffer = Load<BlitFramebufferDel>("glBlitFramebuffer");

                CreateShader = Load<CreateShaderDel>("glCreateShader");
                DeleteShader = Load<DeleteShaderDel>("glDeleteShader");
                ShaderSource = Load<ShaderSourceDel>("glShaderSource");
                CompileShader = Load<CompileShaderDel>("glCompileShader");
                GetShaderiv = Load<GetShaderivDel>("glGetShaderiv");
                GetShaderInfoLog = Load<GetShaderInfoLogDel>("glGetShaderInfoLog");

                CreateProgram = Load<CreateProgramDel>("glCreateProgram");
                DeleteProgram = Load<DeleteProgramDel>("glDeleteProgram");
                AttachShader = Load<AttachShaderDel>("glAttachShader");
                LinkProgram = Load<LinkProgramDel>("glLinkProgram");
                GetProgramiv = Load<GetProgramivDel>("glGetProgramiv");
                GetProgramInfoLog = Load<GetProgramInfoLogDel>("glGetProgramInfoLog");
                UseProgram = Load<UseProgramDel>("glUseProgram");
                GetUniformLocation = Load<GetUniformLocationDel>("glGetUniformLocation");

                Uniform1i = Load<Uniform1iDel>("glUniform1i");
                Uniform1f = Load<Uniform1fDel>("glUniform1f");
                Uniform2f = Load<Uniform2fDel>("glUniform2f");
                Uniform3f = Load<Uniform3fDel>("glUniform3f");
                UniformMatrix4fv = Load<UniformMatrix4fvDel>("glUniformMatrix4fv");
                BindSampler = LoadOptional<BindSamplerDel>("glBindSampler");

                _loaded = CreateProgram != null && GenFramebuffers != null && GenVertexArrays != null && BlitFramebuffer != null;
                return _loaded;
            }
            catch
            {
                _loaded = false;
                return false;
            }
        }

        private static T Load<T>(string name) where T : class
        {
            var fn = LoadOptional<T>(name);
            if (fn == null) throw new InvalidOperationException("Missing OpenGL proc: " + name);
            return fn;
        }

        private static T LoadOptional<T>(string name) where T : class
        {
            IntPtr p = wglGetProcAddress(name);
            long v = p.ToInt64();
            if (v == 0 || v == 1 || v == 2 || v == 3 || v == -1)
            {
                if (_glModule != IntPtr.Zero)
                    p = GetProcAddress(_glModule, name);
            }
            if (p == IntPtr.Zero) return null;
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }
    }
}
