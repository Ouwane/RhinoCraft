using System;
using System.Drawing;
using Rhino;
using Rhino.Display;
using Rhino.Geometry;
using Rhino.UI;
using SDPoint = System.Drawing.Point;

namespace RhinoCraft
{
    internal enum HudButtonId
    {
        None = 0,
        SetSpawn,
        Start,
        Stop,
        Fullscreen,
        Help
    }

    /// <summary>
    /// DisplayConduit + MouseCallback that renders:
    ///  1) 3D game visuals (sky, sun/moon, clouds, virtual ground, Steve character, block highlight, particles, 1st-person hand, spawn beacon)
    ///  2) Interactive bottom-left viewport buttons (Set Spawn, Start/Resume, Stop, Fullscreen, Help)
    ///  3) Minecraft HUD (crosshair, hearts, 9-slot hotbar, toast notifications, F3 debug screen)
    /// </summary>
    internal sealed class ViewportOverlay : DisplayConduit
    {
        private struct ButtonSlot
        {
            public HudButtonId Id;
            public Rectangle Rect;
            public string Label;
            public Color BaseFill;
            public bool Enabled;
        }

        private readonly ButtonSlot[] _buttons = new ButtonSlot[5];
        private uint _buttonsViewportSerial;
        public HudButtonId HoveredButton = HudButtonId.None;
        public bool ShowHelp;
        public bool ShowDebug;   // F3

        protected override void CalculateBoundingBox(CalculateBoundingBoxEventArgs e)
        {
            var gm = GameManager.Instance;
            if (gm == null) return;

            if (gm.IsPlaying && gm.GameView != null && e.Viewport.ParentView?.RuntimeSerialNumber == gm.GameView.RuntimeSerialNumber)
            {
                double s = gm.UnitsPerMeter;
                var p = gm.Player.Pos * s;
                double ext = Math.Max(180.0, Settings.RenderDistance + 40.0) * s;
                e.IncludeBoundingBox(new BoundingBox(
                    p.X - ext, p.Y - ext, p.Z - ext,
                    p.X + ext, p.Y + ext, p.Z + ext));
            }
            else if (gm.HasCustomSpawn)
            {
                var sp = gm.SpawnDocPoint;
                double r = 3.0 * gm.UnitsPerMeter;
                e.IncludeBoundingBox(new BoundingBox(sp.X - r, sp.Y - r, sp.Z - r, sp.X + r, sp.Y + r, sp.Z + r * 2));
            }
        }

        protected override void PreDrawObjects(DrawEventArgs e)
        {
            var gm = GameManager.Instance;
            if (gm == null || !gm.IsPlaying) return;
            if (gm.GameView == null || e.Viewport.ParentView?.RuntimeSerialNumber != gm.GameView.RuntimeSerialNumber)
                return;

            var camMeters = e.Viewport.CameraLocation * gm.MetersPerUnit;
            gm.Sky.DrawSkyAndGround(e.Display, camMeters, gm.UnitsPerMeter, gm.World);
        }

        protected override void PostDrawObjects(DrawEventArgs e)
        {
            var gm = GameManager.Instance;
            if (gm == null) return;

            if (!gm.IsPlaying)
            {
                if (gm.HasCustomSpawn)
                    DrawSpawnMarker(e.Display, gm.SpawnDocPoint, gm.SpawnYaw, gm.UnitsPerMeter);
                return;
            }

            if (gm.GameView == null || e.Viewport.ParentView?.RuntimeSerialNumber != gm.GameView.RuntimeSerialNumber)
                return;

            double s = gm.UnitsPerMeter;

            if (gm.Shadows.ActiveTurboMode)
            {
                // Turbo Direct-VBO Mode: render scene chunks + shadows into color & depth buffer FIRST
                gm.Shadows.Render(e.Display, e.Viewport, gm.World, gm.Player, gm.Sky, gm.UnitsPerMeter, gm.MetersPerUnit);
                if (Settings.CameraMode != 0) DrawSteve(e.Display, gm, s);
            }
            else
            {
                // Native SunLite SketchUp Mode: draw Steve first so deferred shadow pass shades Steve too
                if (Settings.CameraMode != 0) DrawSteve(e.Display, gm, s);
                gm.Shadows.Render(e.Display, e.Viewport, gm.World, gm.Player, gm.Sky, gm.UnitsPerMeter, gm.MetersPerUnit);
            }

            // 3) Luminous 3D blocky clouds (depth-tested against buildings, unaffected by ground shadow)
            var camMeters = e.Viewport.CameraLocation * gm.MetersPerUnit;
            gm.Sky.DrawClouds(e.Display, camMeters, s, gm.World);

            // 3.5) Translucent architectural glass & glass blocks (drawn AFTER sky, opaque world, Steve & clouds so everything outside is visible through windows!)
            if (gm.Shadows.ActiveTurboMode)
            {
                gm.Shadows.RenderGlassPass(e.Display);
            }

            // 4) Target voxel selection wireframe & particles & debug spawn beacon
            if (gm.HasTargetHit)
            {
                var boxDoc = new BoundingBox(gm.TargetHighlightBoxMeters.Min * s, gm.TargetHighlightBoxMeters.Max * s);
                boxDoc.Inflate(0.004 * s);
                e.Display.DrawBox(boxDoc, Color.FromArgb(210, 15, 15, 15), 2);
            }

            gm.Particles.Draw(e.Display, s);

            if (gm.HasCustomSpawn && gm.ShowDebug)
            {
                DrawSpawnMarker(e.Display, gm.SpawnDocPoint, gm.SpawnYaw, s);
            }
        }

        protected override void DrawForeground(DrawEventArgs e)
        {
            var gm = GameManager.Instance;
            if (gm == null || !gm.IsPlaying) return;
            if (gm.GameView == null || e.Viewport.ParentView?.RuntimeSerialNumber != gm.GameView.RuntimeSerialNumber)
                return;

            // First-person hand / held block in bottom-right
            if (Settings.CameraMode == 0)
            {
                var pl = gm.Player;
                var held = Blocks.All[gm.SelectedSlot];
                FirstPersonHand.Draw(
                    e.Display, e.Viewport, held,
                    pl.DistanceWalked * 3.6, pl.WalkAmount,
                    gm.SwingProgress, gm.UnitsPerMeter);
            }
        }

        protected override void DrawOverlay(DrawEventArgs e)
        {
            var gm = GameManager.Instance;
            if (gm == null) return;

            var activeView = e.RhinoDoc?.Views.ActiveView;
            bool isTargetView = gm.IsPlaying
                ? (gm.GameView != null && e.Viewport.ParentView?.RuntimeSerialNumber == gm.GameView.RuntimeSerialNumber)
                : (activeView != null && e.Viewport.ParentView?.RuntimeSerialNumber == activeView.RuntimeSerialNumber && e.Viewport.Id == activeView.ActiveViewportID);

            if (!isTargetView) return;

            int vw = e.Viewport.Size.Width;
            int vh = e.Viewport.Size.Height;
            if (vw < 120 || vh < 80) return;

            var dp = e.Display;

            if (gm.IsPlaying)
            {
                DrawGameHud(dp, vw, vh, gm);
            }

            if (Settings.ShowButtons && (!gm.IsPlaying || !gm.IsMouseCaptured || vw >= 400))
            {
                LayoutAndDrawBottomLeftButtons(dp, e.Viewport, vw, vh, gm);
            }

            if (ShowHelp)
            {
                DrawHelpCard(dp, vw, vh, gm);
            }
        }

        private static void DrawSteve(DisplayPipeline dp, GameManager gm, double s)
        {
            var pl = gm.Player;
            var pose = new CharacterModel.Pose
            {
                Feet = pl.Pos,
                BodyYaw = pl.BodyYaw,
                HeadYaw = pl.Yaw,
                HeadPitch = pl.Pitch,
                LimbPhase = pl.DistanceWalked * 1.9,
                LimbAmp = pl.WalkAmount,
                ArmSwing = gm.SwingProgress,
                Sneaking = pl.Sneaking,
                Transparency = 0.0
            };
            CharacterModel.Draw(dp, pose, s);
        }

        private static void DrawSpawnMarker(DisplayPipeline dp, Point3d pt, double yaw, double unitsPerMeter)
        {
            double s = unitsPerMeter * Settings.PlayerScale;
            double h = 1.8 * s;
            double r = 0.35 * s;
            Color col = Color.FromArgb(80, 235, 120);
            Color glow = Color.FromArgb(255, 230, 80);

            // Base ring + vertical pillar + facing arrow
            var circle = new Circle(new Plane(pt + Vector3d.ZAxis * (0.03 * s), Vector3d.ZAxis), r);
            dp.DrawCircle(circle, col, 2);
            dp.DrawLine(pt, pt + Vector3d.ZAxis * h, glow, 2);

            Vector3d fwd = new Vector3d(Math.Cos(yaw), Math.Sin(yaw), 0);
            dp.DrawLineArrow(new Line(pt + Vector3d.ZAxis * (0.9 * s), pt + Vector3d.ZAxis * (0.9 * s) + fwd * (0.85 * s)), col, 2, 0.22 * s);
            dp.DrawDot(pt + Vector3d.ZAxis * (h + 0.25 * s), "SPAWN 起点", Color.FromArgb(46, 160, 67), Color.White);
        }

        private void LayoutAndDrawBottomLeftButtons(DisplayPipeline dp, RhinoViewport vp, int vw, int vh, GameManager gm)
        {
            _buttonsViewportSerial = vp.ParentView != null ? vp.ParentView.RuntimeSerialNumber : 0;

            int marginX = 14;
            int marginBottom = 14;
            int btnH = 30;
            int gap = 6;
            int y = vh - marginBottom - btnH;
            int x = marginX;

            bool playing = gm.IsPlaying;
            bool paused = playing && !gm.IsMouseCaptured;
            bool fs = gm.Fullscreen.IsFullscreen;

            // Define buttons left-to-right in bottom-left corner
            SetSlot(0, HudButtonId.SetSpawn, ref x, y, 78, btnH, gap,
                gm.HasCustomSpawn ? "设起点*" : "设起点",
                Color.FromArgb(215, 68, 92, 124), enabled: !playing || paused);

            SetSlot(1, HudButtonId.Start, ref x, y, 82, btnH, gap,
                !playing ? "▶ 开始" : (paused ? "▶ 继续" : "● 游玩中"),
                !playing || paused ? Color.FromArgb(225, 56, 142, 60) : Color.FromArgb(180, 46, 98, 52),
                enabled: !playing || paused);

            SetSlot(2, HudButtonId.Stop, ref x, y, 72, btnH, gap,
                "■ 结束",
                playing ? Color.FromArgb(225, 178, 52, 48) : Color.FromArgb(145, 80, 80, 80),
                enabled: playing);

            SetSlot(3, HudButtonId.Fullscreen, ref x, y, fs ? 92 : 76, btnH, gap,
                fs ? "❐ 退出全屏" : "⛶ 全屏",
                fs ? Color.FromArgb(220, 148, 98, 36) : Color.FromArgb(215, 74, 78, 88),
                enabled: true);

            SetSlot(4, HudButtonId.Help, ref x, y, 32, btnH, gap,
                "?",
                ShowHelp ? Color.FromArgb(225, 90, 130, 195) : Color.FromArgb(205, 68, 72, 80),
                enabled: true);

            // Subtle backing bar behind the bottom-left button strip
            int totalW = _buttons[4].Rect.Right - marginX + 12;
            var barRect = new Rectangle(marginX - 6, y - 5, totalW, btnH + 10);
            dp.Draw2dRectangle(barRect, Color.FromArgb(150, 20, 20, 24), 1, Color.FromArgb(135, 22, 24, 28));

            for (int i = 0; i < _buttons.Length; i++)
            {
                var b = _buttons[i];
                bool hov = b.Enabled && HoveredButton == b.Id;
                Color fill = b.BaseFill;
                if (hov)
                {
                    fill = Color.FromArgb(245,
                        Math.Min(255, fill.R + 34),
                        Math.Min(255, fill.G + 34),
                        Math.Min(255, fill.B + 34));
                }
                Color border = hov ? Color.FromArgb(255, 255, 245, 165)
                             : b.Enabled ? Color.FromArgb(220, 210, 215, 222)
                             : Color.FromArgb(120, 120, 120, 120);
                Color textCol = b.Enabled ? (hov ? Color.FromArgb(255, 255, 248, 180) : Color.White)
                                          : Color.FromArgb(155, 175, 175, 175);

                // Minecraft beveled button look
                dp.Draw2dRectangle(b.Rect, border, hov ? 2 : 1, fill);
                // Top inner highlight line
                dp.Draw2dLine(
                    new SDPoint(b.Rect.Left + 2, b.Rect.Top + 2),
                    new SDPoint(b.Rect.Right - 2, b.Rect.Top + 2),
                    Color.FromArgb(75, 255, 255, 255), 1f);

                var center = new Point2d(b.Rect.Left + b.Rect.Width * 0.5, b.Rect.Top + b.Rect.Height * 0.5);
                // Shadow + crisp text
                dp.Draw2dText(b.Label, Color.FromArgb(180, 0, 0, 0), new Point2d(center.X + 1, center.Y + 1), true, 13, "Microsoft YaHei UI");
                dp.Draw2dText(b.Label, textCol, center, true, 13, "Microsoft YaHei UI");
            }
        }

        private void SetSlot(int idx, HudButtonId id, ref int x, int y, int w, int h, int gap, string label, Color fill, bool enabled)
        {
            _buttons[idx] = new ButtonSlot
            {
                Id = id,
                Rect = new Rectangle(x, y, w, h),
                Label = label,
                BaseFill = fill,
                Enabled = enabled
            };
            x += w + gap;
        }

        public HudButtonId HitTest(RhinoView view, SDPoint clientPt)
        {
            if (!Settings.ShowButtons || view == null || view.RuntimeSerialNumber != _buttonsViewportSerial)
                return HudButtonId.None;
            for (int i = 0; i < _buttons.Length; i++)
            {
                if (_buttons[i].Enabled && _buttons[i].Rect.Contains(clientPt))
                    return _buttons[i].Id;
            }
            return HudButtonId.None;
        }

        private void DrawGameHud(DisplayPipeline dp, int vw, int vh, GameManager gm)
        {
            int cx = vw / 2;
            int cy = vh / 2;

            // Hurt flash vignette
            if (gm.HurtFlash > 0.01)
            {
                int a = (int)(Math.Min(1.0, gm.HurtFlash) * 95);
                dp.Draw2dRectangle(new Rectangle(0, 0, vw, vh), Color.FromArgb(a * 2, 220, 30, 30), 6, Color.FromArgb(a, 190, 20, 20));
            }

            // Crosshair (in 1st person or 3rd person back)
            if (gm.IsMouseCaptured && Settings.CameraMode != 2)
            {
                const int s = 9;
                dp.Draw2dLine(new SDPoint(cx - s, cy + 1), new SDPoint(cx + s + 1, cy + 1), Color.FromArgb(150, 0, 0, 0), 2f);
                dp.Draw2dLine(new SDPoint(cx + 1, cy - s), new SDPoint(cx + 1, cy + s + 1), Color.FromArgb(150, 0, 0, 0), 2f);
                dp.Draw2dLine(new SDPoint(cx - s, cy), new SDPoint(cx + s, cy), Color.FromArgb(235, 250, 250, 250), 2f);
                dp.Draw2dLine(new SDPoint(cx, cy - s), new SDPoint(cx, cy + s), Color.FromArgb(235, 250, 250, 250), 2f);
            }

            // 9-Slot Minecraft Hotbar at bottom-center (only when viewport is wide enough not to collide with left buttons)
            int slotSize = 36;
            int pad = 3;
            int hotbarW = 9 * slotSize + 8 * pad + 8;
            int hotbarX = Math.Max(Settings.ShowButtons ? 390 : 12, cx - hotbarW / 2);
            if (hotbarX + hotbarW < vw - 12)
            {
                int hotbarY = vh - slotSize - 14;
                dp.Draw2dRectangle(new Rectangle(hotbarX, hotbarY - 4, hotbarW, slotSize + 8),
                    Color.FromArgb(215, 30, 30, 34), 2, Color.FromArgb(175, 24, 24, 28));

                for (int i = 0; i < 9; i++)
                {
                    int sx = hotbarX + 4 + i * (slotSize + pad);
                    bool sel = i == gm.SelectedSlot;
                    var r = new Rectangle(sx, hotbarY, slotSize, slotSize);
                    dp.Draw2dRectangle(r,
                        sel ? Color.White : Color.FromArgb(170, 115, 115, 122),
                        sel ? 3 : 1,
                        Color.FromArgb(165, 58, 58, 64));

                    // Mini isometric-style two-tone block icon inside slot
                    var blk = Blocks.All[i];
                    var topRect = new Rectangle(sx + 7, hotbarY + 6, slotSize - 14, 9);
                    var sideRect = new Rectangle(sx + 7, hotbarY + 15, slotSize - 14, slotSize - 21);
                    dp.Draw2dRectangle(topRect, Color.FromArgb(120, 0, 0, 0), 1, blk.Top);
                    dp.Draw2dRectangle(sideRect, Color.FromArgb(120, 0, 0, 0), 1, blk.Side);

                    dp.Draw2dText((i + 1).ToString(), Color.FromArgb(210, 230, 230, 230),
                        new Point2d(sx + 7, hotbarY + 8), true, 10, "Consolas");
                }

                // Hearts bar above left side of hotbar
                int heartsY = hotbarY - 20;
                for (int h = 0; h < 10; h++)
                {
                    int hx = hotbarX + 6 + h * 15;
                    int hp = gm.Health; // 0..20
                    Color hc = hp >= (h + 1) * 2 ? Color.FromArgb(235, 42, 42)
                             : hp == h * 2 + 1 ? Color.FromArgb(240, 120, 95)
                             : Color.FromArgb(65, 40, 40);
                    dp.Draw2dRectangle(new Rectangle(hx, heartsY, 11, 11), Color.FromArgb(210, 20, 10, 10), 1, hc);
                    if (hp > h * 2)
                        dp.Draw2dRectangle(new Rectangle(hx + 2, heartsY + 2, 3, 3), Color.Transparent, 0, Color.FromArgb(190, 255, 200, 200));
                }

                // State badges above right side of hotbar
                string modeTag = gm.Player.Flying ? "🕊 飞行模式"
                               : gm.Player.Sprinting ? "⚡ 疾跑"
                               : gm.Player.Sneaking ? "👣 潜行"
                               : "🚶 行走";
                string camTag = Settings.CameraMode == 0 ? "1P" : (Settings.CameraMode == 1 ? "3P背" : "3P正");
                string rightStatus = $"{modeTag} [{camTag}] · {Blocks.All[gm.SelectedSlot].Name}";
                DrawShadowText(dp, rightStatus, new Point2d(hotbarX + hotbarW - 4, heartsY + 6), false, 12, Color.FromArgb(245, 255, 248, 210), rightAlign: true);
            }

            // Toast notification banner (center-above hotbar)
            if (!string.IsNullOrEmpty(gm.ToastMessage) && gm.ToastTimer > 0)
            {
                int alpha = (int)(Math.Min(1.0, gm.ToastTimer * 1.5) * 255);
                DrawShadowText(dp, gm.ToastMessage, new Point2d(cx, vh - 86), true, 14, Color.FromArgb(alpha, 255, 245, 150));
            }

            // Top-right compact shortcut hint bar
            string topHint = "WASD移动 | Space跳(双击飞) | F4极速模式 | F5视角 | F11全屏 | G光影 | PgUp/Dn视距 | F3调试 | ESC释放鼠标";
            DrawShadowText(dp, topHint, new Point2d(cx, 16), true, 11, Color.FromArgb(200, 235, 240, 248));

            // Paused banner when ESC unlocked mouse
            if (!gm.IsMouseCaptured)
            {
                var box = new Rectangle(cx - 210, cy - 42, 420, 74);
                dp.Draw2dRectangle(box, Color.FromArgb(220, 255, 235, 140), 2, Color.FromArgb(205, 20, 24, 30));
                DrawShadowText(dp, "游戏已暂停（鼠标已释放）", new Point2d(cx, cy - 16), true, 16, Color.White);
                DrawShadowText(dp, "点击视窗空白处继续游玩 · 或点击左下角 [■ 结束] 退出", new Point2d(cx, cy + 12), true, 12, Color.FromArgb(220, 200, 230, 255));
            }

            // F3 Minecraft Debug Screen
            if (ShowDebug)
            {
                DrawDebugOverlay(dp, gm);
            }
        }

        private static void DrawDebugOverlay(DisplayPipeline dp, GameManager gm)
        {
            var p = gm.Player;
            var docPt = p.Pos * gm.UnitsPerMeter;
            string pipeName = gm.Shadows.ActiveTurboMode ? "⚡Turbo极速直绘VBO" : "SunLite原生混合";
            string[] lines =
            {
                $"RhinoCraft 1.2  ({gm.Fps:0} fps)  |  GPU: {gm.Shadows.GpuName}",
                $"渲染管线: {pipeName} (F4切换)  |  光影={(Settings.EnableLiteShadows ? "开" : "关")} (G)  |  视距={Settings.RenderDistance:0}m (PgUp/Dn)",
                $"巨型场景统计: 对象={gm.World?.SourceObjectCount ?? 0:N0} | 三角面={gm.World?.TriangleCount ?? 0:N0} | 分块驻留={gm.Shadows.ResidentChunks}/{gm.Shadows.TotalChunks} | 批次={gm.Shadows.LastDrawCalls}",
                $"XYZ (米): {p.Pos.X:0.00} / {p.Pos.Y:0.00} / {p.Pos.Z:0.00} m  |  速度={p.HorizontalSpeed:0.00} m/s  |  地面={p.OnGround}  飞行={p.Flying}",
                $"时间: {gm.Sky.PhaseLabel} ({gm.Sky.TimeOfDay:0.00})  |  构建耗时: {gm.World?.BuildTimeMs ?? 0:0} ms ({Environment.ProcessorCount}核并行)"
            };
            dp.Draw2dRectangle(new Rectangle(10, 34, 620, lines.Length * 19 + 12),
                Color.FromArgb(140, 80, 80, 90), 1, Color.FromArgb(155, 18, 20, 24));
            for (int i = 0; i < lines.Length; i++)
            {
                dp.Draw2dText(lines[i], Color.FromArgb(240, 230, 240, 250), new Point2d(18, 42 + i * 19), false, 12, "Consolas");
            }
        }

        private static void DrawHelpCard(DisplayPipeline dp, int vw, int vh, GameManager gm)
        {
            int w = 400, h = 290;
            int x = 14, y = Math.Max(36, vh - 54 - h);
            dp.Draw2dRectangle(new Rectangle(x, y, w, h), Color.FromArgb(230, 210, 220, 235), 2, Color.FromArgb(228, 22, 26, 32));
            DrawShadowText(dp, "⛏ RhinoCraft 操作指南 (Minecraft 漫游模式)", new Point2d(x + 14, y + 14), false, 14, Color.FromArgb(255, 130, 235, 140));

            string[] items =
            {
                "• 左下角 [设起点] : 在 Brep/网格/曲面上点选出生点",
                "• 左下角 [▶ 开始] / [■ 结束] : 进入或退出游玩",
                "• 左下角 [⛶ 全屏] 或 F11 : 无边框全屏视窗切换",
                "• W A S D : 前后左右行走   |  鼠标 : 环顾四周",
                "• Ctrl + W 或 双击 W : 疾跑 (视野动态拉宽 + 扬尘)",
                "• Space : 跳跃 (最高 1.25m) |  双击 Space : 创造飞行",
                "• Shift : 潜行防跌落 (飞行时为下降)",
                "• F5 : 切换 第一人称 / 第三人称背视 / 第三人称正视",
                "• 左键 / 右键 : 敲击破坏方块 / 放置 1~9 号栏位方块",
                "• 滚轮 或 1~9 : 切换方块   |  R : 回到起点",
                "• [ / ] 或 T : 调节日出/正午/黄昏/夜晚天空光影",
                "• M : 开关背景钢琴曲       |  F3 : 调试信息  |  ESC : 释放鼠标",
                "• 输入命令 RCDemoScene 可一键生成测试跑酷乐园！"
            };
            for (int i = 0; i < items.Length; i++)
            {
                dp.Draw2dText(items[i], Color.FromArgb(240, 235, 238, 245), new Point2d(x + 14, y + 40 + i * 18), false, 12, "Microsoft YaHei UI");
            }
        }

        private static void DrawShadowText(DisplayPipeline dp, string text, Point2d pt, bool center, int height, Color col, bool rightAlign = false)
        {
            Point2d drawPt = pt;
            if (rightAlign)
            {
                var rect = dp.Measure2dText(text, pt, false, 0, height, "Microsoft YaHei UI");
                drawPt = new Point2d(pt.X - rect.Width, pt.Y - height * 0.5);
                center = false;
            }
            dp.Draw2dText(text, Color.FromArgb(col.A * 3 / 4, 0, 0, 0), new Point2d(drawPt.X + 1, drawPt.Y + 1), center, height, "Microsoft YaHei UI");
            dp.Draw2dText(text, col, drawPt, center, height, "Microsoft YaHei UI");
        }
    }

    /// <summary>
    /// Intercepts mouse hover & clicks on the bottom-left viewport buttons (and click-to-resume when paused).
    /// </summary>
    internal sealed class OverlayMouseCallback : MouseCallback
    {
        protected override void OnMouseMove(MouseCallbackEventArgs e)
        {
            var gm = GameManager.Instance;
            if (gm == null || gm.IsMouseCaptured || e.View == null) return;

            var hit = gm.Overlay.HitTest(e.View, e.ViewportPoint);
            if (hit != gm.Overlay.HoveredButton)
            {
                gm.Overlay.HoveredButton = hit;
                e.View.Redraw();
            }
        }

        protected override void OnMouseDown(MouseCallbackEventArgs e)
        {
            var gm = GameManager.Instance;
            if (gm == null || e.View == null) return;
            if (e.MouseButton != MouseButton.Left)
                return;

            // When mouse is not captured, check bottom-left HUD buttons first
            if (!gm.IsMouseCaptured)
            {
                var hit = gm.Overlay.HitTest(e.View, e.ViewportPoint);
                if (hit != HudButtonId.None)
                {
                    e.Cancel = true;
                    gm.PlayUiClick();
                    var targetView = e.View;
                    RhinoApp.InvokeOnUiThread((Action)(() => gm.HandleHudButton(hit, targetView)));
                    return;
                }

                // If currently in play mode (paused via ESC) and user clicks inside game viewport -> resume mouse capture!
                if (gm.IsPlaying && gm.GameView != null && e.View.RuntimeSerialNumber == gm.GameView.RuntimeSerialNumber)
                {
                    e.Cancel = true;
                    RhinoApp.InvokeOnUiThread((Action)(() => gm.CaptureMouse(true)));
                }
            }
        }

        protected override void OnMouseUp(MouseCallbackEventArgs e)
        {
            var gm = GameManager.Instance;
            if (gm == null || gm.IsMouseCaptured || e.View == null) return;
            if (gm.Overlay.HitTest(e.View, e.ViewportPoint) != HudButtonId.None)
            {
                e.Cancel = true;
            }
        }
    }
}
