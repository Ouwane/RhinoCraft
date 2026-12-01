using System;
using System.Drawing;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.UI;

namespace RhinoCraft
{
    public sealed class RhinoCraftPlayCommand : Command
    {
        public override string EnglishName => "RhinoCraft";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GameManager.Instance?.StartGame(doc);
            return Result.Success;
        }
    }

    public sealed class RCPlayAliasCommand : Command
    {
        public override string EnglishName => "RCPlay";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GameManager.Instance?.StartGame(doc);
            return Result.Success;
        }
    }

    public sealed class RCStopCommand : Command
    {
        public override string EnglishName => "RCStop";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GameManager.Instance?.StopGame();
            return Result.Success;
        }
    }

    public sealed class RCSetSpawnCommand : Command
    {
        public override string EnglishName => "RCSetSpawn";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            var gm = GameManager.Instance;
            if (gm == null) return Result.Failure;
            return gm.PickSpawnInteractive(doc) ? Result.Success : Result.Cancel;
        }
    }

    public sealed class RCFullscreenCommand : Command
    {
        public override string EnglishName => "RCFullscreen";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GameManager.Instance?.ToggleFullscreen(doc);
            return Result.Success;
        }
    }

    public sealed class RCButtonsCommand : Command
    {
        public override string EnglishName => "RCButtons";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            RhinoCraft.Settings.ShowButtons = !RhinoCraft.Settings.ShowButtons;
            RhinoApp.WriteLine($"[RhinoCraft] 视窗左下角控制栏已{(RhinoCraft.Settings.ShowButtons ? "显示" : "隐藏")}。");
            doc?.Views.Redraw();
            return Result.Success;
        }
    }

    public sealed class RCSettingsCommand : Command
    {
        public override string EnglishName => "RCSettings";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            var dlg = new SettingsDialog();
            dlg.ShowModal(RhinoEtoApp.MainWindow);
            GameManager.Instance?.UpdateScales(doc);
            doc?.Views.Redraw();
            return Result.Success;
        }
    }

    /// <summary>
    /// Generates a complete playable test playground containing Brep stairs & ramps,
    /// a curved NURBS Surface bridge, a Mesh terrain hill, lookout tower, and Minecraft oak trees!
    /// </summary>
    public sealed class RCDemoSceneCommand : Command
    {
        public override string EnglishName => "RCDemoScene";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            var gm = GameManager.Instance;
            if (gm == null || doc == null) return Result.Failure;
            gm.UpdateScales(doc);
            double s = gm.UnitsPerMeter; // 1 meter in current document units

            int rootIdx = EnsureLayer(doc, "RhinoCraft_Demo", Color.FromArgb(110, 155, 95), Guid.Empty);
            Guid rootId = doc.Layers[rootIdx].Id;

            int stoneLayer = EnsureLayer(doc, "Demo_Brep_Stone", Color.FromArgb(165, 168, 174), rootId);
            int woodLayer = EnsureLayer(doc, "Demo_Brep_Stairs", Color.FromArgb(178, 138, 86), rootId);
            int surfLayer = EnsureLayer(doc, "Demo_NURBS_Bridge", Color.FromArgb(110, 175, 215), rootId);
            int meshLayer = EnsureLayer(doc, "Demo_Mesh_Hill", Color.FromArgb(106, 172, 68), rootId);
            int leafLayer = EnsureLayer(doc, "Demo_Trees", Color.FromArgb(72, 148, 52), rootId);

            // 1) Starting Stone Plaza (Brep: 14m x 14m x 0.5m)
            AddBoxBrep(doc, stoneLayer, -7 * s, -7 * s, 0, 7 * s, 7 * s, 0.5 * s);

            // 2) Straight Stairs (Brep: 12 steps, each 0.30m high x 0.65m deep -> rises from 0.5m to 4.1m)
            for (int i = 0; i < 12; i++)
            {
                double x0 = (7.0 + i * 0.65) * s;
                double x1 = (7.0 + (i + 1) * 0.65) * s;
                double z1 = (0.5 + (i + 1) * 0.30) * s;
                AddBoxBrep(doc, woodLayer, x0, -2.0 * s, 0, x1, 2.0 * s, z1);
            }

            // 3) East Upper Terrace (Brep at Z = 4.1m)
            AddBoxBrep(doc, stoneLayer, 14.8 * s, -5.0 * s, 3.6 * s, 23.0 * s, 5.0 * s, 4.1 * s);
            // Corner pillars on terrace
            AddBoxBrep(doc, woodLayer, 15.0 * s, -4.8 * s, 4.1 * s, 15.6 * s, -4.2 * s, 7.2 * s);
            AddBoxBrep(doc, woodLayer, 15.0 * s, 4.2 * s, 4.1 * s, 15.6 * s, 4.8 * s, 7.2 * s);
            AddBoxBrep(doc, woodLayer, 22.2 * s, -4.8 * s, 4.1 * s, 22.8 * s, -4.2 * s, 7.2 * s);
            AddBoxBrep(doc, woodLayer, 22.2 * s, 4.2 * s, 4.1 * s, 22.8 * s, 4.8 * s, 7.2 * s);
            AddBoxBrep(doc, woodLayer, 14.6 * s, -5.2 * s, 7.2 * s, 23.2 * s, 5.2 * s, 7.6 * s);

            // 4) Smooth Sloped Ramp (Brep wedge on West side: 24° slope up to Z = 3.5m)
            var rampPts = new[]
            {
                new Point3d(-7.0 * s, -2.2 * s, 0.5 * s),
                new Point3d(-14.5 * s, -2.2 * s, 3.5 * s),
                new Point3d(-14.5 * s, -2.2 * s, 0.0),
                new Point3d(-7.0 * s, -2.2 * s, 0.0),
                new Point3d(-7.0 * s, -2.2 * s, 0.5 * s)
            };
            var rampCrv = new PolylineCurve(rampPts);
            var rampExtr = Extrusion.Create(rampCrv, 4.4 * s, true);
            if (rampExtr != null)
            {
                // Extrusion.Create extrudes along curve plane normal; build via Brep loft for exact Y span
                var rampCrv2 = (PolylineCurve)rampCrv.Duplicate();
                rampCrv2.Translate(0, 4.4 * s, 0);
                var loft = Brep.CreateFromLoft(new Curve[] { rampCrv, rampCrv2 }, Point3d.Unset, Point3d.Unset, LoftType.Straight, false);
                if (loft != null && loft.Length > 0)
                {
                    var capped = loft[0].CapPlanarHoles(doc.ModelAbsoluteTolerance);
                    doc.Objects.AddBrep(capped ?? loft[0], new ObjectAttributes { LayerIndex = stoneLayer });
                }
            }
            // West platform at top of ramp (Z = 3.5m)
            AddBoxBrep(doc, stoneLayer, -20.5 * s, -4.5 * s, 3.0 * s, -14.5 * s, 4.5 * s, 3.5 * s);

            // 5) Curved NURBS Surface Arch Bridge (connects East Terrace Z=4.1m to North Hilltop Z=4.6m)
            var rail1 = Curve.CreateInterpolatedCurve(new[]
            {
                new Point3d(17.5 * s, 5.0 * s, 4.1 * s),
                new Point3d(15.5 * s, 11.5 * s, 5.8 * s),
                new Point3d(10.0 * s, 17.5 * s, 6.2 * s),
                new Point3d(3.5 * s, 20.5 * s, 4.6 * s)
            }, 3);
            var rail2 = Curve.CreateInterpolatedCurve(new[]
            {
                new Point3d(20.5 * s, 5.0 * s, 4.1 * s),
                new Point3d(18.5 * s, 12.5 * s, 5.8 * s),
                new Point3d(12.2 * s, 19.5 * s, 6.2 * s),
                new Point3d(3.5 * s, 23.5 * s, 4.6 * s)
            }, 3);
            var bridgeBreps = Brep.CreateFromLoft(new[] { rail1, rail2 }, Point3d.Unset, Point3d.Unset, LoftType.Normal, false);
            if (bridgeBreps != null && bridgeBreps.Length > 0)
            {
                // Add as pure untrimmed Surface so user can directly test walking on NURBS Surface!
                if (bridgeBreps[0].Faces.Count > 0)
                    doc.Objects.AddSurface(bridgeBreps[0].Faces[0].UnderlyingSurface(), new ObjectAttributes { LayerIndex = surfLayer });
                else
                    doc.Objects.AddBrep(bridgeBreps[0], new ObjectAttributes { LayerIndex = surfLayer });
            }

            // 6) Rolling Mesh Terrain Hill on the North side (pure Rhino Mesh, 28x28 grid)
            var hill = new Mesh();
            const int gn = 28;
            for (int iy = 0; iy <= gn; iy++)
            {
                for (int ix = 0; ix <= gn; ix++)
                {
                    double ux = (ix / (double)gn) * 26.0 - 13.0;     // -13..+13m
                    double uy = 11.0 + (iy / (double)gn) * 24.0;     // 11..35m
                    double d2 = (ux * ux + (uy - 22.0) * (uy - 22.0)) / 72.0;
                    double hz = 4.8 * Math.Exp(-d2) + 0.35 * Math.Sin(ux * 0.5) * Math.Cos(uy * 0.45);
                    if (hz < 0) hz = 0;
                    hill.Vertices.Add(ux * s, uy * s, hz * s);
                }
            }
            for (int iy = 0; iy < gn; iy++)
            {
                for (int ix = 0; ix < gn; ix++)
                {
                    int a = iy * (gn + 1) + ix;
                    hill.Faces.AddFace(a, a + 1, a + gn + 2, a + gn + 1);
                }
            }
            hill.Normals.ComputeNormals();
            doc.Objects.AddMesh(hill, new ObjectAttributes { LayerIndex = meshLayer });

            // 7) Blocky Minecraft Oak Trees around the scene
            AddMinecraftTree(doc, woodLayer, leafLayer, -4.5, 4.5, 0.5, s);
            AddMinecraftTree(doc, woodLayer, leafLayer, -18.0, 2.5, 3.5, s);
            AddMinecraftTree(doc, woodLayer, leafLayer, -5.5, 23.0, 3.3, s);

            // Set spawn point on center of starting plaza facing East stairs!
            gm.SetSpawnPoint(doc, new Point3d(0, 0, 0.5 * s), 0.0);

            doc.Views.ActiveView?.ActiveViewport.ZoomExtents();
            doc.Views.Redraw();
            RhinoApp.WriteLine("[RhinoCraft] 已生成跑酷测试场景（含 Brep 楼梯与斜坡、NURBS 曲面拱桥、Mesh 地形山丘）！点击左下角 [▶ 开始] 即可游玩！");
            return Result.Success;
        }

        private static int EnsureLayer(RhinoDoc doc, string name, Color color, Guid parentId)
        {
            string path = parentId == Guid.Empty ? name : $"{doc.Layers.FindId(parentId).Name}::{name}";
            int idx = doc.Layers.FindByFullPath(path, -1);
            if (idx >= 0) return idx;

            var mat = new Material { Name = name, DiffuseColor = color, Shine = 0.08 };
            int matIdx = doc.Materials.Add(mat);

            var layer = new Layer { Name = name, Color = color, RenderMaterialIndex = matIdx };
            if (parentId != Guid.Empty) layer.ParentLayerId = parentId;
            return doc.Layers.Add(layer);
        }

        private static void AddBoxBrep(RhinoDoc doc, int layerIndex, double x0, double y0, double z0, double x1, double y1, double z1)
        {
            var b = Brep.CreateFromBox(new BoundingBox(x0, y0, z0, x1, y1, z1));
            if (b != null)
                doc.Objects.AddBrep(b, new ObjectAttributes { LayerIndex = layerIndex });
        }

        private static void AddMinecraftTree(RhinoDoc doc, int trunkLayer, int leafLayer, double xm, double ym, double zm, double s)
        {
            // 1x1x4m oak trunk + two-tier blocky leaf crown
            AddBoxBrep(doc, trunkLayer, (xm - 0.4) * s, (ym - 0.4) * s, zm * s, (xm + 0.4) * s, (ym + 0.4) * s, (zm + 3.6) * s);
            AddBoxBrep(doc, leafLayer, (xm - 2.0) * s, (ym - 2.0) * s, (zm + 2.6) * s, (xm + 2.0) * s, (ym + 2.0) * s, (zm + 4.4) * s);
            AddBoxBrep(doc, leafLayer, (xm - 1.2) * s, (ym - 1.2) * s, (zm + 4.4) * s, (xm + 1.2) * s, (ym + 1.2) * s, (zm + 5.4) * s);
        }
    }

    /// <summary>Clean Eto.Forms settings dialog for RhinoCraft.</summary>
    internal sealed class SettingsDialog : Eto.Forms.Dialog
    {
        public SettingsDialog()
        {
            Title = "RhinoCraft 设置 (Minecraft 漫游与大文件加速)";
            ClientSize = new Eto.Drawing.Size(440, 470);
            Resizable = false;
            Padding = new Eto.Drawing.Padding(16);

            var numSens = new Eto.Forms.NumericStepper { Value = Settings.MouseSensitivity, MinValue = 0.02, MaxValue = 1.0, Increment = 0.02, DecimalPlaces = 2 };
            var numFov = new Eto.Forms.NumericStepper { Value = Settings.Fov, MinValue = 45, MaxValue = 105, Increment = 5, DecimalPlaces = 0 };
            var numScale = new Eto.Forms.NumericStepper { Value = Settings.PlayerScale, MinValue = 0.05, MaxValue = 100.0, Increment = 0.1, DecimalPlaces = 2 };
            var numDay = new Eto.Forms.NumericStepper { Value = Settings.DayMinutes, MinValue = 0.5, MaxValue = 120.0, Increment = 1.0, DecimalPlaces = 1 };
            var numVol = new Eto.Forms.NumericStepper { Value = Settings.Volume, MinValue = 0.0, MaxValue = 1.0, Increment = 0.1, DecimalPlaces = 2 };
            var numStepVol = new Eto.Forms.NumericStepper { Value = Settings.FootstepVolume, MinValue = 0.0, MaxValue = 1.5, Increment = 0.05, DecimalPlaces = 2 };
            var numDist = new Eto.Forms.NumericStepper { Value = Settings.RenderDistance, MinValue = 90, MaxValue = 650, Increment = 40, DecimalPlaces = 0 };
            var ddTurbo = new Eto.Forms.DropDown
            {
                Items = { "自动 (大模型自动开启 Turbo 极速直绘)", "强制开启 Turbo 极速直绘 (大型总图推荐)", "使用 Rhino 原生 SunLite 显示管线" },
                SelectedIndex = Math.Max(0, Math.Min(2, Settings.TurboModePref))
            };

            var chkSunLite = new Eto.Forms.CheckBox { Text = "自动切换为 SunLite SketchUp 模式 (缺失则自动新建)", Checked = Settings.UseSunLiteMode };
            var chkShadows = new Eto.Forms.CheckBox { Text = "开启内置分块轻量 GPU 实时阴影与大气雾效 (按 G 切换)", Checked = Settings.EnableLiteShadows };
            var chkMusic = new Eto.Forms.CheckBox { Text = "开启 Minecraft 风格钢琴环境音乐 (按 M 切换)", Checked = Settings.Music };
            var chkGround = new Eto.Forms.CheckBox { Text = "启用模型底部无限超平坦草地地面", Checked = Settings.VirtualGround };
            var chkSun = new Eto.Forms.CheckBox { Text = "同步驱动 Rhino 文档内置太阳方向 (默认关闭更流畅)", Checked = Settings.DriveDocSun };
            var chkButtons = new Eto.Forms.CheckBox { Text = "在视窗左下角显示快捷按钮栏", Checked = Settings.ShowButtons };

            var btnOk = new Eto.Forms.Button { Text = "保存设置" };
            var btnCancel = new Eto.Forms.Button { Text = "取消" };

            btnOk.Click += (_, __) =>
            {
                Settings.MouseSensitivity = numSens.Value;
                Settings.Fov = numFov.Value;
                Settings.PlayerScale = numScale.Value;
                Settings.DayMinutes = numDay.Value;
                Settings.Volume = numVol.Value;
                Settings.FootstepVolume = numStepVol.Value;
                Settings.RenderDistance = numDist.Value;
                Settings.TurboModePref = Math.Max(0, ddTurbo.SelectedIndex);
                Settings.UseSunLiteMode = chkSunLite.Checked == true;
                Settings.EnableLiteShadows = chkShadows.Checked == true;
                Settings.Music = chkMusic.Checked == true;
                Settings.VirtualGround = chkGround.Checked == true;
                Settings.DriveDocSun = chkSun.Checked == true;
                Settings.ShowButtons = chkButtons.Checked == true;
                GameManager.Instance?.EnsureAudioStarted();
                Close();
            };
            btnCancel.Click += (_, __) => Close();

            DefaultButton = btnOk;
            AbortButton = btnCancel;

            var grid = new Eto.Forms.DynamicLayout { DefaultSpacing = new Eto.Drawing.Size(8, 8) };
            grid.BeginVertical();
            grid.AddRow(new Eto.Forms.Label { Text = "鼠标灵敏度:" }, numSens);
            grid.AddRow(new Eto.Forms.Label { Text = "基础视野 FOV (°):" }, numFov);
            grid.AddRow(new Eto.Forms.Label { Text = "人物身高比例 (1.0=1.8m):" }, numScale);
            grid.AddRow(new Eto.Forms.Label { Text = "昼夜循环时长 (分钟):" }, numDay);
            grid.AddRow(new Eto.Forms.Label { Text = "主音量 (0~1):" }, numVol);
            grid.AddRow(new Eto.Forms.Label { Text = "脚步声独立音量 (0~1.5):" }, numStepVol);
            grid.AddRow(new Eto.Forms.Label { Text = "渲染与雾效视距 (m):" }, numDist);
            grid.AddRow(new Eto.Forms.Label { Text = "大文件加速模式 (F4):" }, ddTurbo);
            grid.EndVertical();

            grid.AddSeparateRow(chkSunLite);
            grid.AddSeparateRow(chkShadows);
            grid.AddSeparateRow(chkMusic);
            grid.AddSeparateRow(chkGround);
            grid.AddSeparateRow(chkSun);
            grid.AddSeparateRow(chkButtons);
            grid.AddSpace();
            grid.AddSeparateRow(null, btnCancel, btnOk);

            Content = grid;
        }
    }
}
