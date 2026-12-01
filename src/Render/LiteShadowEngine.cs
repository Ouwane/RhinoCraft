using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Rhino;
using Rhino.Display;
using Rhino.Geometry;

namespace RhinoCraft
{
    /// <summary>
    /// Ultra-lightweight DisplayConduit enabled ONLY during Turbo Direct-GPU mode.
    /// Skips Rhino's slow single-threaded per-object CAD draw loop on the active game viewport
    /// while leaving every other viewport and the user's .3dm document 100% untouched.
    /// </summary>
    internal sealed class TurboCullConduit : DisplayConduit
    {
        public Guid TargetViewportId;

        protected override void ObjectCulling(CullObjectEventArgs e)
        {
            if (e.Viewport.Id == TargetViewportId)
            {
                e.CullObject = true;
            }
        }
    }

    /// <summary>
    /// High-performance GPU rendering & shadow engine tailored for Ryzen 7 9700X + RTX 4070 / Radeon Graphics:
    ///  - Mode A (Turbo Direct-VBO Mode, auto-enabled on large files or F4 toggle):
    ///    Bypasses Rhino's 100,000-object CAD draw overhead completely and renders merged 28m x 28m
    ///    spatial VBO chunks directly in OpenGL 3.3 with 2-tier distance LOD, frustum culling,
    ///    procedural 1px SketchUp crease edges, 2-cascade hardware sampler2DShadow PCF, and horizon fog!
    ///  - Mode B (Native SunLite SketchUp Overlay Mode):
    ///    Uses zero-color-blit hardware multiplicative+additive blending (GL_ONE, GL_SRC_ALPHA) +
    ///    sampler2DShadow hardware PCF so even integrated GPUs run with minimal memory bandwidth.
    /// </summary>
    internal sealed class LiteShadowEngine : IDisposable
    {
        private const double NearRadius = 21.0;
        private const double FarRadius = 128.0;
        private const double LightZExtent = 260.0;
        private const int VertexStrideBytes = CollisionWorld.FloatsPerGpuVert * sizeof(float); // 36 bytes

        private CollisionWorld _world;
        private readonly List<WorldChunk> _gpuResident = new List<WorldChunk>(512);
        private long _activeGpuBytes;
        private long _maxActiveGpuBytes = 512L * 1024 * 1024;
        private long _maxUploadBytesPerFrame = 48L * 1024 * 1024;
        private long _frameCounter;

        public string GpuName { get; private set; } = "OpenGL";
        public bool IsIntegratedGpu { get; private set; }
        public int ShadowMapSize { get; private set; } = 1536;
        public int TotalChunks => _world?.Chunks?.Length ?? 0;
        public int ResidentChunks => _gpuResident.Count;
        public int LastDrawCalls { get; private set; }
        public bool ActiveTurboMode { get; set; }

        // Dynamic VBO (placed Minecraft blocks + Steve's shadow boxes; 10-float stride!)
        private float[] _dynVerts = new float[20480];
        private int _dynOpaqueBlockVerts;
        private int _dynGlassBlockStart;
        private int _dynGlassBlockVerts;
        private int _dynSteveStart;
        private int _dynSteveVerts;
        private int _dynTotalVertCount;
        private uint _dynVbo;

        private readonly List<WorldChunk> _visibleGlassChunks = new List<WorldChunk>(128);
        private float[] _cachedRelToClip;
        private Point3d _cachedCamRelPos;
        private Vector3d _cachedLightDir;
        private Vector3f _cachedSunCol, _cachedFogCol;
        private float _cachedFogStart, _cachedFogEnd;

        // Cached Far Cascade tracking
        private Point3d _lastFarPlayerRel = new Point3d(1e9, 1e9, 1e9);
        private Vector3d _lastFarSun = Vector3d.Unset;
        private int _lastDynamicBlockCount = -1;
        private readonly float[] _light0Mat = new float[16];
        private readonly float[] _light1Mat = new float[16];

        // OpenGL handles
        private bool _glInitialized;
        private bool _glFailed;
        private bool _printedGpuHint;

        private uint _shadowProg;
        private int _uShadowMvp = -1;

        private uint _turboProg;
        private int _uTurboRelToClip = -1, _uTurboLight0 = -1, _uTurboLight1 = -1;
        private int _uTurboShadow0 = -1, _uTurboShadow1 = -1, _uTurboShadowsOn = -1, _uTurboIsGlass = -1;
        private int _uTurboCamRelPos = -1, _uTurboSunDir = -1;
        private int _uTurboSunCol = -1, _uTurboShadowTint = -1, _uTurboFogCol = -1, _uTurboFogParams = -1;

        private uint _compProg;
        private int _uSceneDepth = -1, _uShadowMap0 = -1, _uShadowMap1 = -1;
        private int _uZeroToOneDepth = -1;
        private int _uViewportOrigin = -1, _uViewportSize = -1;
        private int _uInvProj = -1, _uCamToRel = -1, _uLight0 = -1, _uLight1 = -1;
        private int _uCamRelPos = -1, _uSunDir = -1;
        private int _uShadowLuminance = -1, _uWarmAdd = -1, _uFogColor = -1, _uFogParams = -1;

        private uint _meshVao;
        private uint _quadVao;
        private uint _quadVbo;

        private uint _shadowFbo0, _shadowTex0;
        private uint _shadowFbo1, _shadowTex1;

        private uint _sceneDepthFbo, _sceneDepthTex;
        private int _sceneW, _sceneH;
        private int _depthFormatMode;

        // ------------------------------------------------------------------ World Attachment
        public void SetWorld(CollisionWorld world)
        {
            if (!ReferenceEquals(_world, world))
            {
                ClearWorldVbos();
                _world = world;
            }
            _lastFarSun = Vector3d.Unset;
            _lastDynamicBlockCount = -1;
        }

        public void InvalidateDynamicBlocks()
        {
            _lastDynamicBlockCount = -1;
        }

        // ------------------------------------------------------------------ Main Render Entry
        public void Render(DisplayPipeline dp, RhinoViewport vp, CollisionWorld world, Player player, SkyAndLight sky, double unitsPerMeter, double metersPerUnit)
        {
            if (_glFailed || dp == null || !dp.IsOpenGL || world == null)
                return;

            bool needSceneDraw = ActiveTurboMode;
            bool needShadows = Settings.EnableLiteShadows;
            if (!needSceneDraw && !needShadows) return;

            if (!ReferenceEquals(_world, world)) SetWorld(world);

            dp.Flush();
            if (!GL.EnsureLoaded()) return;

            while (GL.glGetError() != 0) { }

            // Save Rhino's OpenGL state
            GL.glGetIntegerv(GL.GL_CURRENT_PROGRAM, out int prevProg);
            GL.glGetIntegerv(GL.GL_VERTEX_ARRAY_BINDING, out int prevVao);
            GL.glGetIntegerv(GL.GL_ARRAY_BUFFER_BINDING, out int prevArrayBuf);
            GL.glGetIntegerv(GL.GL_DRAW_FRAMEBUFFER_BINDING, out int rhinoDrawFbo);
            GL.glGetIntegerv(GL.GL_READ_FRAMEBUFFER_BINDING, out int rhinoReadFbo);
            int[] prevVp = new int[4];
            GL.glGetIntegerv(GL.GL_VIEWPORT, prevVp);
            GL.glGetIntegerv(GL.GL_ACTIVE_TEXTURE, out int prevActiveTex);

            int[] prevTex2D = new int[3];
            int[] prevSampler = new int[3];
            for (int u = 0; u < 3; u++)
            {
                GL.ActiveTexture(GL.GL_TEXTURE0 + u);
                GL.glGetIntegerv(GL.GL_TEXTURE_BINDING_2D, out prevTex2D[u]);
                GL.glGetIntegerv(0x8919 /* GL_SAMPLER_BINDING */, out prevSampler[u]);
            }

            byte prevDepthTest = GL.glIsEnabled(GL.GL_DEPTH_TEST);
            byte prevCullFace = GL.glIsEnabled(GL.GL_CULL_FACE);
            byte prevBlend = GL.glIsEnabled(GL.GL_BLEND);
            byte prevScissor = GL.glIsEnabled(GL.GL_SCISSOR_TEST);
            byte prevDepthClamp = GL.glIsEnabled(GL.GL_DEPTH_CLAMP);
            GL.glGetIntegerv(GL.GL_DEPTH_FUNC, out int prevDepthFunc);
            byte[] prevDepthMask = new byte[1];
            GL.glGetBooleanv(GL.GL_DEPTH_WRITEMASK, prevDepthMask);
            byte[] prevColorMask = new byte[4];
            GL.glGetBooleanv(GL.GL_COLOR_WRITEMASK, prevColorMask);

            try
            {
                if (!_glInitialized && !InitGlObjects())
                {
                    _glFailed = true;
                    return;
                }

                int vx = prevVp[0], vy = prevVp[1], vw = prevVp[2], vh = prevVp[3];
                if (vw < 32 || vh < 32) return;

                _frameCounter++;
                long uploadedThisFrame = 0;
                LastDrawCalls = 0;

                if (prevScissor != 0) GL.glDisable(GL.GL_SCISSOR_TEST);
                for (uint u = 0; u < 3; u++) GL.BindSampler?.Invoke(u, 0);

                // In Native Mode (not Turbo), resolve Rhino's Depth buffer BEFORE any state changes
                if (!ActiveTurboMode)
                {
                    EnsureScreenDepthBuffer(vw, vh);
                    if (!BlitSceneDepth((uint)rhinoDrawFbo, vx, vy, vw, vh))
                        return;
                }

                Vector3d rawSun = sky.SunDirection;
                Vector3d lightDir = rawSun.Z >= -0.04
                    ? new Vector3d(rawSun.X, rawSun.Y, Math.Max(0.10, rawSun.Z))
                    : new Vector3d(-rawSun.X, -rawSun.Y, Math.Max(0.20, -rawSun.Z));
                lightDir.Unitize();

                Point3d origin = world.SceneOriginMeters;
                Point3d playerRel = new Point3d(player.Pos.X - origin.X, player.Pos.Y - origin.Y, player.Pos.Z - origin.Z);
                double renderDist = Math.Max(80.0, Math.Min(700.0, Settings.RenderDistance));

                // Update dynamic VBO (placed blocks + Steve's body boxes)
                BuildDynamicVerts(world, player);
                if (_dynTotalVertCount > 0)
                {
                    GL.BindBuffer(GL.GL_ARRAY_BUFFER, _dynVbo);
                    GL.BufferDataFloat(GL.GL_ARRAY_BUFFER, (IntPtr)(_dynTotalVertCount * CollisionWorld.FloatsPerGpuVert * sizeof(float)), _dynVerts, GL.GL_DYNAMIC_DRAW);
                }

                // 1) Shadow Map Cascades (when shadows enabled)
                if (needShadows)
                {
                    GL.UseProgram(_shadowProg);
                    GL.BindVertexArray(_meshVao);
                    GL.DisableVertexAttribArray(1);
                    GL.DisableVertexAttribArray(2);
                    GL.glColorMask(0, 0, 0, 0);
                    GL.glEnable(GL.GL_DEPTH_TEST);
                    GL.glDepthFunc(GL.GL_LESS);
                    GL.glDepthMask(1);
                    GL.glDisable(GL.GL_CULL_FACE);
                    GL.glEnable(GL.GL_DEPTH_CLAMP);
                    GL.glDisable(GL.GL_BLEND);
                    GL.glViewport(0, 0, ShadowMapSize, ShadowMapSize);

                    // Cascade 0: Near (±21m, opaque geometry + opaque blocks + Steve's body shadow; glass skipped so sun shines through!)
                    BuildLightMatrix(playerRel, lightDir, NearRadius, _light0Mat, out Vector3d lRight, out Vector3d lUp, out double cx0, out double cy0, out double cz0);
                    GL.BindFramebuffer(GL.GL_FRAMEBUFFER, _shadowFbo0);
                    GL.glClearDepth(1.0);
                    GL.glClear(GL.GL_DEPTH_BUFFER_BIT);
                    GL.UniformMatrix4fv(_uShadowMvp, 1, 0, _light0Mat);
                    DrawShadowChunks(lRight, lUp, lightDir, cx0, cy0, cz0, NearRadius, majorOnly: false, ref uploadedThisFrame);
                    if (_dynOpaqueBlockVerts > 0) DrawShadowVbo(_dynVbo, 0, _dynOpaqueBlockVerts);
                    if (_dynSteveVerts > 0) DrawShadowVbo(_dynVbo, _dynSteveStart, _dynSteveVerts);

                    // Cascade 1: Far (±128m, MAJOR opaque architectural geometry only, cached across 9m movement!)
                    double farRadius = Math.Min(FarRadius, renderDist * 0.85);
                    bool rebuildFar = !_lastFarSun.IsValid
                                   || (playerRel - _lastFarPlayerRel).Length > 9.0
                                   || (lightDir - _lastFarSun).Length > 0.004
                                   || _lastDynamicBlockCount != world.BlockList.Count;
                    if (rebuildFar)
                    {
                        _lastFarPlayerRel = playerRel;
                        _lastFarSun = lightDir;
                        _lastDynamicBlockCount = world.BlockList.Count;

                        BuildLightMatrix(playerRel, lightDir, farRadius, _light1Mat, out lRight, out lUp, out double cx1, out double cy1, out double cz1);
                        GL.BindFramebuffer(GL.GL_FRAMEBUFFER, _shadowFbo1);
                        GL.glClearDepth(1.0);
                        GL.glClear(GL.GL_DEPTH_BUFFER_BIT);
                        GL.UniformMatrix4fv(_uShadowMvp, 1, 0, _light1Mat);
                        DrawShadowChunks(lRight, lUp, lightDir, cx1, cy1, cz1, farRadius, majorOnly: true, ref uploadedThisFrame);
                        if (_dynOpaqueBlockVerts > 0) DrawShadowVbo(_dynVbo, 0, _dynOpaqueBlockVerts);
                    }
                }

                if (!BuildCameraMatrices(dp, vp, world.SceneOriginMeters, metersPerUnit,
                    out float[] invProj, out float[] camToRel, out float[] relToClip, out Point3d camRelPos, out int zeroToOne))
                {
                    return;
                }

                ComputeAtmosphereColors(sky, rawSun, out Vector3f sunCol, out Vector3f shadowTint, out Vector3f fogCol, out float shadowLum, out Vector3f warmAdd);

                // Restore Rhino target FBO & Viewport for main rendering
                GL.BindFramebuffer(GL.GL_DRAW_FRAMEBUFFER, (uint)rhinoDrawFbo);
                GL.BindFramebuffer(GL.GL_READ_FRAMEBUFFER, (uint)rhinoReadFbo);
                GL.glViewport(vx, vy, vw, vh);
                GL.glDisable(GL.GL_DEPTH_CLAMP);
                GL.glColorMask(1, 1, 1, 1);

                float fogStart = (float)(renderDist * 0.48);
                float fogEnd = (float)renderDist;

                if (ActiveTurboMode)
                {
                    _cachedRelToClip = relToClip;
                    _cachedCamRelPos = camRelPos;
                    _cachedLightDir = lightDir;
                    _cachedSunCol = sunCol;
                    _cachedFogCol = fogCol;
                    _cachedFogStart = fogStart;
                    _cachedFogEnd = fogEnd;

                    // 2A) TURBO DIRECT-VBO OPAQUE SCENE PASS
                    GL.glEnable(GL.GL_DEPTH_TEST);
                    GL.glDepthFunc(GL.GL_LEQUAL);
                    GL.glDepthMask(1);
                    GL.glDisable(GL.GL_CULL_FACE);
                    GL.glDisable(GL.GL_BLEND);

                    GL.UseProgram(_turboProg);
                    GL.BindVertexArray(_meshVao);

                    GL.ActiveTexture(GL.GL_TEXTURE0);
                    GL.glBindTexture(GL.GL_TEXTURE_2D, _shadowTex0);
                    GL.ActiveTexture(GL.GL_TEXTURE0 + 1);
                    GL.glBindTexture(GL.GL_TEXTURE_2D, _shadowTex1);

                    GL.Uniform1i(_uTurboShadow0, 0);
                    GL.Uniform1i(_uTurboShadow1, 1);
                    GL.Uniform1i(_uTurboShadowsOn, needShadows ? 1 : 0);
                    GL.Uniform1i(_uTurboIsGlass, 0);
                    GL.UniformMatrix4fv(_uTurboRelToClip, 1, 0, relToClip);
                    GL.UniformMatrix4fv(_uTurboLight0, 1, 0, _light0Mat);
                    GL.UniformMatrix4fv(_uTurboLight1, 1, 0, _light1Mat);
                    GL.Uniform3f(_uTurboCamRelPos, (float)camRelPos.X, (float)camRelPos.Y, (float)camRelPos.Z);
                    GL.Uniform3f(_uTurboSunDir, (float)lightDir.X, (float)lightDir.Y, (float)lightDir.Z);
                    GL.Uniform3f(_uTurboSunCol, sunCol.X, sunCol.Y, sunCol.Z);
                    GL.Uniform3f(_uTurboShadowTint, shadowTint.X, shadowTint.Y, shadowTint.Z);
                    GL.Uniform3f(_uTurboFogCol, fogCol.X, fogCol.Y, fogCol.Z);
                    GL.Uniform3f(_uTurboFogParams, fogStart, fogEnd, 0.92f);

                    DrawVisibleSceneChunks(camRelPos, relToClip, renderDist, ref uploadedThisFrame);

                    if (_dynOpaqueBlockVerts > 0)
                        DrawFullVbo(_dynVbo, 0, _dynOpaqueBlockVerts);
                }
                else if (needShadows)
                {
                    // 2B) ZERO-COLOR-BLIT HARDWARE SHADOW & FOG OVERLAY PASS (for Native SunLite SketchUp mode)
                    GL.glDisable(GL.GL_DEPTH_TEST);
                    GL.glDepthMask(0);
                    GL.glEnable(GL.GL_BLEND);
                    // Out.rgb = fragColor.rgb + Dst.rgb * fragColor.a  (simultaneous shadow multiply + warm light + fog!)
                    GL.glBlendFunc(GL.GL_ONE, GL.GL_SRC_ALPHA);

                    GL.UseProgram(_compProg);
                    GL.BindVertexArray(_quadVao);

                    GL.ActiveTexture(GL.GL_TEXTURE0);
                    GL.glBindTexture(GL.GL_TEXTURE_2D, _sceneDepthTex);
                    GL.ActiveTexture(GL.GL_TEXTURE0 + 1);
                    GL.glBindTexture(GL.GL_TEXTURE_2D, _shadowTex0);
                    GL.ActiveTexture(GL.GL_TEXTURE0 + 2);
                    GL.glBindTexture(GL.GL_TEXTURE_2D, _shadowTex1);

                    GL.Uniform1i(_uSceneDepth, 0);
                    GL.Uniform1i(_uShadowMap0, 1);
                    GL.Uniform1i(_uShadowMap1, 2);
                    GL.Uniform1i(_uZeroToOneDepth, zeroToOne);
                    GL.Uniform2f(_uViewportOrigin, vx, vy);
                    GL.Uniform2f(_uViewportSize, vw, vh);
                    GL.UniformMatrix4fv(_uInvProj, 1, 0, invProj);
                    GL.UniformMatrix4fv(_uCamToRel, 1, 0, camToRel);
                    GL.UniformMatrix4fv(_uLight0, 1, 0, _light0Mat);
                    GL.UniformMatrix4fv(_uLight1, 1, 0, _light1Mat);
                    GL.Uniform3f(_uCamRelPos, (float)camRelPos.X, (float)camRelPos.Y, (float)camRelPos.Z);
                    GL.Uniform3f(_uSunDir, (float)lightDir.X, (float)lightDir.Y, (float)lightDir.Z);
                    GL.Uniform1f(_uShadowLuminance, shadowLum);
                    GL.Uniform3f(_uWarmAdd, warmAdd.X, warmAdd.Y, warmAdd.Z);
                    GL.Uniform3f(_uFogColor, fogCol.X, fogCol.Y, fogCol.Z);
                    GL.Uniform3f(_uFogParams, fogStart, fogEnd, 0.78f);

                    GL.glDrawArrays(GL.GL_TRIANGLES, 0, 3);
                }

                EvictExcessChunksIfNeeded();
            }
            catch
            {
            }
            finally
            {
                for (int u = 2; u >= 0; u--)
                {
                    GL.ActiveTexture(GL.GL_TEXTURE0 + u);
                    GL.glBindTexture(GL.GL_TEXTURE_2D, (uint)prevTex2D[u]);
                    GL.BindSampler?.Invoke((uint)u, (uint)prevSampler[u]);
                }
                GL.ActiveTexture(prevActiveTex);
                GL.BindBuffer?.Invoke(GL.GL_ARRAY_BUFFER, (uint)prevArrayBuf);
                GL.BindVertexArray?.Invoke((uint)prevVao);
                GL.UseProgram?.Invoke((uint)prevProg);
                GL.BindFramebuffer?.Invoke(GL.GL_DRAW_FRAMEBUFFER, (uint)rhinoDrawFbo);
                GL.BindFramebuffer?.Invoke(GL.GL_READ_FRAMEBUFFER, (uint)rhinoReadFbo);
                GL.glViewport(prevVp[0], prevVp[1], prevVp[2], prevVp[3]);

                SetCap(GL.GL_DEPTH_TEST, prevDepthTest);
                SetCap(GL.GL_CULL_FACE, prevCullFace);
                SetCap(GL.GL_BLEND, prevBlend);
                SetCap(GL.GL_SCISSOR_TEST, prevScissor);
                SetCap(GL.GL_DEPTH_CLAMP, prevDepthClamp);
                GL.glDepthFunc(prevDepthFunc);
                GL.glDepthMask(prevDepthMask[0]);
                GL.glColorMask(prevColorMask[0], prevColorMask[1], prevColorMask[2], prevColorMask[3]);

                while (GL.glGetError() != 0) { }
            }
        }

        /// <summary>
        /// Draws translucent architectural glass & Minecraft glass blocks AFTER opaque geometry, Steve, and 3D clouds
        /// so you can see the sky, drifting clouds, and exterior buildings right through glass windows!
        /// </summary>
        public void RenderGlassPass(DisplayPipeline dp)
        {
            if (_glFailed || !_glInitialized || !ActiveTurboMode || dp == null || !dp.IsOpenGL || _cachedRelToClip == null)
                return;
            if (_visibleGlassChunks.Count == 0 && _dynGlassBlockVerts == 0)
                return;

            dp.Flush();
            while (GL.glGetError() != 0) { }

            GL.glGetIntegerv(GL.GL_CURRENT_PROGRAM, out int prevProg);
            GL.glGetIntegerv(GL.GL_VERTEX_ARRAY_BINDING, out int prevVao);
            GL.glGetIntegerv(GL.GL_ARRAY_BUFFER_BINDING, out int prevArrayBuf);
            byte prevDepthTest = GL.glIsEnabled(GL.GL_DEPTH_TEST);
            byte prevCullFace = GL.glIsEnabled(GL.GL_CULL_FACE);
            byte prevBlend = GL.glIsEnabled(GL.GL_BLEND);
            GL.glGetIntegerv(GL.GL_DEPTH_FUNC, out int prevDepthFunc);
            byte[] prevDepthMask = new byte[1];
            GL.glGetBooleanv(GL.GL_DEPTH_WRITEMASK, prevDepthMask);

            try
            {
                GL.UseProgram(_turboProg);
                GL.BindVertexArray(_meshVao);

                GL.glEnable(GL.GL_DEPTH_TEST);
                GL.glDepthFunc(GL.GL_LEQUAL);
                GL.glDepthMask(0); // Read depth, don't write depth so layered glass panes blend cleanly!
                GL.glDisable(GL.GL_CULL_FACE);
                GL.glEnable(GL.GL_BLEND);
                GL.glBlendFunc(GL.GL_SRC_ALPHA, GL.GL_ONE_MINUS_SRC_ALPHA);

                GL.Uniform1i(_uTurboIsGlass, 1);
                GL.UniformMatrix4fv(_uTurboRelToClip, 1, 0, _cachedRelToClip);
                GL.Uniform3f(_uTurboCamRelPos, (float)_cachedCamRelPos.X, (float)_cachedCamRelPos.Y, (float)_cachedCamRelPos.Z);
                GL.Uniform3f(_uTurboSunDir, (float)_cachedLightDir.X, (float)_cachedLightDir.Y, (float)_cachedLightDir.Z);
                GL.Uniform3f(_uTurboSunCol, _cachedSunCol.X, _cachedSunCol.Y, _cachedSunCol.Z);
                GL.Uniform3f(_uTurboFogCol, _cachedFogCol.X, _cachedFogCol.Y, _cachedFogCol.Z);
                GL.Uniform3f(_uTurboFogParams, _cachedFogStart, _cachedFogEnd, 0.92f);

                for (int i = 0; i < _visibleGlassChunks.Count; i++)
                {
                    var ch = _visibleGlassChunks[i];
                    if (ch.Vbo != 0 && ch.GlassVertCount > 0)
                    {
                        DrawFullVbo(ch.Vbo, ch.OpaqueVertCount, ch.GlassVertCount);
                    }
                }

                if (_dynGlassBlockVerts > 0 && _dynVbo != 0)
                {
                    DrawFullVbo(_dynVbo, _dynGlassBlockStart, _dynGlassBlockVerts);
                }
            }
            catch { }
            finally
            {
                GL.BindBuffer?.Invoke(GL.GL_ARRAY_BUFFER, (uint)prevArrayBuf);
                GL.BindVertexArray?.Invoke((uint)prevVao);
                GL.UseProgram?.Invoke((uint)prevProg);
                SetCap(GL.GL_DEPTH_TEST, prevDepthTest);
                SetCap(GL.GL_CULL_FACE, prevCullFace);
                SetCap(GL.GL_BLEND, prevBlend);
                GL.glDepthFunc(prevDepthFunc);
                GL.glDepthMask(prevDepthMask[0]);
                while (GL.glGetError() != 0) { }
            }
        }

        private static void SetCap(int cap, byte enabled)
        {
            if (enabled != 0) GL.glEnable(cap);
            else GL.glDisable(cap);
        }

        // ------------------------------------------------------------------ Chunk Streaming & Frustum/Beam Culling
        private bool EnsureChunkUploaded(WorldChunk ch, ref long uploadedThisFrame)
        {
            if (ch.Vbo != 0) return true;
            if (uploadedThisFrame >= _maxUploadBytesPerFrame && _frameCounter > 3)
                return false;

            GL.GenBuffers(1, out uint vbo);
            if (vbo == 0) return false;
            GL.BindBuffer(GL.GL_ARRAY_BUFFER, vbo);
            GL.BufferDataFloat(GL.GL_ARRAY_BUFFER, (IntPtr)ch.ByteSize, ch.GpuVerts, GL.GL_STATIC_DRAW);
            ch.Vbo = vbo;
            _gpuResident.Add(ch);
            _activeGpuBytes += ch.ByteSize;
            uploadedThisFrame += ch.ByteSize;
            return true;
        }

        private void DrawShadowChunks(Vector3d lRight, Vector3d lUp, Vector3d toSun, double cx, double cy, double cz, double radius, bool majorOnly, ref long uploadedThisFrame)
        {
            var chunks = _world.Chunks;
            double minX = cx - radius - 1.0, maxX = cx + radius + 1.0;
            double minY = cy - radius - 1.0, maxY = cy + radius + 1.0;
            double minZ = cz - LightZExtent, maxZ = cz + LightZExtent;

            for (int i = 0; i < chunks.Length; i++)
            {
                var ch = chunks[i];
                int vertCount = majorOnly ? ch.MajorVertCount : ch.OpaqueVertCount;
                if (vertCount == 0) continue;
                if (!BoxIntersectsLightBeam(ref ch.BoundsRel, lRight, lUp, toSun, minX, maxX, minY, maxY, minZ, maxZ))
                    continue;
                if (!EnsureChunkUploaded(ch, ref uploadedThisFrame)) continue;

                ch.LastUsedFrame = _frameCounter;
                DrawShadowVbo(ch.Vbo, 0, vertCount);
            }
        }

        private void DrawVisibleSceneChunks(Point3d camRelPos, float[] m, double renderDist, ref long uploadedThisFrame)
        {
            _visibleGlassChunks.Clear();

            // Extract 6 view-frustum planes from column-major relToClip matrix m
            Point4d[] planes = new Point4d[6];
            planes[0] = new Point4d(m[3] + m[0], m[7] + m[4], m[11] + m[8], m[15] + m[12]); // Left
            planes[1] = new Point4d(m[3] - m[0], m[7] - m[4], m[11] - m[8], m[15] - m[12]); // Right
            planes[2] = new Point4d(m[3] + m[1], m[7] + m[5], m[11] + m[9], m[15] + m[13]); // Bottom
            planes[3] = new Point4d(m[3] - m[1], m[7] - m[5], m[11] - m[9], m[15] - m[13]); // Top
            planes[4] = new Point4d(m[3] + m[2], m[7] + m[6], m[11] + m[10], m[15] + m[14]); // Near
            planes[5] = new Point4d(m[3] - m[2], m[7] - m[6], m[11] - m[10], m[15] - m[14]); // Far

            double maxDistSq = renderDist * renderDist;
            const double detailDistSq = 85.0 * 85.0;
            var chunks = _world.Chunks;

            for (int i = 0; i < chunks.Length; i++)
            {
                var ch = chunks[i];
                if (ch.TotalVertCount == 0) continue;

                double distSq = PointToBoxDistSq(camRelPos, ref ch.BoundsRel);
                if (distSq > maxDistSq) continue;

                if (!BoxInFrustum(ref ch.BoundsRel, planes)) continue;

                if (!EnsureChunkUploaded(ch, ref uploadedThisFrame)) continue;
                ch.LastUsedFrame = _frameCounter;

                int opaqueCount = distSq <= detailDistSq ? ch.OpaqueVertCount : ch.MajorVertCount;
                if (opaqueCount > 0)
                {
                    DrawFullVbo(ch.Vbo, 0, opaqueCount);
                }

                if (ch.GlassVertCount > 0)
                {
                    _visibleGlassChunks.Add(ch);
                }
            }
        }

        private static double PointToBoxDistSq(Point3d p, ref BoundingBox b)
        {
            double dx = p.X < b.Min.X ? (b.Min.X - p.X) : (p.X > b.Max.X ? (p.X - b.Max.X) : 0.0);
            double dy = p.Y < b.Min.Y ? (b.Min.Y - p.Y) : (p.Y > b.Max.Y ? (p.Y - b.Max.Y) : 0.0);
            double dz = p.Z < b.Min.Z ? (b.Min.Z - p.Z) : (p.Z > b.Max.Z ? (p.Z - b.Max.Z) : 0.0);
            return dx * dx + dy * dy + dz * dz;
        }

        private static bool BoxInFrustum(ref BoundingBox b, Point4d[] planes)
        {
            for (int p = 0; p < 5; p++) // skip far plane so tall horizon silhouettes fog smoothly
            {
                Point4d pl = planes[p];
                double px = pl.X >= 0 ? b.Max.X : b.Min.X;
                double py = pl.Y >= 0 ? b.Max.Y : b.Min.Y;
                double pz = pl.Z >= 0 ? b.Max.Z : b.Min.Z;
                if (pl.X * px + pl.Y * py + pl.Z * pz + pl.W < 0.0)
                    return false;
            }
            return true;
        }

        private void DrawShadowVbo(uint vbo, int firstVert, int vertCount)
        {
            GL.BindBuffer(GL.GL_ARRAY_BUFFER, vbo);
            GL.EnableVertexAttribArray(0);
            GL.VertexAttribPointer(0, 3, GL.GL_FLOAT, 0, VertexStrideBytes, IntPtr.Zero);
            GL.glDrawArrays(GL.GL_TRIANGLES, firstVert, vertCount);
            LastDrawCalls++;
        }

        private void DrawFullVbo(uint vbo, int firstVert, int vertCount)
        {
            GL.BindBuffer(GL.GL_ARRAY_BUFFER, vbo);
            GL.EnableVertexAttribArray(0);
            GL.EnableVertexAttribArray(1);
            GL.EnableVertexAttribArray(2);
            GL.VertexAttribPointer(0, 3, GL.GL_FLOAT, 0, VertexStrideBytes, IntPtr.Zero);
            GL.VertexAttribPointer(1, 3, GL.GL_FLOAT, 0, VertexStrideBytes, (IntPtr)12);
            GL.VertexAttribPointer(2, 4, GL.GL_FLOAT, 0, VertexStrideBytes, (IntPtr)24);
            GL.glDrawArrays(GL.GL_TRIANGLES, firstVert, vertCount);
            LastDrawCalls++;
        }

        private void EvictExcessChunksIfNeeded()
        {
            if (_activeGpuBytes <= _maxActiveGpuBytes || _gpuResident.Count <= 16) return;
            _gpuResident.Sort((a, b) => a.LastUsedFrame.CompareTo(b.LastUsedFrame));
            int idx = 0;
            while (_activeGpuBytes > _maxActiveGpuBytes * 8 / 10 && idx < _gpuResident.Count)
            {
                var ch = _gpuResident[idx];
                if (ch.LastUsedFrame == _frameCounter) { idx++; continue; }
                if (ch.Vbo != 0)
                {
                    uint v = ch.Vbo;
                    GL.DeleteBuffers(1, ref v);
                    ch.Vbo = 0;
                    _activeGpuBytes -= ch.ByteSize;
                }
                _gpuResident.RemoveAt(idx);
                _lastFarSun = Vector3d.Unset;
            }
        }

        private static bool BoxIntersectsLightBeam(
            ref BoundingBox bb, Vector3d r, Vector3d u, Vector3d s,
            double minX, double maxX, double minY, double maxY, double minZ, double maxZ)
        {
            var c = bb.Center;
            var e = (bb.Max - bb.Min) * 0.5;

            double px = c.X * r.X + c.Y * r.Y + c.Z * r.Z;
            double rx = e.X * Math.Abs(r.X) + e.Y * Math.Abs(r.Y) + e.Z * Math.Abs(r.Z);
            if (px + rx < minX || px - rx > maxX) return false;

            double py = c.X * u.X + c.Y * u.Y + c.Z * u.Z;
            double ry = e.X * Math.Abs(u.X) + e.Y * Math.Abs(u.Y) + e.Z * Math.Abs(u.Z);
            if (py + ry < minY || py - ry > maxY) return false;

            double pz = c.X * s.X + c.Y * s.Y + c.Z * s.Z;
            double rz = e.X * Math.Abs(s.X) + e.Y * Math.Abs(s.Y) + e.Z * Math.Abs(s.Z);
            if (pz + rz < minZ || pz - rz > maxZ) return false;

            return true;
        }

        private void BuildDynamicVerts(CollisionWorld world, Player pl)
        {
            int neededVerts = (world.BlockList.Count * 12 + 6 * 12) * 3;
            if (_dynVerts.Length < neededVerts * CollisionWorld.FloatsPerGpuVert)
                _dynVerts = new float[Math.Max(_dynVerts.Length * 2, neededVerts * CollisionWorld.FloatsPerGpuVert + 1024)];

            int f = 0;
            Point3d origin = world.SceneOriginMeters;
            double ox = origin.X, oy = origin.Y, oz = origin.Z;

            // 1A. Opaque placed Minecraft blocks
            for (int i = 0; i < world.BlockList.Count; i++)
            {
                var pb = world.BlockList[i];
                var bt = Blocks.All[pb.Type];
                if (bt.Transparency > 0.05) continue;
                var b = pb.Box;
                AppendColoredBox(_dynVerts, ref f, Transform.Identity,
                    b.Min.X - ox, b.Min.Y - oy, b.Min.Z - oz,
                    b.Max.X - ox, b.Max.Y - oy, b.Max.Z - oz,
                    bt.Top, bt.Side, 1.0f);
            }
            _dynOpaqueBlockVerts = f / CollisionWorld.FloatsPerGpuVert;

            // 1B. Translucent placed Minecraft Glass blocks
            _dynGlassBlockStart = _dynOpaqueBlockVerts;
            for (int i = 0; i < world.BlockList.Count; i++)
            {
                var pb = world.BlockList[i];
                var bt = Blocks.All[pb.Type];
                if (bt.Transparency <= 0.05) continue;
                var b = pb.Box;
                AppendColoredBox(_dynVerts, ref f, Transform.Identity,
                    b.Min.X - ox, b.Min.Y - oy, b.Min.Z - oz,
                    b.Max.X - ox, b.Max.Y - oy, b.Max.Z - oz,
                    bt.Top, bt.Side, (float)(1.0 - bt.Transparency));
            }
            _dynGlassBlockVerts = (f / CollisionWorld.FloatsPerGpuVert) - _dynGlassBlockStart;

            // 2. Steve's articulated character shadow boxes
            _dynSteveStart = f / CollisionWorld.FloatsPerGpuVert;
            const double px = Player.Height / 32.0;
            double swing = Math.Sin(pl.DistanceWalked * 1.9) * 0.9 * Math.Min(1.0, pl.WalkAmount);
            double sneakDrop = pl.Sneaking ? 0.12 : 0.0;
            var baseXf = Transform.Translation(pl.Pos.X - ox, pl.Pos.Y - oy, pl.Pos.Z - oz - sneakDrop)
                       * Transform.Rotation(pl.BodyYaw, Vector3d.ZAxis, Point3d.Origin);
            Color steveCol = Color.FromArgb(140, 140, 140);

            var rLeg = baseXf * Transform.Rotation(swing, Vector3d.YAxis, new Point3d(0, -2 * px, 12 * px));
            var lLeg = baseXf * Transform.Rotation(-swing, Vector3d.YAxis, new Point3d(0, 2 * px, 12 * px));
            AppendColoredBox(_dynVerts, ref f, rLeg, -2 * px, -4 * px, 0, 2 * px, 0, 12 * px, steveCol, steveCol, 1.0f);
            AppendColoredBox(_dynVerts, ref f, lLeg, -2 * px, 0, 0, 2 * px, 4 * px, 12 * px, steveCol, steveCol, 1.0f);

            var torso = baseXf * Transform.Rotation(pl.Sneaking ? 0.45 : 0.0, Vector3d.YAxis, new Point3d(0, 0, 12 * px));
            AppendColoredBox(_dynVerts, ref f, torso, -2 * px, -4 * px, 12 * px, 2 * px, 4 * px, 24 * px, steveCol, steveCol, 1.0f);

            var rArm = torso * Transform.Rotation(-swing * 0.9, Vector3d.YAxis, new Point3d(0, -6 * px, 22 * px));
            var lArm = torso * Transform.Rotation(swing * 0.9, Vector3d.YAxis, new Point3d(0, 6 * px, 22 * px));
            AppendColoredBox(_dynVerts, ref f, rArm, -2 * px, -8 * px, 12 * px, 2 * px, -4 * px, 24 * px, steveCol, steveCol, 1.0f);
            AppendColoredBox(_dynVerts, ref f, lArm, -2 * px, 4 * px, 12 * px, 2 * px, 8 * px, 24 * px, steveCol, steveCol, 1.0f);

            var head = torso * Transform.Rotation(Player.WrapAngle(pl.Yaw - pl.BodyYaw), Vector3d.ZAxis, new Point3d(0, 0, 24 * px));
            AppendColoredBox(_dynVerts, ref f, head, -4 * px, -4 * px, 24 * px, 4 * px, 4 * px, 32 * px, steveCol, steveCol, 1.0f);

            _dynTotalVertCount = f / CollisionWorld.FloatsPerGpuVert;
            _dynSteveVerts = _dynTotalVertCount - _dynSteveStart;
        }

        private static readonly int[,] BoxQuadIndices =
        {
            { 0, 3, 2, 1 }, // bottom (-Z)
            { 4, 5, 6, 7 }, // top (+Z)
            { 0, 1, 5, 4 }, // -Y
            { 1, 2, 6, 5 }, // +X
            { 2, 3, 7, 6 }, // +Y
            { 3, 0, 4, 7 }  // -X
        };

        private static void AppendColoredBox(float[] dst, ref int f, Transform xf, double x0, double y0, double z0, double x1, double y1, double z1, Color topCol, Color sideCol, float alpha)
        {
            Point3d[] c =
            {
                new Point3d(x0, y0, z0), new Point3d(x1, y0, z0), new Point3d(x1, y1, z0), new Point3d(x0, y1, z0),
                new Point3d(x0, y0, z1), new Point3d(x1, y0, z1), new Point3d(x1, y1, z1), new Point3d(x0, y1, z1)
            };
            bool id = xf.IsIdentity;
            if (!id)
            {
                for (int i = 0; i < 8; i++) c[i].Transform(xf);
            }

            for (int q = 0; q < 6; q++)
            {
                Point3d p0 = c[BoxQuadIndices[q, 0]], p1 = c[BoxQuadIndices[q, 1]], p2 = c[BoxQuadIndices[q, 2]], p3 = c[BoxQuadIndices[q, 3]];
                Vector3d n = Vector3d.CrossProduct(p1 - p0, p2 - p0);
                if (!n.Unitize()) n = Vector3d.ZAxis;
                Color col = q == 1 ? topCol : sideCol;
                float r = col.R / 255f, g = col.G / 255f, b = col.B / 255f;
                float nx = (float)n.X, ny = (float)n.Y, nz = (float)n.Z;

                PutVert(dst, ref f, p0, nx, ny, nz, r, g, b, alpha);
                PutVert(dst, ref f, p1, nx, ny, nz, r, g, b, alpha);
                PutVert(dst, ref f, p2, nx, ny, nz, r, g, b, alpha);

                PutVert(dst, ref f, p0, nx, ny, nz, r, g, b, alpha);
                PutVert(dst, ref f, p2, nx, ny, nz, r, g, b, alpha);
                PutVert(dst, ref f, p3, nx, ny, nz, r, g, b, alpha);
            }
        }

        private static void PutVert(float[] dst, ref int f, Point3d p, float nx, float ny, float nz, float r, float g, float b, float a)
        {
            dst[f++] = (float)p.X; dst[f++] = (float)p.Y; dst[f++] = (float)p.Z;
            dst[f++] = nx; dst[f++] = ny; dst[f++] = nz;
            dst[f++] = r; dst[f++] = g; dst[f++] = b; dst[f++] = a;
        }

        // ------------------------------------------------------------------ Matrices & Atmosphere
        private void BuildLightMatrix(
            Point3d anchorRel, Vector3d toSun, double radius, float[] outColMajor,
            out Vector3d right, out Vector3d up, out double cx, out double cy, out double cz)
        {
            Vector3d upRef = Math.Abs(toSun.Z) > 0.94 ? Vector3d.YAxis : Vector3d.ZAxis;
            right = Vector3d.CrossProduct(upRef, toSun);
            right.Unitize();
            up = Vector3d.CrossProduct(toSun, right);
            up.Unitize();

            double texel = (2.0 * radius) / ShadowMapSize;
            cx = Math.Floor((anchorRel.X * right.X + anchorRel.Y * right.Y + anchorRel.Z * right.Z) / texel) * texel;
            cy = Math.Floor((anchorRel.X * up.X + anchorRel.Y * up.Y + anchorRel.Z * up.Z) / texel) * texel;
            cz = anchorRel.X * toSun.X + anchorRel.Y * toSun.Y + anchorRel.Z * toSun.Z;

            double invR = 1.0 / radius;
            double invZ = 1.0 / LightZExtent;

            outColMajor[0] = (float)(right.X * invR);
            outColMajor[1] = (float)(up.X * invR);
            outColMajor[2] = (float)(-toSun.X * invZ);
            outColMajor[3] = 0f;

            outColMajor[4] = (float)(right.Y * invR);
            outColMajor[5] = (float)(up.Y * invR);
            outColMajor[6] = (float)(-toSun.Y * invZ);
            outColMajor[7] = 0f;

            outColMajor[8] = (float)(right.Z * invR);
            outColMajor[9] = (float)(up.Z * invR);
            outColMajor[10] = (float)(-toSun.Z * invZ);
            outColMajor[11] = 0f;

            outColMajor[12] = (float)(-cx * invR);
            outColMajor[13] = (float)(-cy * invR);
            outColMajor[14] = (float)(cz * invZ);
            outColMajor[15] = 1f;
        }

        private static bool BuildCameraMatrices(
            DisplayPipeline dp, RhinoViewport vp, Point3d sceneOriginMeters, double metersPerUnit,
            out float[] invProj, out float[] camToRel, out float[] relToClip, out Point3d camRelPos, out int zeroToOneDepth)
        {
            invProj = null; camToRel = null; relToClip = null;
            camRelPos = Point3d.Origin; zeroToOneDepth = 0;

            float[] c2clip = dp.GetOpenGLCameraToClip();
            float[] w2cam = dp.GetOpenGLWorldToCamera(false);
            if (c2clip == null || c2clip.Length != 16 || w2cam == null || w2cam.Length != 16)
                return false;

            if (!InvertColMajor4x4(c2clip, out invProj))
                return false;

            GL.glGetIntegerv(GL.GL_CLIP_DEPTH_MODE, out int clipMode);
            zeroToOneDepth = (GL.glGetError() == 0 && clipMode == GL.GL_ZERO_TO_ONE) ? 1 : 0;

            Point3d camDoc = vp.CameraLocation;
            camRelPos = new Point3d(
                camDoc.X * metersPerUnit - sceneOriginMeters.X,
                camDoc.Y * metersPerUnit - sceneOriginMeters.Y,
                camDoc.Z * metersPerUnit - sceneOriginMeters.Z);

            double s = metersPerUnit;
            camToRel = new float[16];
            camToRel[0] = (float)(w2cam[0] * s); camToRel[1] = (float)(w2cam[4] * s); camToRel[2] = (float)(w2cam[8] * s); camToRel[3] = 0f;
            camToRel[4] = (float)(w2cam[1] * s); camToRel[5] = (float)(w2cam[5] * s); camToRel[6] = (float)(w2cam[9] * s); camToRel[7] = 0f;
            camToRel[8] = (float)(w2cam[2] * s); camToRel[9] = (float)(w2cam[6] * s); camToRel[10] = (float)(w2cam[10] * s); camToRel[11] = 0f;
            camToRel[12] = (float)camRelPos.X;   camToRel[13] = (float)camRelPos.Y;   camToRel[14] = (float)camRelPos.Z;   camToRel[15] = 1f;

            // Build RelMeters -> CameraDoc in double precision, then multiply by c2clip!
            // P_doc - CamDoc = (P_rel - camRelPos) * unitsPerMeter
            double u = 1.0 / metersPerUnit;
            double[] rel2cam = new double[16];
            rel2cam[0] = w2cam[0] * u; rel2cam[1] = w2cam[1] * u; rel2cam[2] = w2cam[2] * u; rel2cam[3] = 0;
            rel2cam[4] = w2cam[4] * u; rel2cam[5] = w2cam[5] * u; rel2cam[6] = w2cam[6] * u; rel2cam[7] = 0;
            rel2cam[8] = w2cam[8] * u; rel2cam[9] = w2cam[9] * u; rel2cam[10] = w2cam[10] * u; rel2cam[11] = 0;
            rel2cam[12] = -(rel2cam[0] * camRelPos.X + rel2cam[4] * camRelPos.Y + rel2cam[8] * camRelPos.Z);
            rel2cam[13] = -(rel2cam[1] * camRelPos.X + rel2cam[5] * camRelPos.Y + rel2cam[9] * camRelPos.Z);
            rel2cam[14] = -(rel2cam[2] * camRelPos.X + rel2cam[6] * camRelPos.Y + rel2cam[10] * camRelPos.Z);
            rel2cam[15] = 1.0;

            relToClip = new float[16];
            for (int col = 0; col < 4; col++)
            {
                for (int row = 0; row < 4; row++)
                {
                    double sum = 0;
                    for (int k = 0; k < 4; k++)
                        sum += (double)c2clip[k * 4 + row] * rel2cam[col * 4 + k];
                    relToClip[col * 4 + row] = (float)sum;
                }
            }
            return true;
        }

        private static void ComputeAtmosphereColors(
            SkyAndLight sky, Vector3d rawSun,
            out Vector3f sunCol, out Vector3f shadowTint, out Vector3f fogCol,
            out float shadowLum, out Vector3f warmAdd)
        {
            double day = sky.DayFactor;
            double sunset = Math.Exp(-Math.Pow(rawSun.Z / 0.22, 2.0));

            sunCol = Lerp(new Vector3f(0.42f, 0.48f, 0.68f), new Vector3f(1.06f, 1.04f, 0.99f), (float)day);
            sunCol = Lerp(sunCol, new Vector3f(1.16f, 0.86f, 0.64f), (float)(sunset * 0.72));

            shadowTint = Lerp(new Vector3f(0.24f, 0.28f, 0.44f), new Vector3f(0.60f, 0.66f, 0.78f), (float)day);
            shadowTint = Lerp(shadowTint, new Vector3f(0.50f, 0.48f, 0.66f), (float)(sunset * 0.65));

            fogCol = Lerp(new Vector3f(24 / 255f, 32 / 255f, 58 / 255f), new Vector3f(192 / 255f, 220 / 255f, 255 / 255f), (float)day);
            fogCol = Lerp(fogCol, new Vector3f(245 / 255f, 152 / 255f, 96 / 255f), (float)(sunset * 0.55));

            shadowLum = 0.28f + 0.36f * (float)day; // 0.28 at night, 0.64 in day
            warmAdd = new Vector3f((float)(sunset * 0.08), (float)(sunset * 0.03), 0.0f);
        }

        private static Vector3f Lerp(Vector3f a, Vector3f b, float t)
        {
            if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
            return new Vector3f(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
        }

        // ------------------------------------------------------------------ OpenGL Init & Shaders
        private bool InitGlObjects()
        {
            try
            {
                IntPtr pRen = GL.glGetString(GL.GL_RENDERER);
                if (pRen != IntPtr.Zero) GpuName = Marshal.PtrToStringAnsi(pRen) ?? "OpenGL";
            }
            catch { }

            IsIntegratedGpu = GpuName.IndexOf("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              GpuName.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0;

            if (IsIntegratedGpu)
            {
                ShadowMapSize = 1280;
                _maxActiveGpuBytes = 384L * 1024 * 1024;
                _maxUploadBytesPerFrame = 32L * 1024 * 1024;
                if (!_printedGpuHint)
                {
                    _printedGpuHint = true;
                    try
                    {
                        RhinoApp.WriteLine($"[RhinoCraft 性能提示] 检测到当前 Rhino 运行在核显 ({GpuName}) 上，已自动启用核显自适应优化。若本机配有独显(如 RTX 4070)，可在 Windows 设置 -> 系统 -> 屏幕 -> 图形显示 中将 Rhino.exe 设为“高性能”，帧率可再翻数倍！");
                    }
                    catch { }
                }
            }
            else
            {
                ShadowMapSize = 2048;
                _maxActiveGpuBytes = 896L * 1024 * 1024;
                _maxUploadBytesPerFrame = 96L * 1024 * 1024;
            }

            _shadowProg = CompileProgram(ShadowVertSrc, ShadowFragSrc);
            _turboProg = CompileProgram(TurboVertSrc, TurboFragSrc);
            _compProg = CompileProgram(CompVertSrc, CompFragSrc);
            if (_shadowProg == 0 || _turboProg == 0 || _compProg == 0) return false;

            _uShadowMvp = GL.GetUniformLocation(_shadowProg, "uMvp");

            _uTurboRelToClip = GL.GetUniformLocation(_turboProg, "uRelToClip");
            _uTurboLight0 = GL.GetUniformLocation(_turboProg, "uLight0");
            _uTurboLight1 = GL.GetUniformLocation(_turboProg, "uLight1");
            _uTurboShadow0 = GL.GetUniformLocation(_turboProg, "uShadowMap0");
            _uTurboShadow1 = GL.GetUniformLocation(_turboProg, "uShadowMap1");
            _uTurboShadowsOn = GL.GetUniformLocation(_turboProg, "uShadowsOn");
            _uTurboIsGlass = GL.GetUniformLocation(_turboProg, "uIsGlassPass");
            _uTurboCamRelPos = GL.GetUniformLocation(_turboProg, "uCamRelPos");
            _uTurboSunDir = GL.GetUniformLocation(_turboProg, "uSunDir");
            _uTurboSunCol = GL.GetUniformLocation(_turboProg, "uSunColor");
            _uTurboShadowTint = GL.GetUniformLocation(_turboProg, "uShadowTint");
            _uTurboFogCol = GL.GetUniformLocation(_turboProg, "uFogColor");
            _uTurboFogParams = GL.GetUniformLocation(_turboProg, "uFogParams");

            _uSceneDepth = GL.GetUniformLocation(_compProg, "uSceneDepth");
            _uShadowMap0 = GL.GetUniformLocation(_compProg, "uShadowMap0");
            _uShadowMap1 = GL.GetUniformLocation(_compProg, "uShadowMap1");
            _uZeroToOneDepth = GL.GetUniformLocation(_compProg, "uZeroToOneDepth");
            _uViewportOrigin = GL.GetUniformLocation(_compProg, "uViewportOrigin");
            _uViewportSize = GL.GetUniformLocation(_compProg, "uViewportSize");
            _uInvProj = GL.GetUniformLocation(_compProg, "uInvProj");
            _uCamToRel = GL.GetUniformLocation(_compProg, "uCamToRel");
            _uLight0 = GL.GetUniformLocation(_compProg, "uLight0");
            _uLight1 = GL.GetUniformLocation(_compProg, "uLight1");
            _uCamRelPos = GL.GetUniformLocation(_compProg, "uCamRelPos");
            _uSunDir = GL.GetUniformLocation(_compProg, "uSunDir");
            _uShadowLuminance = GL.GetUniformLocation(_compProg, "uShadowLuminance");
            _uWarmAdd = GL.GetUniformLocation(_compProg, "uWarmAdd");
            _uFogColor = GL.GetUniformLocation(_compProg, "uFogColor");
            _uFogParams = GL.GetUniformLocation(_compProg, "uFogParams");

            GL.GenVertexArrays(1, out _meshVao);
            GL.GenBuffers(1, out _dynVbo);

            GL.GenVertexArrays(1, out _quadVao);
            GL.GenBuffers(1, out _quadVbo);
            GL.BindVertexArray(_quadVao);
            GL.BindBuffer(GL.GL_ARRAY_BUFFER, _quadVbo);
            float[] quadTris = { -1f, -1f, 0f, 3f, -1f, 0f, -1f, 3f, 0f };
            GL.BufferDataFloat(GL.GL_ARRAY_BUFFER, (IntPtr)(quadTris.Length * sizeof(float)), quadTris, GL.GL_STATIC_DRAW);
            GL.EnableVertexAttribArray(0);
            GL.VertexAttribPointer(0, 3, GL.GL_FLOAT, 0, 12, IntPtr.Zero);
            GL.BindVertexArray(0);

            if (!CreateShadowFbo(ShadowMapSize, out _shadowFbo0, out _shadowTex0)) return false;
            if (!CreateShadowFbo(ShadowMapSize, out _shadowFbo1, out _shadowTex1)) return false;

            _glInitialized = true;
            return true;
        }

        private static bool CreateShadowFbo(int size, out uint fbo, out uint tex)
        {
            GL.glGenTextures(1, out tex);
            GL.glBindTexture(GL.GL_TEXTURE_2D, tex);
            GL.glTexImage2D(GL.GL_TEXTURE_2D, 0, GL.GL_DEPTH_COMPONENT24, size, size, 0, GL.GL_DEPTH_COMPONENT, GL.GL_UNSIGNED_INT, IntPtr.Zero);
            // Hardware bilinear shadow comparison (sampler2DShadow -> 2x2 PCF per single tap!)
            GL.glTexParameteri(GL.GL_TEXTURE_2D, GL.GL_TEXTURE_MIN_FILTER, GL.GL_LINEAR);
            GL.glTexParameteri(GL.GL_TEXTURE_2D, GL.GL_TEXTURE_MAG_FILTER, GL.GL_LINEAR);
            GL.glTexParameteri(GL.GL_TEXTURE_2D, GL.GL_TEXTURE_WRAP_S, GL.GL_CLAMP_TO_BORDER);
            GL.glTexParameteri(GL.GL_TEXTURE_2D, GL.GL_TEXTURE_WRAP_T, GL.GL_CLAMP_TO_BORDER);
            GL.glTexParameterfv(GL.GL_TEXTURE_2D, GL.GL_TEXTURE_BORDER_COLOR, new[] { 1f, 1f, 1f, 1f });
            GL.glTexParameteri(GL.GL_TEXTURE_2D, GL.GL_TEXTURE_COMPARE_MODE, GL.GL_COMPARE_REF_TO_TEXTURE);
            GL.glTexParameteri(GL.GL_TEXTURE_2D, GL.GL_TEXTURE_COMPARE_FUNC, GL.GL_LEQUAL);

            GL.GenFramebuffers(1, out fbo);
            GL.BindFramebuffer(GL.GL_FRAMEBUFFER, fbo);
            GL.FramebufferTexture2D(GL.GL_FRAMEBUFFER, GL.GL_DEPTH_ATTACHMENT, GL.GL_TEXTURE_2D, tex, 0);
            GL.glDrawBuffer(GL.GL_ZERO);
            GL.glReadBuffer(GL.GL_ZERO);
            return GL.CheckFramebufferStatus(GL.GL_FRAMEBUFFER) == GL.GL_FRAMEBUFFER_COMPLETE;
        }

        private void EnsureScreenDepthBuffer(int vw, int vh)
        {
            if (_sceneDepthFbo != 0 && _sceneW == vw && _sceneH == vh) return;
            _sceneW = vw; _sceneH = vh;
            CreateOrResizeDepthResolveFbo(vw, vh, _depthFormatMode);
        }

        private void CreateOrResizeDepthResolveFbo(int vw, int vh, int mode)
        {
            if (_sceneDepthFbo != 0) GL.DeleteFramebuffers(1, ref _sceneDepthFbo);
            if (_sceneDepthTex != 0) GL.glDeleteTextures(1, ref _sceneDepthTex);

            GL.GenFramebuffers(1, out _sceneDepthFbo);
            GL.glGenTextures(1, out _sceneDepthTex);
            GL.glBindTexture(GL.GL_TEXTURE_2D, _sceneDepthTex);

            if (mode == 0)
                GL.glTexImage2D(GL.GL_TEXTURE_2D, 0, GL.GL_DEPTH24_STENCIL8, vw, vh, 0, GL.GL_DEPTH_STENCIL, GL.GL_UNSIGNED_INT_24_8, IntPtr.Zero);
            else if (mode == 1)
                GL.glTexImage2D(GL.GL_TEXTURE_2D, 0, GL.GL_DEPTH_COMPONENT32F, vw, vh, 0, GL.GL_DEPTH_COMPONENT, GL.GL_FLOAT, IntPtr.Zero);
            else
                GL.glTexImage2D(GL.GL_TEXTURE_2D, 0, GL.GL_DEPTH_COMPONENT24, vw, vh, 0, GL.GL_DEPTH_COMPONENT, GL.GL_UNSIGNED_INT, IntPtr.Zero);

            GL.glTexParameteri(GL.GL_TEXTURE_2D, GL.GL_TEXTURE_MIN_FILTER, GL.GL_NEAREST);
            GL.glTexParameteri(GL.GL_TEXTURE_2D, GL.GL_TEXTURE_MAG_FILTER, GL.GL_NEAREST);
            GL.glTexParameteri(GL.GL_TEXTURE_2D, GL.GL_TEXTURE_WRAP_S, GL.GL_CLAMP_TO_EDGE);
            GL.glTexParameteri(GL.GL_TEXTURE_2D, GL.GL_TEXTURE_WRAP_T, GL.GL_CLAMP_TO_EDGE);
            GL.glTexParameteri(GL.GL_TEXTURE_2D, GL.GL_TEXTURE_COMPARE_MODE, 0);

            GL.BindFramebuffer(GL.GL_FRAMEBUFFER, _sceneDepthFbo);
            int attachment = mode == 0 ? GL.GL_DEPTH_STENCIL_ATTACHMENT : GL.GL_DEPTH_ATTACHMENT;
            GL.FramebufferTexture2D(GL.GL_FRAMEBUFFER, attachment, GL.GL_TEXTURE_2D, _sceneDepthTex, 0);
            GL.glDrawBuffer(GL.GL_ZERO);
            GL.glReadBuffer(GL.GL_ZERO);
        }

        private bool BlitSceneDepth(uint rhinoFbo, int vx, int vy, int vw, int vh)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                while (GL.glGetError() != 0) { }
                GL.BindFramebuffer(GL.GL_READ_FRAMEBUFFER, rhinoFbo);
                GL.BindFramebuffer(GL.GL_DRAW_FRAMEBUFFER, _sceneDepthFbo);
                GL.BlitFramebuffer(vx, vy, vx + vw, vy + vh, 0, 0, vw, vh, GL.GL_DEPTH_BUFFER_BIT, GL.GL_NEAREST);
                if (GL.glGetError() == 0) return true;

                _depthFormatMode = (_depthFormatMode + 1) % 3;
                CreateOrResizeDepthResolveFbo(vw, vh, _depthFormatMode);
            }
            return false;
        }

        private static uint CompileProgram(string vertSrc, string fragSrc)
        {
            uint vs = CompileShader(GL.GL_VERTEX_SHADER, vertSrc);
            uint fs = CompileShader(GL.GL_FRAGMENT_SHADER, fragSrc);
            if (vs == 0 || fs == 0) return 0;

            uint prog = GL.CreateProgram();
            GL.AttachShader(prog, vs);
            GL.AttachShader(prog, fs);
            GL.LinkProgram(prog);
            GL.GetProgramiv(prog, GL.GL_LINK_STATUS, out int ok);
            GL.DeleteShader(vs);
            GL.DeleteShader(fs);
            if (ok == 0)
            {
                GL.DeleteProgram(prog);
                return 0;
            }
            return prog;
        }

        private static uint CompileShader(int type, string src)
        {
            uint sh = GL.CreateShader(type);
            GL.ShaderSource(sh, 1, new[] { src }, new[] { src.Length });
            GL.CompileShader(sh);
            GL.GetShaderiv(sh, GL.GL_COMPILE_STATUS, out int ok);
            if (ok == 0)
            {
                var sb = new StringBuilder(1024);
                GL.GetShaderInfoLog(sh, 1024, out _, sb);
                try { RhinoApp.WriteLine("[RhinoCraft GL Shader Error] " + sb); } catch { Console.WriteLine(sb); }
                GL.DeleteShader(sh);
                return 0;
            }
            return sh;
        }

        private static bool InvertColMajor4x4(float[] m, out float[] invOut)
        {
            invOut = new float[16];
            double[] a = new double[16];
            for (int i = 0; i < 16; i++) a[i] = m[i];

            double[] inv = new double[16];
            inv[0] = a[5] * a[10] * a[15] - a[5] * a[11] * a[14] - a[9] * a[6] * a[15] + a[9] * a[7] * a[14] + a[13] * a[6] * a[11] - a[13] * a[7] * a[10];
            inv[4] = -a[4] * a[10] * a[15] + a[4] * a[11] * a[14] + a[8] * a[6] * a[15] - a[8] * a[7] * a[14] - a[12] * a[6] * a[11] + a[12] * a[7] * a[10];
            inv[8] = a[4] * a[9] * a[15] - a[4] * a[11] * a[13] - a[8] * a[5] * a[15] + a[8] * a[7] * a[13] + a[12] * a[5] * a[11] - a[12] * a[7] * a[9];
            inv[12] = -a[4] * a[9] * a[14] + a[4] * a[10] * a[13] + a[8] * a[5] * a[14] - a[8] * a[6] * a[13] - a[12] * a[5] * a[10] + a[12] * a[6] * a[9];
            inv[1] = -a[1] * a[10] * a[15] + a[1] * a[11] * a[14] + a[9] * a[2] * a[15] - a[9] * a[3] * a[14] - a[13] * a[2] * a[11] + a[13] * a[3] * a[10];
            inv[5] = a[0] * a[10] * a[15] - a[0] * a[11] * a[14] - a[8] * a[2] * a[15] + a[8] * a[3] * a[14] + a[12] * a[2] * a[11] - a[12] * a[3] * a[10];
            inv[9] = -a[0] * a[9] * a[15] + a[0] * a[11] * a[13] + a[8] * a[1] * a[15] - a[8] * a[3] * a[13] - a[12] * a[1] * a[11] + a[12] * a[3] * a[9];
            inv[13] = a[0] * a[9] * a[14] - a[0] * a[10] * a[13] - a[8] * a[1] * a[14] + a[8] * a[2] * a[13] + a[12] * a[1] * a[10] - a[12] * a[2] * a[9];
            inv[2] = a[1] * a[6] * a[15] - a[1] * a[7] * a[14] - a[5] * a[2] * a[15] + a[5] * a[3] * a[14] + a[13] * a[2] * a[7] - a[13] * a[3] * a[6];
            inv[6] = -a[0] * a[6] * a[15] + a[0] * a[7] * a[14] + a[4] * a[2] * a[15] - a[4] * a[3] * a[14] - a[12] * a[2] * a[7] + a[12] * a[3] * a[6];
            inv[10] = a[0] * a[5] * a[15] - a[0] * a[7] * a[13] - a[4] * a[1] * a[15] + a[4] * a[3] * a[13] + a[12] * a[1] * a[7] - a[12] * a[3] * a[5];
            inv[14] = -a[0] * a[5] * a[14] + a[0] * a[6] * a[13] + a[4] * a[1] * a[14] - a[4] * a[2] * a[13] - a[12] * a[1] * a[6] + a[12] * a[2] * a[5];
            inv[3] = -a[1] * a[6] * a[11] + a[1] * a[7] * a[10] + a[5] * a[2] * a[11] - a[5] * a[3] * a[10] - a[9] * a[2] * a[7] + a[9] * a[3] * a[6];
            inv[7] = a[0] * a[6] * a[11] - a[0] * a[7] * a[10] - a[4] * a[2] * a[11] + a[4] * a[3] * a[10] + a[8] * a[2] * a[7] - a[8] * a[3] * a[6];
            inv[11] = -a[0] * a[5] * a[11] + a[0] * a[7] * a[9] + a[4] * a[1] * a[11] - a[4] * a[3] * a[9] - a[8] * a[1] * a[7] + a[8] * a[3] * a[5];
            inv[15] = a[0] * a[5] * a[10] - a[0] * a[6] * a[9] - a[4] * a[1] * a[10] + a[4] * a[2] * a[9] + a[8] * a[1] * a[6] - a[8] * a[2] * a[5];

            double det = a[0] * inv[0] + a[1] * inv[4] + a[2] * inv[8] + a[3] * inv[12];
            if (Math.Abs(det) < 1e-24) return false;
            double invDet = 1.0 / det;
            for (int i = 0; i < 16; i++) invOut[i] = (float)(inv[i] * invDet);
            return true;
        }

        public void ClearWorldVbos()
        {
            if (GL.wglGetCurrentContext() != IntPtr.Zero && GL.DeleteBuffers != null)
            {
                for (int i = 0; i < _gpuResident.Count; i++)
                {
                    uint v = _gpuResident[i].Vbo;
                    if (v != 0) GL.DeleteBuffers(1, ref v);
                    _gpuResident[i].Vbo = 0;
                }
            }
            else
            {
                for (int i = 0; i < _gpuResident.Count; i++) _gpuResident[i].Vbo = 0;
            }
            _gpuResident.Clear();
            _activeGpuBytes = 0;
        }

        public void Dispose()
        {
            ClearWorldVbos();
            _world = null;
            if (!_glInitialized || GL.wglGetCurrentContext() == IntPtr.Zero) return;
            try
            {
                if (_dynVbo != 0) GL.DeleteBuffers(1, ref _dynVbo);
                if (_quadVbo != 0) GL.DeleteBuffers(1, ref _quadVbo);
                if (_meshVao != 0) GL.DeleteVertexArrays(1, ref _meshVao);
                if (_quadVao != 0) GL.DeleteVertexArrays(1, ref _quadVao);
                if (_shadowFbo0 != 0) GL.DeleteFramebuffers(1, ref _shadowFbo0);
                if (_shadowFbo1 != 0) GL.DeleteFramebuffers(1, ref _shadowFbo1);
                if (_sceneDepthFbo != 0) GL.DeleteFramebuffers(1, ref _sceneDepthFbo);
                if (_shadowTex0 != 0) GL.glDeleteTextures(1, ref _shadowTex0);
                if (_shadowTex1 != 0) GL.glDeleteTextures(1, ref _shadowTex1);
                if (_sceneDepthTex != 0) GL.glDeleteTextures(1, ref _sceneDepthTex);
                if (_shadowProg != 0) GL.DeleteProgram(_shadowProg);
                if (_turboProg != 0) GL.DeleteProgram(_turboProg);
                if (_compProg != 0) GL.DeleteProgram(_compProg);
            }
            catch { }
            _glInitialized = false;
        }

        // ------------------------------------------------------------------ GLSL 330 Shaders
        private const string ShadowVertSrc = @"#version 330 core
layout(location = 0) in vec3 aPos;
uniform mat4 uMvp;
void main() {
    gl_Position = uMvp * vec4(aPos, 1.0);
}
";

        private const string ShadowFragSrc = @"#version 330 core
void main() {}
";

        // TURBO DIRECT-VBO SHADER: Opaque Shaded Surfaces + Translucent Fresnel Glass + Procedural SketchUp Edges + 2-Cascade PCF + Fog!
        private const string TurboVertSrc = @"#version 330 core
layout(location = 0) in vec3 aPos;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec4 aColor;

uniform mat4 uRelToClip;

out vec3 vWorldPos;
out vec3 vNormal;
out vec4 vColor;

void main() {
    vWorldPos = aPos;
    vNormal = aNormal;
    vColor = aColor;
    gl_Position = uRelToClip * vec4(aPos, 1.0);
}
";

        private const string TurboFragSrc = @"#version 330 core
in vec3 vWorldPos;
in vec3 vNormal;
in vec4 vColor;

uniform sampler2DShadow uShadowMap0;
uniform sampler2DShadow uShadowMap1;
uniform int uShadowsOn;
uniform int uIsGlassPass;
uniform mat4 uLight0;
uniform mat4 uLight1;

uniform vec3 uCamRelPos;
uniform vec3 uSunDir;
uniform vec3 uSunColor;
uniform vec3 uShadowTint;
uniform vec3 uFogColor;
uniform vec3 uFogParams;

out vec4 fragColor;

float cascadeCoverage(vec3 s) {
    if (s.z <= 0.0001 || s.z >= 0.9999) return 0.0;
    vec2 d = min(s.xy, 1.0 - s.xy);
    return smoothstep(0.02, 0.08, min(d.x, d.y));
}

// 4-tap hardware sampler2DShadow bilinear PCF (= 16 samples quality in 4 instructions!)
float sampleLit(sampler2DShadow smap, mat4 lightMat, vec3 worldPos, vec3 normal, float baseTexelMeters) {
    float cosTheta = clamp(dot(normal, uSunDir), 0.0, 1.0);
    float sinTheta = sqrt(max(0.0, 1.0 - cosTheta * cosTheta));
    vec3 biasedPos = worldPos + normal * (baseTexelMeters * (0.85 + 1.15 * sinTheta));
    vec3 s = (lightMat * vec4(biasedPos, 1.0)).xyz * 0.5 + 0.5;
    if (any(lessThan(s, vec3(0.0))) || any(greaterThan(s, vec3(1.0))))
        return 1.0;

    float zRef = s.z - max(0.00015, 0.00045 * (1.0 - cosTheta));
    vec2 stepUv = 0.65 / vec2(textureSize(smap, 0));
    float lit = texture(smap, vec3(s.xy + vec2(-stepUv.x, -stepUv.y), zRef))
              + texture(smap, vec3(s.xy + vec2( stepUv.x, -stepUv.y), zRef))
              + texture(smap, vec3(s.xy + vec2(-stepUv.x,  stepUv.y), zRef))
              + texture(smap, vec3(s.xy + vec2( stepUv.x,  stepUv.y), zRef));
    return lit * 0.25;
}

void main() {
    vec3 dpdx = dFdx(vWorldPos);
    vec3 dpdy = dFdy(vWorldPos);
    vec3 geomN = cross(dpdx, dpdy);
    float gLen = length(geomN);
    geomN = gLen > 1e-12 ? (geomN / gLen) : vec3(0.0, 0.0, 1.0);

    vec3 N = length(vNormal) > 0.1 ? normalize(vNormal) : geomN;
    if (dot(N, geomN) < 0.0) N = -N;

    float camDist = length(vWorldPos - uCamRelPos);
    float fogT = smoothstep(uFogParams.x, uFogParams.y, camDist) * uFogParams.z;
    fogT *= fogT * (3.0 - 2.0 * fogT);

    // TRANSLUCENT ARCHITECTURAL GLASS PASS (Fresnel sky reflection + sun glint + see-through!)
    if (uIsGlassPass != 0) {
        vec3 V = camDist > 1e-5 ? ((uCamRelPos - vWorldPos) / camDist) : vec3(0.0, 0.0, 1.0);
        float ndotv = abs(dot(N, V));
        float fresnel = pow(clamp(1.0 - ndotv, 0.0, 1.0), 3.2);
        vec3 R = reflect(-uSunDir, N);
        float sunSpec = pow(max(0.0, dot(R, V)), 48.0) * 0.55;

        vec3 glassCol = mix(vColor.rgb * uSunColor, uFogColor * 1.08, fresnel * 0.65) + uSunColor * sunSpec;
        float nEdge = length(fwidth(N));
        float paneBorder = smoothstep(0.35, 0.80, nEdge);
        glassCol = mix(glassCol, vColor.rgb * 0.55, paneBorder * 0.35);
        glassCol = mix(glassCol, uFogColor, fogT);

        float alpha = clamp(vColor.a + fresnel * 0.30 + sunSpec * 0.45 + paneBorder * 0.15, 0.16, 0.82);
        fragColor = vec4(clamp(glassCol, 0.0, 1.0), alpha);
        return;
    }

    float ndotl = dot(N, uSunDir);
    float lit = clamp(ndotl * 1.4, 0.0, 1.0);

    if (uShadowsOn != 0) {
        if (ndotl <= 0.005) {
            lit = 0.0;
        } else {
            vec3 s0 = (uLight0 * vec4(vWorldPos, 1.0)).xyz * 0.5 + 0.5;
            float w0 = cascadeCoverage(s0);
            if (w0 >= 0.995) {
                lit = sampleLit(uShadowMap0, uLight0, vWorldPos, N, 0.028);
            } else {
                vec3 s1 = (uLight1 * vec4(vWorldPos, 1.0)).xyz * 0.5 + 0.5;
                float w1 = cascadeCoverage(s1);
                float l1 = w1 > 0.001 ? sampleLit(uShadowMap1, uLight1, vWorldPos, N, 0.16) : 1.0;
                if (w0 > 0.001) {
                    float l0 = sampleLit(uShadowMap0, uLight0, vWorldPos, N, 0.028);
                    lit = mix(l1, l0, w0);
                } else {
                    lit = mix(1.0, l1, w1);
                }
            }
            lit *= smoothstep(0.005, 0.14, ndotl);
        }
    }

    // SunLite SketchUp style matte shading + sky hemisphere bounce
    float skyHemi = 0.86 + 0.14 * N.z;
    float camLambert = 0.82 + 0.18 * abs(N.z);
    vec3 lightCol = mix(uShadowTint * skyHemi, uSunColor * (0.90 + 0.14 * max(0.0, ndotl)), lit);
    vec3 col = vColor.rgb * lightCol * camLambert;

    // Crisp procedural 1px SketchUp crease outline (zero geometry cost!)
    float nEdge = length(fwidth(N));
    float crease = smoothstep(0.38, 0.80, nEdge);
    col *= (1.0 - crease * 0.42);

    // Distance fog into sky horizon
    col = mix(col, uFogColor, fogT);

    fragColor = vec4(clamp(col, 0.0, 1.0), 1.0);
}
";

        private const string CompVertSrc = @"#version 330 core
layout(location = 0) in vec3 aQuadPos;
void main() {
    gl_Position = vec4(aQuadPos.xy, 0.0, 1.0);
}
";

        // ZERO-COLOR-BLIT DEFERRED SHADOW & FOG OVERLAY (Out.rgb = fragColor.rgb + Dst.rgb * fragColor.a)
        private const string CompFragSrc = @"#version 330 core
uniform sampler2D uSceneDepth;
uniform sampler2DShadow uShadowMap0;
uniform sampler2DShadow uShadowMap1;

uniform int uZeroToOneDepth;
uniform vec2 uViewportOrigin;
uniform vec2 uViewportSize;

uniform mat4 uInvProj;
uniform mat4 uCamToRel;
uniform mat4 uLight0;
uniform mat4 uLight1;

uniform vec3 uCamRelPos;
uniform vec3 uSunDir;
uniform float uShadowLuminance;
uniform vec3 uWarmAdd;
uniform vec3 uFogColor;
uniform vec3 uFogParams;

out vec4 fragColor;

vec3 reconstructRelPos(vec2 uv, float rawDepth) {
    float zClip = uZeroToOneDepth != 0 ? rawDepth : (rawDepth * 2.0 - 1.0);
    vec4 eye = uInvProj * vec4(uv * 2.0 - 1.0, zClip, 1.0);
    return (uCamToRel * vec4(eye.xyz / eye.w, 1.0)).xyz;
}

float cascadeCoverage(vec3 s) {
    if (s.z <= 0.0001 || s.z >= 0.9999) return 0.0;
    vec2 d = min(s.xy, 1.0 - s.xy);
    return smoothstep(0.02, 0.08, min(d.x, d.y));
}

float sampleLit(sampler2DShadow smap, mat4 lightMat, vec3 worldPos, vec3 normal, float baseTexelMeters) {
    float cosTheta = clamp(dot(normal, uSunDir), 0.0, 1.0);
    float sinTheta = sqrt(max(0.0, 1.0 - cosTheta * cosTheta));
    vec3 biasedPos = worldPos + normal * (baseTexelMeters * (0.85 + 1.15 * sinTheta));
    vec3 s = (lightMat * vec4(biasedPos, 1.0)).xyz * 0.5 + 0.5;
    if (any(lessThan(s, vec3(0.0))) || any(greaterThan(s, vec3(1.0))))
        return 1.0;

    float zRef = s.z - max(0.00015, 0.00045 * (1.0 - cosTheta));
    vec2 stepUv = 0.65 / vec2(textureSize(smap, 0));
    float lit = texture(smap, vec3(s.xy + vec2(-stepUv.x, -stepUv.y), zRef))
              + texture(smap, vec3(s.xy + vec2( stepUv.x, -stepUv.y), zRef))
              + texture(smap, vec3(s.xy + vec2(-stepUv.x,  stepUv.y), zRef))
              + texture(smap, vec3(s.xy + vec2( stepUv.x,  stepUv.y), zRef));
    return lit * 0.25;
}

void main() {
    vec2 uv = (gl_FragCoord.xy - uViewportOrigin) / uViewportSize;
    float dC = texture(uSceneDepth, uv).r;
    if (dC >= 0.999998) discard;

    vec3 P = reconstructRelPos(uv, dC);
    vec2 px = 1.0 / uViewportSize;
    float dR = texture(uSceneDepth, uv + vec2(px.x, 0.0)).r;
    float dU = texture(uSceneDepth, uv + vec2(0.0, px.y)).r;
    vec3 dpdx = reconstructRelPos(uv + vec2(px.x, 0.0), dR) - P;
    vec3 dpdy = reconstructRelPos(uv + vec2(0.0, px.y), dU) - P;
    vec3 N = cross(dpdx, dpdy);
    float nLen = length(N);
    N = nLen > 1e-12 ? (N / nLen) : vec3(0.0, 0.0, 1.0);

    float ndotl = dot(N, uSunDir);
    float lit = 0.0;
    if (ndotl > 0.005) {
        vec3 s0 = (uLight0 * vec4(P, 1.0)).xyz * 0.5 + 0.5;
        float w0 = cascadeCoverage(s0);
        if (w0 >= 0.995) {
            lit = sampleLit(uShadowMap0, uLight0, P, N, 0.028);
        } else {
            vec3 s1 = (uLight1 * vec4(P, 1.0)).xyz * 0.5 + 0.5;
            float w1 = cascadeCoverage(s1);
            float l1 = w1 > 0.001 ? sampleLit(uShadowMap1, uLight1, P, N, 0.16) : 1.0;
            if (w0 > 0.001) {
                float l0 = sampleLit(uShadowMap0, uLight0, P, N, 0.028);
                lit = mix(l1, l0, w0);
            } else {
                lit = mix(1.0, l1, w1);
            }
        }
        lit *= smoothstep(0.005, 0.14, ndotl);
    }

    float camDist = length(P - uCamRelPos);
    float fogT = smoothstep(uFogParams.x, uFogParams.y, camDist) * uFogParams.z;
    fogT *= fogT * (3.0 - 2.0 * fogT);

    // Early discard for fully sunlit near pixels -> saves 60%+ framebuffer write bandwidth!
    if (lit > 0.99 && fogT < 0.005 && uWarmAdd.x < 0.002)
        discard;

    float dstMul = mix(uShadowLuminance, 1.0, lit) * (1.0 - fogT);
    vec3 srcAdd = uFogColor * fogT + uWarmAdd * lit * (1.0 - fogT);
    fragColor = vec4(srcAdd, dstMul);
}
";
    }
}
