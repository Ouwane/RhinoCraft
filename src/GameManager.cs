using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace RhinoCraft
{
    /// <summary>
    /// Central controller for RhinoCraft: manages the game loop, input hooks, camera,
    /// physics world, audio, sky/sun lighting, fullscreen viewport, and voxel building.
    /// </summary>
    internal sealed class GameManager
    {
        public static GameManager Instance { get; private set; }

        public readonly Player Player = new Player();
        public readonly SkyAndLight Sky = new SkyAndLight();
        public readonly ParticleSystem Particles = new ParticleSystem();
        public readonly LiteShadowEngine Shadows = new LiteShadowEngine();
        private readonly TurboCullConduit _turboCull = new TurboCullConduit();
        public readonly FullscreenHelper Fullscreen = new FullscreenHelper();
        public readonly ViewportOverlay Overlay = new ViewportOverlay();
        private readonly OverlayMouseCallback _mouseCallback = new OverlayMouseCallback();
        private readonly InputManager _input = new InputManager();
        private readonly AudioEngine _audio = new AudioEngine();
        private readonly MusicBox _music = new MusicBox();

        public CollisionWorld World { get; private set; }
        public RhinoDoc GameDoc { get; private set; }
        public RhinoView GameView { get; private set; }

        public bool IsPlaying { get; private set; }
        public bool IsMouseCaptured { get; private set; }
        public bool ShowDebug => Overlay.ShowDebug;

        // Scale conversion between "game meters" (Steve = 1.8m) and Rhino document units
        public double UnitsPerMeter { get; private set; } = 1.0;
        public double MetersPerUnit { get; private set; } = 1.0;

        // Spawn state (stored in document coordinates)
        private uint _spawnDocSerial;
        private bool _hasCustomSpawn;
        public Point3d SpawnDocPoint { get; private set; } = Point3d.Origin;
        public double SpawnYaw { get; private set; }
        public bool HasCustomSpawn
        {
            get
            {
                EnsureSpawnLoaded(RhinoDoc.ActiveDoc);
                return _hasCustomSpawn;
            }
        }

        // Gameplay HUD state
        public int SelectedSlot { get; private set; }
        public int Health { get; private set; } = 20;
        public double HurtFlash { get; private set; }
        public double SwingProgress => _swingActive ? _swingTime / SwingDuration : 0.0;
        public string ToastMessage { get; private set; }
        public double ToastTimer { get; private set; }
        public double Fps { get; private set; } = 60.0;

        // Voxel raycast state
        public bool HasTargetHit { get; private set; }
        public RayHit TargetHit { get; private set; }
        public BoundingBox TargetHighlightBoxMeters { get; private set; }

        // Saved viewport state for clean restoration when stopping
        private uint _savedViewSerial;
        private DisplayModeDescription _savedDisplayMode;
        private Point3d _savedCamLoc, _savedCamTarget;
        private Vector3d _savedCamUp;
        private double _savedLens;
        private bool _savedWasPerspective;
        private bool _enteredFullscreenDuringGame;

        // Timing & double-tap detection
        private readonly Stopwatch _clock = new Stopwatch();
        private double _lastTickSec;
        private double _currentFov = 70.0;
        private bool _cursorHidden;
        private double _lastSpacePressTime = -10.0;
        private double _lastWPressTime = -10.0;
        private bool _doubleTapSprint;
        private bool _wasWDown;
        private bool _swingActive;
        private double _swingTime;
        private const double SwingDuration = 0.24;
        private double _regenCooldown;
        private double _regenTimer;

        private const string DocSpawnKey = "RhinoCraft_Spawn";

        public static void Initialize()
        {
            if (Instance != null) return;
            Instance = new GameManager();
            Instance.InitInternal();
        }

        private void InitInternal()
        {
            Sfx.Build();
            Overlay.Enabled = true;
            _mouseCallback.Enabled = true;

            RhinoDoc.CloseDocument += OnCloseDocument;
            RhinoDoc.BeginOpenDocument += OnBeginOpenDocument;
            RhinoApp.AppSettingsChanged += (_, __) => UpdateScales(RhinoDoc.ActiveDoc);
            UpdateScales(RhinoDoc.ActiveDoc);
        }

        public void Shutdown()
        {
            StopGame();
            Overlay.Enabled = false;
            _mouseCallback.Enabled = false;
            if (Fullscreen.IsFullscreen) Fullscreen.Exit(RhinoDoc.ActiveDoc);
            Shadows.Dispose();
            _input.Dispose();
            _audio.Dispose();
        }

        private void OnBeginOpenDocument(object sender, DocumentOpenEventArgs e)
        {
            if (IsPlaying) StopGame();
        }

        private void OnCloseDocument(object sender, DocumentEventArgs e)
        {
            if (IsPlaying && GameDoc != null && e.DocumentSerialNumber == GameDoc.RuntimeSerialNumber)
                StopGame();
        }

        public void UpdateScales(RhinoDoc doc)
        {
            double baseUnitsPerMeter = 1.0;
            if (doc != null)
            {
                double s = RhinoMath.UnitScale(UnitSystem.Meters, doc.ModelUnitSystem);
                if (!double.IsNaN(s) && !double.IsInfinity(s) && s > 1e-9)
                    baseUnitsPerMeter = s;
            }
            double mult = Math.Max(0.01, Math.Min(1000.0, Settings.PlayerScale));
            UnitsPerMeter = baseUnitsPerMeter * mult;
            MetersPerUnit = 1.0 / UnitsPerMeter;
        }

        public void EnsureAudioStarted()
        {
            _audio.Master = (float)Math.Max(0.0, Math.Min(1.0, Settings.Volume));
            if (!_audio.IsRunning) _audio.Start();
        }

        public void PlayUiClick()
        {
            EnsureAudioStarted();
            _audio.Play(Sfx.Click, 0.55f);
        }

        public void ShowToast(string msg, double seconds = 2.6)
        {
            ToastMessage = msg;
            ToastTimer = seconds;
        }

        // ------------------------------------------------------------------ HUD button dispatch
        public void HandleHudButton(HudButtonId id, RhinoView clickedView)
        {
            var doc = clickedView?.Document ?? RhinoDoc.ActiveDoc;
            if (doc == null) return;

            switch (id)
            {
                case HudButtonId.SetSpawn:
                    if (IsPlaying) CaptureMouse(false);
                    PickSpawnInteractive(doc);
                    break;

                case HudButtonId.Start:
                    if (!IsPlaying)
                        StartGame(doc, clickedView);
                    else if (!IsMouseCaptured)
                        CaptureMouse(true);
                    break;

                case HudButtonId.Stop:
                    if (IsPlaying) StopGame();
                    break;

                case HudButtonId.Fullscreen:
                    ToggleFullscreen(doc, clickedView);
                    break;

                case HudButtonId.Help:
                    Overlay.ShowHelp = !Overlay.ShowHelp;
                    doc.Views.Redraw();
                    break;
            }
        }

        public void ToggleFullscreen(RhinoDoc doc, RhinoView preferredView = null)
        {
            doc = doc ?? GameDoc ?? RhinoDoc.ActiveDoc;
            if (doc == null) return;

            bool wasCaptured = IsMouseCaptured;
            if (wasCaptured) CaptureMouse(false);

            bool entering = !Fullscreen.IsFullscreen;
            var view = Fullscreen.Toggle(doc, preferredView ?? GameView ?? doc.Views.ActiveView);
            if (IsPlaying && view != null)
            {
                GameView = view;
                if (entering) _enteredFullscreenDuringGame = true;
                if (Settings.UseSunLiteMode) ApplySunLiteSketchUpMode(GameView);
                SyncTurboState();
                if (wasCaptured) CaptureMouse(true);
            }
            ShowToast(Fullscreen.IsFullscreen ? "⛶ 已进入无边框全屏视窗 (按 F11 可退出)" : "❐ 已退出全屏视窗");
            doc.Views.Redraw();
        }

        // ------------------------------------------------------------------ Spawn point management
        private void EnsureSpawnLoaded(RhinoDoc doc)
        {
            if (doc == null) return;
            if (_spawnDocSerial == doc.RuntimeSerialNumber) return;
            _spawnDocSerial = doc.RuntimeSerialNumber;
            _hasCustomSpawn = false;
            UpdateScales(doc);

            string raw = doc.Strings.GetValue(DocSpawnKey);
            if (!string.IsNullOrEmpty(raw))
            {
                var parts = raw.Split(',');
                if (parts.Length >= 4 &&
                    double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) &&
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double z) &&
                    double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double yaw))
                {
                    SpawnDocPoint = new Point3d(x, y, z);
                    SpawnYaw = yaw;
                    _hasCustomSpawn = true;
                }
            }
        }

        public void SetSpawnPoint(RhinoDoc doc, Point3d docPoint, double yawRadians)
        {
            if (doc == null) return;
            UpdateScales(doc);
            _spawnDocSerial = doc.RuntimeSerialNumber;
            SpawnDocPoint = docPoint;
            SpawnYaw = yawRadians;
            _hasCustomSpawn = true;

            string serialized = string.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R},{3:R}",
                docPoint.X, docPoint.Y, docPoint.Z, yawRadians);
            doc.Strings.SetString(DocSpawnKey, serialized);

            if (IsPlaying)
            {
                TeleportToSpawn();
                ShowToast("📍 人物起点已更新并传送！");
            }
            else
            {
                RhinoApp.WriteLine($"[RhinoCraft] 已设定人物起点: ({docPoint.X:0.##}, {docPoint.Y:0.##}, {docPoint.Z:0.##})，点击左下角 [▶ 开始] 即可进入游玩！");
            }
            doc.Views.Redraw();
        }

        public bool PickSpawnInteractive(RhinoDoc doc)
        {
            if (doc == null) return false;
            UpdateScales(doc);

            using (var gp = new GetPoint())
            {
                gp.SetCommandPrompt("点选人物出生点 (可点击任意 Brep / 网格 / 曲面或地面)");
                gp.AcceptNothing(true);
                if (gp.Get() != GetResult.Point)
                    return false;

                Point3d pt = gp.Point();
                var view = gp.View() ?? doc.Views.ActiveView;

                // Snap onto actual surface if user clicked in perspective without osnap
                var tempWorld = CollisionWorld.Build(doc, MetersPerUnit);
                if (view != null && gp.PointOnObject() == null)
                {
                    var vp = view.ActiveViewport;
                    if (vp.GetFrustumLine(
                        vp.WorldToClient(pt).X,
                        vp.WorldToClient(pt).Y,
                        out Line rayLine))
                    {
                        var ro = rayLine.From * MetersPerUnit;
                        var rd = rayLine.Direction;
                        if (rd.Unitize() && tempWorld.Raycast(ro, rd, 2000.0, out RayHit rhit))
                        {
                            pt = rhit.Point * UnitsPerMeter;
                        }
                    }
                }

                // Default yaw = horizontal camera direction of active viewport
                double yaw = 0;
                if (view != null)
                {
                    var dir = view.ActiveViewport.CameraDirection;
                    if (Math.Abs(dir.X) + Math.Abs(dir.Y) > 1e-6)
                        yaw = Math.Atan2(dir.Y, dir.X);
                }

                // Optional second click to orient facing direction
                using (var gd = new GetPoint())
                {
                    gd.SetCommandPrompt("点选初始面向方向 (直接按 Enter 使用当前视角方向)");
                    gd.SetBasePoint(pt, true);
                    gd.DrawLineFromPoint(pt, true);
                    gd.AcceptNothing(true);
                    var res = gd.Get();
                    if (res == GetResult.Point)
                    {
                        var d = gd.Point() - pt;
                        if (Math.Abs(d.X) + Math.Abs(d.Y) > 1e-6)
                            yaw = Math.Atan2(d.Y, d.X);
                    }
                }

                EnsureAudioStarted();
                _audio.Play(Sfx.Pop, 0.6f);
                SetSpawnPoint(doc, pt, yaw);
                return true;
            }
        }

        // ------------------------------------------------------------------ Start / Stop Game
        public void StartGame(RhinoDoc doc = null, RhinoView view = null)
        {
            doc = doc ?? RhinoDoc.ActiveDoc;
            if (doc == null) return;
            if (IsPlaying)
            {
                CaptureMouse(true);
                return;
            }

            EnsureSpawnLoaded(doc);
            UpdateScales(doc);

            view = view ?? Fullscreen.FullscreenView ?? doc.Views.ActiveView;
            if (view == null) return;

            GameDoc = doc;
            GameView = view;
            _enteredFullscreenDuringGame = false;

            // Save original viewport camera & display mode so we restore cleanly on StopGame
            var vp = view.ActiveViewport;
            _savedViewSerial = view.RuntimeSerialNumber;
            _savedDisplayMode = vp.DisplayMode;
            _savedCamLoc = vp.CameraLocation;
            _savedCamTarget = vp.CameraTarget;
            _savedCamUp = vp.CameraUp;
            _savedWasPerspective = vp.IsPerspectiveProjection;
            _savedLens = vp.Camera35mmLensLength;

            // Build BVH collision world from all visible Breps, Surfaces, Extrusions, Meshes, SubDs, Blocks
            World = CollisionWorld.Build(doc, MetersPerUnit);
            double minZ = World.Bounds.IsValid ? World.Bounds.Min.Z : 0.0;
            World.GroundEnabled = Settings.VirtualGround;
            World.GroundZ = minZ;
            Shadows.SetWorld(World);

            // Determine spawn point in meters
            DetermineInitialPose(vp, out Point3d spawnFeetMeters, out double spawnYaw);
            Player.Teleport(spawnFeetMeters, spawnYaw);
            // Settle onto ground immediately if right above surface
            if (Player.FindGround(World, Player.Pos, Player.StepHeight, 2.0, out double gz, out HitKind gk, out int gbi))
            {
                Player.Pos.Z = gz;
                Player.OnGround = true;
                Player.GroundKind = gk;
                Player.GroundBlockIndex = gbi;
                Player.FallStartZ = gz;
            }

            // Prepare audio, music, lighting, particles, HUD
            EnsureAudioStarted();
            _music.Reset();
            Particles.Clear();
            Health = 20;
            HurtFlash = 0;
            _currentFov = Settings.Fov;
            Overlay.ShowHelp = false;

            if (Settings.DriveDocSun)
            {
                Sky.SaveDocLighting(doc);
                Sky.Update(0.0, doc);
            }
            if (Settings.UseSunLiteMode)
            {
                ApplySunLiteSketchUpMode(GameView);
            }

            // Auto-select Turbo Direct-VBO Mode on large masterplan files (or user preference)
            bool useTurbo = Settings.TurboModePref == 1 || (Settings.TurboModePref == 0 && World.IsLargeScene);
            Shadows.ActiveTurboMode = useTurbo;
            SyncTurboState();

            _input.ClearEvents();
            _input.Install();
            _input.Listen = true;

            IsPlaying = true;
            _clock.Restart();
            _lastTickSec = 0;

            CaptureMouse(true);
            UpdateViewportCamera(0.016);
            ShowToast(useTurbo
                ? $"⚡ 已自动启用巨型场景 Turbo 极速直绘引擎 ({World.TriangleCount:N0} 面) · F4 可切换"
                : "⛏ 进入游玩模式！ESC 释放鼠标 · F4 极速模式 · F5 视角 · F11 全屏");

            RhinoApp.Idle -= OnRhinoIdle;
            RhinoApp.Idle += OnRhinoIdle;
            GameView.Redraw();
        }

        public void StopGame()
        {
            if (!IsPlaying) return;

            RhinoApp.Idle -= OnRhinoIdle;
            CaptureMouse(false);
            _input.Listen = false;
            _input.Swallow = false;
            _input.Uninstall();
            _turboCull.Enabled = false;
            _audio.StopAll();
            IsPlaying = false;
            HasTargetHit = false;
            Particles.Clear();

            // Exit fullscreen if it was entered during gameplay
            if (_enteredFullscreenDuringGame && Fullscreen.IsFullscreen)
            {
                Fullscreen.Exit(GameDoc);
                _enteredFullscreenDuringGame = false;
            }

            // Restore original document Sun / Skylight
            if (GameDoc != null)
            {
                Sky.RestoreDocLighting(GameDoc);
            }

            // Restore original viewport camera & display mode
            var origView = RhinoView.FromRuntimeSerialNumber(_savedViewSerial);
            if (origView != null)
            {
                try
                {
                    var vp = origView.ActiveViewport;
                    if (_savedDisplayMode != null)
                        vp.DisplayMode = _savedDisplayMode;
                    if (_savedWasPerspective)
                        vp.ChangeToPerspectiveProjection(true, _savedLens > 1 ? _savedLens : 50.0);
                    else
                        vp.ChangeToParallelProjection(true);
                    vp.SetCameraLocations(_savedCamTarget, _savedCamLoc);
                    vp.CameraUp = _savedCamUp;
                }
                catch { }
            }

            GameDoc?.Views.Redraw();
            GameView = null;
            GameDoc = null;
            World = null;
        }

        private void SyncTurboState()
        {
            if (Shadows.ActiveTurboMode && GameView != null)
            {
                _turboCull.TargetViewportId = GameView.ActiveViewportID;
                _turboCull.Enabled = true;
            }
            else
            {
                _turboCull.Enabled = false;
            }
        }

        private static void ApplySunLiteSketchUpMode(RhinoView view)
        {
            if (view == null) return;
            try
            {
                var mode = SunLiteDisplayMode.EnsureAndGet();
                if (mode != null)
                    view.ActiveViewport.DisplayMode = mode;
            }
            catch { }
        }

        private void DetermineInitialPose(RhinoViewport vp, out Point3d feetMeters, out double yaw)
        {
            if (_hasCustomSpawn)
            {
                feetMeters = SpawnDocPoint * MetersPerUnit;
                yaw = SpawnYaw;
                return;
            }

            var camDir = vp.CameraDirection;
            yaw = Math.Abs(camDir.X) + Math.Abs(camDir.Y) > 1e-6 ? Math.Atan2(camDir.Y, camDir.X) : 0.0;

            // 1) Try raycasting down from viewport target (where the user is currently looking)
            var targetM = vp.CameraTarget * MetersPerUnit;
            if (World.Raycast(new Point3d(targetM.X, targetM.Y, targetM.Z + 50.0), -Vector3d.ZAxis, 200.0, out RayHit thit)
                && thit.Normal.Z >= Player.CosMaxSlope)
            {
                feetMeters = thit.Point;
                return;
            }

            // 2) Try center of model bounding box from top down
            if (World.Bounds.IsValid)
            {
                var c = World.Bounds.Center;
                double topZ = World.Bounds.Max.Z + 10.0;
                if (World.Raycast(new Point3d(c.X, c.Y, topZ), -Vector3d.ZAxis, World.Bounds.Diagonal.Z + 25.0, out RayHit bhit)
                    && bhit.Normal.Z >= Player.CosMaxSlope)
                {
                    feetMeters = bhit.Point;
                    return;
                }
                feetMeters = new Point3d(c.X, c.Y, World.Bounds.Max.Z + 0.2);
                return;
            }

            // 3) Empty scene -> superflat origin
            feetMeters = new Point3d(0, 0, World.GroundZ);
        }

        public void TeleportToSpawn()
        {
            if (!IsPlaying || GameView == null) return;
            DetermineInitialPose(GameView.ActiveViewport, out Point3d feet, out double yaw);
            Player.Teleport(feet, yaw);
            if (Player.FindGround(World, Player.Pos, Player.StepHeight, 2.0, out double gz, out HitKind gk, out int gbi))
            {
                Player.Pos.Z = gz;
                Player.OnGround = true;
                Player.GroundKind = gk;
                Player.GroundBlockIndex = gbi;
                Player.FallStartZ = gz;
            }
        }

        // ------------------------------------------------------------------ Mouse capture
        public bool IsKeyDown(int vk) => _input.IsKeyDown(vk);

        public void CaptureMouse(bool capture)
        {
            if (capture == IsMouseCaptured) return;

            if (capture)
            {
                if (GameView == null || !Win32.IsOurProcessForeground()) return;
                var rect = GameView.ScreenRectangle;
                if (rect.Width < 40 || rect.Height < 40) return;

                IsMouseCaptured = true;
                Overlay.HoveredButton = HudButtonId.None;
                _input.ClearEvents();
                _input.Swallow = true;

                int cx = rect.Left + rect.Width / 2;
                int cy = rect.Top + rect.Height / 2;
                Win32.SetCursorPos(cx, cy);

                var clip = new Win32.RECT
                {
                    Left = rect.Left + 4,
                    Top = rect.Top + 4,
                    Right = rect.Right - 4,
                    Bottom = rect.Bottom - 4
                };
                Win32.ClipCursor(ref clip);

                if (!_cursorHidden)
                {
                    while (Win32.ShowCursor(false) >= 0) { }
                    _cursorHidden = true;
                }
                if (GameView.Handle != IntPtr.Zero)
                {
                    Win32.SetFocus(GameView.Handle);
                    _input.SuspendIme(GameView.Handle, RhinoApp.MainWindowHandle());
                }
            }
            else
            {
                IsMouseCaptured = false;
                _input.Swallow = false;
                _input.RestoreIme();
                _input.ClearEvents();
                Win32.ClipCursorNull(IntPtr.Zero);
                if (_cursorHidden)
                {
                    while (Win32.ShowCursor(true) < 0) { }
                    _cursorHidden = false;
                }
                GameView?.Redraw();
            }
        }

        // ------------------------------------------------------------------ Main Game Loop
        private void OnRhinoIdle(object sender, EventArgs e)
        {
            if (!IsPlaying) return;

            // Validate GameView is still open
            if (GameView == null || RhinoView.FromRuntimeSerialNumber(GameView.RuntimeSerialNumber) == null)
            {
                StopGame();
                return;
            }

            // Release mouse automatically if user Alt-Tabs out of Rhino
            if (IsMouseCaptured && !Win32.IsOurProcessForeground())
            {
                CaptureMouse(false);
            }

            double now = _clock.Elapsed.TotalSeconds;
            double dt = now - _lastTickSec;
            if (dt < 0.004)
            {
                // Cap at ~240hz max, yield tiny slice so CPU stays cool
                System.Threading.Thread.Sleep(1);
                now = _clock.Elapsed.TotalSeconds;
                dt = now - _lastTickSec;
            }
            _lastTickSec = now;
            double clampedDt = Math.Min(0.08, Math.Max(0.0005, dt));
            Fps = Fps * 0.9 + (1.0 / Math.Max(1e-4, dt)) * 0.1;

            StepFrame(clampedDt, now);
            GameView?.Redraw();
        }

        private void StepFrame(double dt, double now)
        {
            bool flyToggle = false;
            _input.PollUnlockedHotkeys();

            // 1. Process discrete key presses from hook queue
            while (_input.TryGetKeyPress(out int vk))
            {
                if (vk == Win32.VK_ESCAPE)
                {
                    if (Overlay.ShowHelp) Overlay.ShowHelp = false;
                    else if (IsMouseCaptured) CaptureMouse(false);
                    continue;
                }
                if (vk == Win32.VK_F11)
                {
                    ToggleFullscreen(GameDoc, GameView);
                    return;
                }
                if (!IsMouseCaptured) continue;

                if (vk == Win32.VK_SPACE)
                {
                    if (now - _lastSpacePressTime < 0.30)
                    {
                        flyToggle = true;
                        _lastSpacePressTime = -10.0;
                    }
                    else _lastSpacePressTime = now;
                }
                else if (vk == 'W')
                {
                    if (now - _lastWPressTime < 0.28)
                        _doubleTapSprint = true;
                    _lastWPressTime = now;
                }
                else if (vk == Win32.VK_F4)
                {
                    Shadows.ActiveTurboMode = !Shadows.ActiveTurboMode;
                    SyncTurboState();
                    PlayUiClick();
                    ShowToast(Shadows.ActiveTurboMode
                        ? "⚡ 已切换至: Turbo 极速直绘引擎 (绕过 Rhino 海量对象卡顿)"
                        : "🎨 已切换至: SunLite SketchUp 原生模式");
                }
                else if (vk == Win32.VK_PRIOR) // PageUp
                {
                    Settings.RenderDistance = Math.Min(650.0, Settings.RenderDistance + 50.0);
                    ShowToast($"🔭 渲染视距: {Settings.RenderDistance:0} m", 1.5);
                }
                else if (vk == Win32.VK_NEXT) // PageDown
                {
                    Settings.RenderDistance = Math.Max(90.0, Settings.RenderDistance - 50.0);
                    ShowToast($"🔭 渲染视距: {Settings.RenderDistance:0} m", 1.5);
                }
                else if (vk == Win32.VK_F5)
                {
                    Settings.CameraMode = (Settings.CameraMode + 1) % 3;
                    string modeName = Settings.CameraMode == 0 ? "第一人称" : (Settings.CameraMode == 1 ? "第三人称 (背视)" : "第三人称 (正视)");
                    PlayUiClick();
                    ShowToast($"🎥 视角切换: {modeName}");
                }
                else if (vk == Win32.VK_F3)
                {
                    Overlay.ShowDebug = !Overlay.ShowDebug;
                }
                else if (vk == Win32.VK_F1 || vk == 'H')
                {
                    Overlay.ShowHelp = !Overlay.ShowHelp;
                }
                else if (vk >= '1' && vk <= '9')
                {
                    SelectedSlot = vk - '1';
                    ShowToast($"手持方块: {Blocks.All[SelectedSlot].Name}", 1.4);
                }
                else if (vk == 'R')
                {
                    TeleportToSpawn();
                    _audio.Play(Sfx.Pop, 0.55f);
                    ShowToast("📍 已回到起点");
                }
                else if (vk == 'M')
                {
                    Settings.Music = !Settings.Music;
                    ShowToast(Settings.Music ? "🎵 背景钢琴音乐: 开启" : "🔇 背景钢琴音乐: 关闭");
                }
                else if (vk == 'G')
                {
                    Settings.EnableLiteShadows = !Settings.EnableLiteShadows;
                    PlayUiClick();
                    ShowToast(Settings.EnableLiteShadows ? "☀ 轻量分块 GPU 实时光影: 开启" : "⛅ 轻量分块 GPU 实时光影: 关闭");
                }
                else if (vk == 'T')
                {
                    // Cycle Dawn -> Noon -> Sunset -> Night
                    if (Sky.TimeOfDay < 0.22) Sky.TimeOfDay = 0.25;
                    else if (Sky.TimeOfDay < 0.45) Sky.TimeOfDay = 0.49;
                    else if (Sky.TimeOfDay < 0.72) Sky.TimeOfDay = 0.75;
                    else Sky.TimeOfDay = 0.04;
                    Sky.Update(0.0, GameDoc);
                    ShowToast($"☀ 时间切换: {Sky.PhaseLabel}");
                }
            }

            // Hotbar scroll wheel
            if (IsMouseCaptured && _input.WheelDelta != 0)
            {
                int steps = _input.WheelDelta / 120;
                SelectedSlot = ((SelectedSlot - steps) % 9 + 9) % 9;
                _input.WheelDelta = 0;
                ShowToast($"手持方块: {Blocks.All[SelectedSlot].Name}", 1.2);
            }

            // 2. Mouse look + Continuous movement input
            var pInput = new PlayerInput { FlyToggle = flyToggle };
            if (IsMouseCaptured && GameView != null)
            {
                var rect = GameView.ScreenRectangle;
                int cx = rect.Left + rect.Width / 2;
                int cy = rect.Top + rect.Height / 2;
                if (Win32.GetCursorPos(out var mp))
                {
                    int dx = mp.X - cx;
                    int dy = mp.Y - cy;
                    if (dx != 0 || dy != 0)
                    {
                        double radPerPx = Settings.MouseSensitivity * (Math.PI / 180.0);
                        Player.Yaw = Player.WrapAngle(Player.Yaw - dx * radPerPx);
                        double maxPitch = 89.0 * Math.PI / 180.0;
                        Player.Pitch = Math.Max(-maxPitch, Math.Min(maxPitch, Player.Pitch - dy * radPerPx));
                        Win32.SetCursorPos(cx, cy);
                    }
                }

                bool w = InputManager.IsDown('W') || InputManager.IsDown(Win32.VK_UP);
                bool s = InputManager.IsDown('S') || InputManager.IsDown(Win32.VK_DOWN);
                bool a = InputManager.IsDown('A') || InputManager.IsDown(Win32.VK_LEFT);
                bool d = InputManager.IsDown('D') || InputManager.IsDown(Win32.VK_RIGHT);
                if (!w && _wasWDown) _doubleTapSprint = false;
                _wasWDown = w;

                pInput.Forward = (w ? 1 : 0) - (s ? 1 : 0);
                pInput.Strafe = (d ? 1 : 0) - (a ? 1 : 0);
                pInput.Jump = InputManager.IsDown(Win32.VK_SPACE);
                pInput.Sneak = InputManager.IsDown(Win32.VK_SHIFT) || InputManager.IsDown(Win32.VK_LSHIFT);
                pInput.Sprint = InputManager.IsDown(Win32.VK_CONTROL) || InputManager.IsDown(Win32.VK_LCONTROL) || _doubleTapSprint;
                pInput.Up = pInput.Jump;
                pInput.Down = pInput.Sneak;

                // Continuous time scrub with [ and ]
                if (InputManager.IsDown(Win32.VK_OEM_4)) { Sky.TimeOfDay = (Sky.TimeOfDay - dt * 0.18 + 1.0) % 1.0; }
                if (InputManager.IsDown(Win32.VK_OEM_6)) { Sky.TimeOfDay = (Sky.TimeOfDay + dt * 0.18) % 1.0; }
            }

            // 3. Physics step
            Player.Update(dt, pInput, World);

            // Void rescue if virtual ground is off and player falls way below the model
            double voidFloor = (World.Bounds.IsValid ? World.Bounds.Min.Z : 0) - 65.0;
            if (Player.Pos.Z < voidFloor)
            {
                _audio.Play(Sfx.Hurt, 0.85f);
                HurtFlash = 1.0;
                TeleportToSpawn();
                ShowToast("🌌 掉出世界边界，已送回起点！");
            }

            // 4. Audio events & particles from player movement
            HandlePlayerEvents(dt);

            // 5. Block raycast & left/right/middle click actions
            UpdateTargetBlock();
            if (IsMouseCaptured)
            {
                if (_input.LeftClicked) { _input.LeftClicked = false; OnLeftClick(); }
                if (_input.RightClicked) { _input.RightClicked = false; OnRightClick(); }
                if (_input.MiddleClicked) { _input.MiddleClicked = false; OnMiddleClick(); }
            }

            // 6. Animations, timers, sky & music, viewport camera
            if (_swingActive)
            {
                _swingTime += dt;
                if (_swingTime >= SwingDuration) { _swingActive = false; _swingTime = 0; }
            }
            if (HurtFlash > 0) HurtFlash = Math.Max(0, HurtFlash - dt * 2.8);
            if (ToastTimer > 0) ToastTimer = Math.Max(0, ToastTimer - dt);

            if (_regenCooldown > 0) _regenCooldown -= dt;
            else if (Health < 20)
            {
                _regenTimer += dt;
                if (_regenTimer >= 2.2) { _regenTimer = 0; Health = Math.Min(20, Health + 1); }
            }

            Particles.Update(dt, World);
            Sky.Update(dt, GameDoc);
            _music.Update(dt, _audio, Settings.Music);
            UpdateViewportCamera(dt);
        }

        private void HandlePlayerEvents(double dt)
        {
            if (Player.StartedFlying || Player.StoppedFlying)
            {
                _audio.Play(Sfx.Whoosh, 0.55f);
                ShowToast(Player.Flying ? "🕊 飞行模式已开启 (Space上升 / Shift下降)" : "🚶 已切回步行重力模式", 1.8);
            }

            StepSound groundSound = GetCurrentGroundSound(out Color dustCol);
            float stepScale = (float)Math.Max(0.0, Math.Min(1.5, Settings.FootstepVolume));

            if (Player.JumpedThisFrame && stepScale > 0.001f)
            {
                _audio.Play(Sfx.Step(groundSound), 0.16f * stepScale, 1.12f);
            }

            if (Player.StepsThisFrame > 0)
            {
                if (stepScale > 0.001f)
                {
                    float pitch = 0.94f + (float)(new Random((int)(Player.DistanceWalked * 100)).NextDouble() * 0.12);
                    float baseVol = Player.Sneaking ? 0.08f : (Player.Sprinting ? 0.24f : 0.17f);
                    _audio.Play(Sfx.Step(groundSound), baseVol * stepScale, pitch);
                }

                if (Player.Sprinting && Player.OnGround)
                {
                    Particles.SpawnFootDust(Player.Pos, -Player.ForwardFlat, dustCol, 3);
                }
            }

            if (Player.LandFallDistance >= 0.75)
            {
                float vol = (float)Math.Min(0.48, 0.14 + Player.LandFallDistance * 0.045) * Math.Max(0.35f, stepScale);
                _audio.Play(Sfx.Land, vol);
                Particles.SpawnFootDust(Player.Pos, Vector3d.Zero, dustCol, 8);

                // Minecraft fall damage (> 3.5m)
                if (Player.LandFallDistance > 3.5)
                {
                    int dmg = Math.Max(1, (int)Math.Floor(Player.LandFallDistance - 3.0));
                    Health = Math.Max(0, Health - dmg);
                    HurtFlash = 1.0;
                    _regenCooldown = 4.0;
                    if (Health <= 0)
                    {
                        _audio.Play(Sfx.Death, 0.85f);
                        Health = 20;
                        TeleportToSpawn();
                        ShowToast("💀 摔落过重！已在出生点满血复活");
                    }
                    else
                    {
                        _audio.Play(Sfx.Hurt, 0.8f);
                    }
                }
            }
        }

        private StepSound GetCurrentGroundSound(out Color dustColor)
        {
            if (Player.GroundKind == HitKind.Block &&
                Player.GroundBlockIndex >= 0 && Player.GroundBlockIndex < World.BlockList.Count)
            {
                var bt = Blocks.All[World.BlockList[Player.GroundBlockIndex].Type];
                dustColor = bt.Top;
                return bt.Sound;
            }
            if (Player.GroundKind == HitKind.Ground)
            {
                dustColor = Blocks.All[0].Top;
                return StepSound.Grass;
            }
            dustColor = Color.FromArgb(145, 145, 145);
            return StepSound.Stone;
        }

        // ------------------------------------------------------------------ Voxel Raycast & Building
        private void UpdateTargetBlock()
        {
            HasTargetHit = false;
            if (World == null) return;

            if (World.Raycast(Player.Eye, Player.Forward, 5.2, out RayHit hit))
            {
                HasTargetHit = true;
                TargetHit = hit;
                if (hit.Kind == HitKind.Block && hit.BlockIndex >= 0 && hit.BlockIndex < World.BlockList.Count)
                {
                    TargetHighlightBoxMeters = World.BlockList[hit.BlockIndex].Box;
                }
                else
                {
                    // Preview snapped 1m cell where a placed block would land
                    var p = hit.Point + hit.Normal * 0.49;
                    double bx = Math.Floor(p.X), by = Math.Floor(p.Y), bz = Math.Floor(p.Z);
                    TargetHighlightBoxMeters = new BoundingBox(bx, by, bz, bx + 1.0, by + 1.0, bz + 1.0);
                }
            }
        }

        private void TriggerSwing()
        {
            _swingActive = true;
            _swingTime = 0;
        }

        private void OnLeftClick()
        {
            TriggerSwing();
            if (!HasTargetHit) return;

            if (TargetHit.Kind == HitKind.Block &&
                TargetHit.BlockIndex >= 0 && TargetHit.BlockIndex < World.BlockList.Count)
            {
                var pb = World.BlockList[TargetHit.BlockIndex];
                var bt = Blocks.All[pb.Type];
                Particles.BurstBlock(pb.Box, bt.Top, bt.Side, 28);
                _audio.Play(Sfx.Break, 0.72f, 0.95f + (float)(pb.Type * 0.015));

                if (GameDoc != null)
                    GameDoc.Objects.Delete(pb.Id, true);

                World.BlockList.RemoveAt(TargetHit.BlockIndex);
                World.RebuildDynamic();
                Shadows.InvalidateDynamicBlocks();
            }
            else
            {
                // Tapping Rhino geometry plays a subtle knock + small chip dust
                _audio.Play(Sfx.Step(StepSound.Stone), 0.18f, 1.2f);
                Particles.SpawnFootDust(TargetHit.Point, TargetHit.Normal, Color.FromArgb(160, 160, 160), 4);
            }
        }

        private void OnRightClick()
        {
            if (!HasTargetHit || GameDoc == null) return;

            Point3d placeProbe;
            if (TargetHit.Kind == HitKind.Block &&
                TargetHit.BlockIndex >= 0 && TargetHit.BlockIndex < World.BlockList.Count)
            {
                var c = World.BlockList[TargetHit.BlockIndex].Box.Center + TargetHit.Normal * 1.0;
                placeProbe = c;
            }
            else
            {
                placeProbe = TargetHit.Point + TargetHit.Normal * 0.49;
            }

            double bx = Math.Floor(placeProbe.X);
            double by = Math.Floor(placeProbe.Y);
            double bz = Math.Floor(placeProbe.Z);
            var blockBoxMeters = new BoundingBox(bx, by, bz, bx + 1.0, by + 1.0, bz + 1.0);

            // Prevent placing a block overlapping the player's own body
            var playerBox = new BoundingBox(
                Player.Pos.X - Player.Radius + 0.04,
                Player.Pos.Y - Player.Radius + 0.04,
                Player.Pos.Z + 0.02,
                Player.Pos.X + Player.Radius - 0.04,
                Player.Pos.Y + Player.Radius - 0.04,
                Player.Pos.Z + Player.Height - 0.04);
            if (BoxesOverlap(blockBoxMeters, playerBox))
                return;

            // Prevent duplicate block in exact same voxel
            for (int i = 0; i < World.BlockList.Count; i++)
            {
                if (World.BlockList[i].Box.Center.DistanceTo(blockBoxMeters.Center) < 0.2)
                    return;
            }

            TriggerSwing();
            var bt = Blocks.All[SelectedSlot];
            Guid id = AddRhinoBlockObject(GameDoc, blockBoxMeters, SelectedSlot, bt);
            if (id != Guid.Empty)
            {
                World.BlockList.Add(new PlacedBlock { Id = id, Type = SelectedSlot, Box = blockBoxMeters });
                World.RebuildDynamic();
                Shadows.InvalidateDynamicBlocks();
                _audio.Play(Sfx.Place, 0.55f, 0.95f + (float)(SelectedSlot * 0.015));
            }
        }

        private void OnMiddleClick()
        {
            if (HasTargetHit && TargetHit.Kind == HitKind.Block &&
                TargetHit.BlockIndex >= 0 && TargetHit.BlockIndex < World.BlockList.Count)
            {
                SelectedSlot = World.BlockList[TargetHit.BlockIndex].Type;
                PlayUiClick();
                ShowToast($"吸取方块: {Blocks.All[SelectedSlot].Name}", 1.4);
            }
        }

        private static bool BoxesOverlap(BoundingBox a, BoundingBox b)
        {
            return a.Min.X < b.Max.X && a.Max.X > b.Min.X &&
                   a.Min.Y < b.Max.Y && a.Max.Y > b.Min.Y &&
                   a.Min.Z < b.Max.Z && a.Max.Z > b.Min.Z;
        }

        private Guid AddRhinoBlockObject(RhinoDoc doc, BoundingBox boxMeters, int typeIndex, BlockType bt)
        {
            int layerIndex = EnsureBlockLayer(doc, bt);
            var docBox = new BoundingBox(boxMeters.Min * UnitsPerMeter, boxMeters.Max * UnitsPerMeter);

            // Build a vertex-colored & shaded box mesh so Grass has a green top and brown dirt sides!
            var c = docBox.GetCorners();
            var m = new Mesh();
            Color sideA = bt.Side;
            Color sideB = Color.FromArgb((int)(sideA.R * 0.88), (int)(sideA.G * 0.88), (int)(sideA.B * 0.88));
            Color bot = Color.FromArgb((int)(sideA.R * 0.72), (int)(sideA.G * 0.72), (int)(sideA.B * 0.72));

            AddColoredFace(m, c[4], c[5], c[6], c[7], bt.Top);
            AddColoredFace(m, c[0], c[3], c[2], c[1], bot);
            AddColoredFace(m, c[0], c[1], c[5], c[4], sideA);
            AddColoredFace(m, c[2], c[3], c[7], c[6], sideA);
            AddColoredFace(m, c[1], c[2], c[6], c[5], sideB);
            AddColoredFace(m, c[3], c[0], c[4], c[7], sideB);
            m.Normals.ComputeNormals();

            var attr = new ObjectAttributes
            {
                LayerIndex = layerIndex,
                ColorSource = ObjectColorSource.ColorFromLayer,
                MaterialSource = ObjectMaterialSource.MaterialFromLayer,
                Name = $"RhinoCraft_{bt.Key}"
            };
            attr.SetUserString(Blocks.UserStringKey, typeIndex.ToString(CultureInfo.InvariantCulture));
            return doc.Objects.AddMesh(m, attr);
        }

        private static void AddColoredFace(Mesh m, Point3d a, Point3d b, Point3d c, Point3d d, Color col)
        {
            int i = m.Vertices.Count;
            m.Vertices.Add(a); m.Vertices.Add(b); m.Vertices.Add(c); m.Vertices.Add(d);
            m.VertexColors.Add(col); m.VertexColors.Add(col); m.VertexColors.Add(col); m.VertexColors.Add(col);
            m.Faces.AddFace(i, i + 1, i + 2, i + 3);
        }

        private static int EnsureBlockLayer(RhinoDoc doc, BlockType bt)
        {
            int rootIdx = doc.Layers.FindByFullPath(Blocks.LayerRoot, -1);
            if (rootIdx < 0)
            {
                rootIdx = doc.Layers.Add(new Layer { Name = Blocks.LayerRoot, Color = Color.FromArgb(90, 160, 60) });
            }
            Guid rootId = doc.Layers[rootIdx].Id;

            string fullPath = $"{Blocks.LayerRoot}::{bt.Key}";
            int idx = doc.Layers.FindByFullPath(fullPath, -1);
            if (idx >= 0) return idx;

            var mat = new Material
            {
                Name = $"RC_{bt.Key}",
                DiffuseColor = bt.Top,
                Transparency = bt.Transparency,
                Shine = 0.05
            };
            int matIdx = doc.Materials.Add(mat);

            var child = new Layer
            {
                Name = bt.Key,
                ParentLayerId = rootId,
                Color = bt.Top,
                RenderMaterialIndex = matIdx
            };
            return doc.Layers.Add(child);
        }

        // ------------------------------------------------------------------ Viewport Camera
        private void UpdateViewportCamera(double dt)
        {
            if (GameView == null) return;
            var vp = GameView.ActiveViewport;
            if (vp == null) return;

            // Dynamic FOV (Minecraft sprint + flight FOV boost)
            double targetFov = Settings.Fov
                             + (Player.Sprinting ? 12.0 : 0.0)
                             + (Player.Flying ? 8.0 : 0.0);
            targetFov = Math.Max(40.0, Math.Min(115.0, targetFov));
            _currentFov += (targetFov - _currentFov) * (1.0 - Math.Exp(-dt * 9.0));
            double lens = 18.0 / Math.Tan(_currentFov * 0.5 * Math.PI / 180.0);

            var eyeM = Player.Eye;
            var fwd = Player.Forward;
            var right = Player.RightFlat;
            var worldUp = Vector3d.ZAxis;

            Point3d camM, targetM;
            Vector3d camUp = worldUp;

            if (Settings.CameraMode == 0)
            {
                // First-person with calm Minecraft figure-8 view bobbing synced to StrideLength
                double phase = Player.DistanceWalked * (2.0 * Math.PI / Player.StrideLength);
                double bobAmt = Player.WalkAmount;
                double bobSide = Math.Sin(phase * 0.5) * 0.038 * bobAmt;
                double bobVert = Math.Abs(Math.Cos(phase * 0.5)) * 0.040 * bobAmt;

                camM = eyeM + right * bobSide + worldUp * bobVert;
                targetM = camM + fwd * 4.0;

                // Subtle roll on hurt flash or strafing
                if (HurtFlash > 0.01)
                {
                    double tilt = Math.Sin(HurtFlash * Math.PI) * 0.12;
                    camUp = worldUp + right * tilt;
                    camUp.Unitize();
                }
            }
            else
            {
                // Third-person back (1) or front (2) with wall collision spring-arm!
                Vector3d boomDir = Settings.CameraMode == 1 ? -fwd : fwd;
                const double desiredDist = 3.8;
                double dist = desiredDist;
                if (World != null && World.Raycast(eyeM, boomDir, desiredDist + 0.25, out RayHit camHit))
                {
                    dist = Math.Max(0.35, camHit.T - 0.22);
                }
                camM = eyeM + boomDir * dist;
                targetM = eyeM + (Settings.CameraMode == 1 ? fwd * 2.0 : Vector3d.Zero);
            }

            if (!vp.IsPerspectiveProjection)
                vp.ChangeToPerspectiveProjection(true, lens);
            else
                vp.Camera35mmLensLength = lens;

            vp.SetCameraLocations(targetM * UnitsPerMeter, camM * UnitsPerMeter);
            vp.CameraUp = camUp;
        }
    }
}
