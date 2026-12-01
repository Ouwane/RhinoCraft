using System;
using System.Drawing;
using Rhino;
using Rhino.Display;
using Rhino.Geometry;

namespace RhinoCraft
{
    /// <summary>
    /// Minecraft-style day/night cycle, sky dome, blocky sun & moon, stars, 3D drifting clouds,
    /// superflat checkerboard ground, and Rhino document Sun/Skylight synchronization.
    /// </summary>
    internal sealed class SkyAndLight
    {
        /// <summary>0.0 = sunrise, 0.25 = noon, 0.5 = sunset, 0.75 = midnight.</summary>
        public double TimeOfDay = 0.12;   // pleasant morning light by default
        public double CloudOffset;

        // Cached unit sky dome (radius = 1, centered at origin)
        private Mesh _unitDome;
        private Point3d[] _domeDirs;
        private Point3d[] _starDirs;
        private float[] _starSizes;

        // Cloud pattern (boolean grid)
        private const int CloudGrid = 28;
        private bool[,] _cloudCells;
        private Mesh _unitCloudMesh;

        // Ground patch mesh
        private Mesh _groundMesh;
        private int _lastGroundCellX = int.MinValue, _lastGroundCellY = int.MinValue;
        private double _lastGroundZ = double.NaN;
        private double _lastGroundDayFactor = -1;

        // Saved Rhino sun/skylight state so we restore user's document untouched
        private bool _savedSunValid;
        private bool _origSunEnabled, _origSunManual, _origSkylightOn;
        private Vector3d _origSunVector;
        private double _origSunIntensity, _origSkylightShadow;
        private Vector3d _lastAppliedSunDir = Vector3d.Unset;

        public SkyAndLight()
        {
            BuildGeometry();
        }

        private void BuildGeometry()
        {
            // 1. Unit sky sphere (24 azimuth x 12 elevation bands)
            const int nAz = 24, nEl = 12;
            _unitDome = new Mesh();
            for (int ie = 0; ie <= nEl; ie++)
            {
                double phi = -Math.PI * 0.45 + (Math.PI * 0.95) * (ie / (double)nEl);
                double cp = Math.Cos(phi), sp = Math.Sin(phi);
                for (int ia = 0; ia <= nAz; ia++)
                {
                    double th = 2 * Math.PI * (ia / (double)nAz);
                    var v = new Point3d(cp * Math.Cos(th), cp * Math.Sin(th), sp);
                    _unitDome.Vertices.Add(v);
                    _unitDome.VertexColors.Add(Color.SkyBlue);
                }
            }
            int stride = nAz + 1;
            for (int ie = 0; ie < nEl; ie++)
            {
                for (int ia = 0; ia < nAz; ia++)
                {
                    int a = ie * stride + ia;
                    int b = a + 1;
                    int c = a + stride + 1;
                    int d = a + stride;
                    // inward-facing + double-sided friendly
                    _unitDome.Faces.AddFace(a, d, c, b);
                }
            }
            _domeDirs = new Point3d[_unitDome.Vertices.Count];
            for (int i = 0; i < _domeDirs.Length; i++) _domeDirs[i] = _unitDome.Vertices[i];

            // 2. Stars
            var rng = new Random(777);
            const int starCount = 180;
            _starDirs = new Point3d[starCount];
            _starSizes = new float[starCount];
            for (int i = 0; i < starCount; i++)
            {
                double u = rng.NextDouble() * 2 * Math.PI;
                double z = 0.05 + rng.NextDouble() * 0.94;
                double r = Math.Sqrt(Math.Max(0, 1 - z * z));
                _starDirs[i] = new Point3d(r * Math.Cos(u), r * Math.Sin(u), z);
                _starSizes[i] = rng.NextDouble() < 0.22 ? 3.2f : 2.0f;
            }

            // 3. Blocky Minecraft cloud layer (unit 1m cell coordinates, scaled at draw time)
            _cloudCells = new bool[CloudGrid, CloudGrid];
            for (int x = 0; x < CloudGrid; x++)
            {
                for (int y = 0; y < CloudGrid; y++)
                {
                    double n = Math.Sin(x * 0.55 + 1.1) * Math.Cos(y * 0.48 - 0.7)
                             + 0.5 * Math.Sin((x + y) * 0.37);
                    _cloudCells[x, y] = n > 0.42;
                }
            }
            _unitCloudMesh = new Mesh();
            const double cw = 14.0, ch = 3.2;   // each cloud voxel = 14m x 14m x 3.2m
            double half = CloudGrid * cw * 0.5;
            for (int x = 0; x < CloudGrid; x++)
            {
                for (int y = 0; y < CloudGrid; y++)
                {
                    if (!_cloudCells[x, y]) continue;
                    var bb = new BoundingBox(
                        x * cw - half, y * cw - half, 0,
                        (x + 1) * cw - half, (y + 1) * cw - half, ch);
                    var bm = Mesh.CreateFromBox(bb, 1, 1, 1);
                    if (bm != null) _unitCloudMesh.Append(bm);
                }
            }
            _unitCloudMesh.Normals.ComputeNormals();
        }

        public Vector3d SunDirection
        {
            get
            {
                double angle = TimeOfDay * 2.0 * Math.PI;  // 0 = east horizon, pi/2 = zenith, pi = west
                // Slight tilt on Y so shadows aren't purely axis-aligned (looks much better on boxy architecture!)
                var d = new Vector3d(Math.Cos(angle), 0.28, Math.Sin(angle));
                d.Unitize();
                return d;
            }
        }

        /// <summary>0 = deep night, 1 = bright day.</summary>
        public double DayFactor
        {
            get
            {
                double s = SunDirection.Z;
                return Clamp01((s + 0.16) / 0.48);
            }
        }

        public string PhaseLabel
        {
            get
            {
                double t = ((TimeOfDay % 1.0) + 1.0) % 1.0;
                if (t < 0.08 || t >= 0.94) return "日出 Sunrise";
                if (t < 0.42) return "白天 Day";
                if (t < 0.56) return "黄昏 Sunset";
                return "夜晚 Night";
            }
        }

        public void Update(double dt, RhinoDoc doc)
        {
            double dayMins = Math.Max(0.5, Settings.DayMinutes);
            TimeOfDay = (TimeOfDay + dt / (dayMins * 60.0)) % 1.0;
            CloudOffset = (CloudOffset + dt * 1.8) % (CloudGrid * 14.0);

            if (doc != null && Settings.DriveDocSun)
                ApplySunToDoc(doc);
        }

        public void SaveDocLighting(RhinoDoc doc)
        {
            if (doc == null || _savedSunValid) return;
            try
            {
                var sun = doc.Lights.Sun;
                var sky = doc.Lights.Skylight;
                _origSunEnabled = sun.Enabled;
                _origSunManual = sun.ManualControlOn;
                _origSunVector = sun.Vector;
                _origSunIntensity = sun.Intensity;
                _origSkylightOn = sky.Enabled;
                _origSkylightShadow = sky.ShadowIntensity;
                _savedSunValid = true;
                _lastAppliedSunDir = Vector3d.Unset;
            }
            catch { }
        }

        public void RestoreDocLighting(RhinoDoc doc)
        {
            if (doc == null || !_savedSunValid) return;
            try
            {
                var sun = doc.Lights.Sun;
                sun.BeginChange(Rhino.Render.RenderContent.ChangeContexts.Program);
                sun.ManualControlOn = _origSunManual;
                if (_origSunManual && _origSunVector.IsValid) sun.Vector = _origSunVector;
                sun.Intensity = _origSunIntensity;
                sun.Enabled = _origSunEnabled;
                sun.EndChange();

                var sky = doc.Lights.Skylight;
                sky.Enabled = _origSkylightOn;
                sky.ShadowIntensity = _origSkylightShadow;
            }
            catch { }
            _savedSunValid = false;
            _lastAppliedSunDir = Vector3d.Unset;
        }

        private void ApplySunToDoc(RhinoDoc doc)
        {
            try
            {
                SaveDocLighting(doc);
                var toSun = SunDirection;
                // Light direction in Rhino Sun.Vector points FROM sun TO scene (downwards when sun is up)
                Vector3d lightVec;
                double intensity;
                if (toSun.Z >= -0.05)
                {
                    var clamped = new Vector3d(toSun.X, toSun.Y, Math.Max(0.08, toSun.Z));
                    clamped.Unitize();
                    lightVec = -clamped;
                    intensity = 0.35 + 0.85 * DayFactor;
                }
                else
                {
                    // Soft moonlight from opposite direction at night
                    var moon = new Vector3d(-toSun.X, -toSun.Y, Math.Max(0.18, -toSun.Z));
                    moon.Unitize();
                    lightVec = -moon;
                    intensity = 0.22;
                }

                if (_lastAppliedSunDir.IsValid && (_lastAppliedSunDir - lightVec).Length < 0.012)
                    return;
                _lastAppliedSunDir = lightVec;

                var sun = doc.Lights.Sun;
                sun.BeginChange(Rhino.Render.RenderContent.ChangeContexts.Program);
                sun.Enabled = true;
                sun.ManualControlOn = true;
                sun.Vector = lightVec;
                sun.Intensity = intensity;
                sun.EndChange();

                var sky = doc.Lights.Skylight;
                if (!sky.Enabled) sky.Enabled = true;
            }
            catch { }
        }

        /// <summary>Draws sky dome, stars, blocky sun & moon, clouds, and optional infinite grass ground.</summary>
        public void DrawSkyAndGround(DisplayPipeline dp, Point3d camMeters, double unitsPerMeter, CollisionWorld world)
        {
            var sunDir = SunDirection;
            double day = DayFactor;
            double sunset = Math.Exp(-Math.Pow(sunDir.Z / 0.22, 2.0));  // peaks near horizon

            // Sky palette (Minecraft day blue / warm sunset / deep night)
            Color zenithDay = Color.FromArgb(110, 164, 255);
            Color horizDay = Color.FromArgb(192, 220, 255);
            Color zenithNight = Color.FromArgb(10, 14, 30);
            Color horizNight = Color.FromArgb(24, 32, 58);
            Color sunsetGlow = Color.FromArgb(255, 132, 62);

            Color zenith = Lerp(zenithNight, zenithDay, day);
            Color horiz = Lerp(horizNight, horizDay, day);

            // Update sky dome vertex colors
            var vc = _unitDome.VertexColors;
            for (int i = 0; i < _domeDirs.Length; i++)
            {
                var dir = _domeDirs[i];
                double up = Clamp01((dir.Z + 0.05) / 0.95);
                Color baseCol = Lerp(horiz, zenith, Math.Pow(up, 0.65));
                if (sunset > 0.02)
                {
                    double towardSun = Clamp01((dir.X * sunDir.X + dir.Y * sunDir.Y + 0.35) / 1.35);
                    double horizonBand = Math.Exp(-Math.Pow((dir.Z - 0.05) / 0.34, 2.0));
                    double glow = sunset * towardSun * horizonBand * 0.85;
                    baseCol = Lerp(baseCol, sunsetGlow, glow);
                }
                vc.SetColor(i, baseCol);
            }

            Point3d camWorld = camMeters * unitsPerMeter;
            double domeRadius = 420.0 * unitsPerMeter;

            // Render background sky without writing to depth buffer so all model geometry draws on top!
            dp.PushDepthTesting(false);
            dp.PushDepthWriting(false);
            try
            {
                var domeXf = Transform.Translation(camWorld.X, camWorld.Y, camWorld.Z)
                           * Transform.Scale(Point3d.Origin, domeRadius);
                dp.PushModelTransform(domeXf);
                dp.DrawMeshFalseColors(_unitDome);
                dp.PopModelTransform();

                // Twinkling night stars
                double starAlpha = Clamp01(1.0 - day * 1.6);
                if (starAlpha > 0.05)
                {
                    int b = (int)(170 + 85 * starAlpha);
                    Color starCol = Color.FromArgb(b, b, Math.Min(255, b + 20));
                    double sr = domeRadius * 0.92;
                    for (int i = 0; i < _starDirs.Length; i++)
                    {
                        var sd = _starDirs[i];
                        var sp = new Point3d(camWorld.X + sd.X * sr, camWorld.Y + sd.Y * sr, camWorld.Z + sd.Z * sr);
                        dp.DrawPoint(sp, PointStyle.RoundSimple, _starSizes[i], starCol);
                    }
                }

                // Blocky Minecraft Sun
                DrawCelestialQuad(dp, camWorld, sunDir, domeRadius * 0.85, domeRadius * 0.095,
                    Lerp(Color.FromArgb(255, 165, 65), Color.FromArgb(255, 250, 195), Clamp01(sunDir.Z * 2.2)),
                    Color.FromArgb(255, 255, 235));

                // Blocky Minecraft Moon (opposite to sun)
                DrawCelestialQuad(dp, camWorld, -sunDir, domeRadius * 0.85, domeRadius * 0.072,
                    Color.FromArgb(205, 218, 240), Color.FromArgb(240, 246, 255));
            }
            finally
            {
                dp.PopDepthWriting();
                dp.PopDepthTesting();
            }

            // Optional Minecraft superflat grass checkerboard ground plane (drawn in PreDrawObjects so it receives GPU shadows!)
            if (world != null && world.GroundEnabled)
            {
                DrawVirtualGround(dp, camMeters, unitsPerMeter, world.GroundZ, Settings.EnableLiteShadows ? 1.0 : day);
            }
        }

        /// <summary>Draws 3D blocky clouds after the deferred shadow pass so clouds stay bright and buildings pierce them.</summary>
        public void DrawClouds(DisplayPipeline dp, Point3d camMeters, double unitsPerMeter, CollisionWorld world)
        {
            if (_unitCloudMesh == null || _unitCloudMesh.Vertices.Count == 0) return;

            var sunDir = SunDirection;
            double day = DayFactor;
            double sunset = Math.Exp(-Math.Pow(sunDir.Z / 0.22, 2.0));

            double cloudBaseMeters = Math.Max(camMeters.Z + 55.0, (world?.GroundZ ?? 0) + 85.0);
            double snapSpan = CloudGrid * 14.0;
            double cx = Math.Floor(camMeters.X / snapSpan) * snapSpan + CloudOffset;
            double cy = Math.Floor(camMeters.Y / snapSpan) * snapSpan;

            Color cloudCol = Lerp(Color.FromArgb(52, 60, 88), Color.FromArgb(248, 250, 255), day);
            if (sunset > 0.05) cloudCol = Lerp(cloudCol, Color.FromArgb(255, 185, 145), sunset * 0.45);
            var cloudMat = new DisplayMaterial(cloudCol, 0.18)
            {
                Emission = Color.FromArgb(cloudCol.R / 2, cloudCol.G / 2, cloudCol.B / 2)
            };

            for (int ox = -1; ox <= 1; ox++)
            {
                for (int oy = -1; oy <= 1; oy++)
                {
                    var xf = Transform.Scale(Point3d.Origin, unitsPerMeter)
                           * Transform.Translation(cx + ox * snapSpan, cy + oy * snapSpan, cloudBaseMeters);
                    dp.PushModelTransform(xf);
                    dp.DrawMeshShaded(_unitCloudMesh, cloudMat);
                    dp.PopModelTransform();
                }
            }
        }

        private static void DrawCelestialQuad(DisplayPipeline dp, Point3d center, Vector3d dir, double dist, double halfSize, Color outerCol, Color coreCol)
        {
            if (dir.Z < -0.18) return;
            dir.Unitize();
            var pos = center + dir * dist;
            var upRef = Math.Abs(dir.Z) > 0.92 ? Vector3d.XAxis : Vector3d.ZAxis;
            var right = Vector3d.CrossProduct(dir, upRef); right.Unitize();
            var up = Vector3d.CrossProduct(right, dir); up.Unitize();

            // Outer glow quad + crisp inner square (authentic Minecraft layered sun/moon look)
            DrawQuad(dp, pos, right, up, halfSize * 1.35, Color.FromArgb(outerCol.R, outerCol.G, outerCol.B));
            DrawQuad(dp, pos - dir * (halfSize * 0.02), right, up, halfSize * 0.85, coreCol);
        }

        private static void DrawQuad(DisplayPipeline dp, Point3d c, Vector3d r, Vector3d u, double s, Color col)
        {
            var m = new Mesh();
            m.Vertices.Add(c - r * s - u * s);
            m.Vertices.Add(c + r * s - u * s);
            m.Vertices.Add(c + r * s + u * s);
            m.Vertices.Add(c - r * s + u * s);
            for (int i = 0; i < 4; i++) m.VertexColors.Add(col);
            m.Faces.AddFace(0, 1, 2, 3);
            m.Faces.AddFace(0, 3, 2, 1);
            dp.DrawMeshFalseColors(m);
        }

        private void DrawVirtualGround(DisplayPipeline dp, Point3d camMeters, double unitsPerMeter, double groundZMeters, double day)
        {
            const int halfTiles = 26;
            const double tileMeters = 4.0;
            int gx = (int)Math.Floor(camMeters.X / tileMeters);
            int gy = (int)Math.Floor(camMeters.Y / tileMeters);

            if (_groundMesh == null || gx != _lastGroundCellX || gy != _lastGroundCellY ||
                Math.Abs(groundZMeters - _lastGroundZ) > 1e-4 || Math.Abs(day - _lastGroundDayFactor) > 0.03)
            {
                _lastGroundCellX = gx; _lastGroundCellY = gy;
                _lastGroundZ = groundZMeters; _lastGroundDayFactor = day;

                Color g1 = Lerp(Color.FromArgb(26, 46, 28), Color.FromArgb(98, 162, 58), day);
                Color g2 = Lerp(Color.FromArgb(22, 40, 24), Color.FromArgb(88, 148, 52), day);

                _groundMesh = new Mesh();
                double z = (groundZMeters - 0.006) * unitsPerMeter; // slight offset below z=ground so model floors don't z-fight
                int vi = 0;
                for (int ix = -halfTiles; ix < halfTiles; ix++)
                {
                    for (int iy = -halfTiles; iy < halfTiles; iy++)
                    {
                        int wx = gx + ix, wy = gy + iy;
                        double x0 = wx * tileMeters * unitsPerMeter;
                        double y0 = wy * tileMeters * unitsPerMeter;
                        double x1 = (wx + 1) * tileMeters * unitsPerMeter;
                        double y1 = (wy + 1) * tileMeters * unitsPerMeter;
                        Color c = ((wx + wy) & 1) == 0 ? g1 : g2;
                        _groundMesh.Vertices.Add(x0, y0, z);
                        _groundMesh.Vertices.Add(x1, y0, z);
                        _groundMesh.Vertices.Add(x1, y1, z);
                        _groundMesh.Vertices.Add(x0, y1, z);
                        _groundMesh.VertexColors.Add(c);
                        _groundMesh.VertexColors.Add(c);
                        _groundMesh.VertexColors.Add(c);
                        _groundMesh.VertexColors.Add(c);
                        _groundMesh.Faces.AddFace(vi, vi + 1, vi + 2, vi + 3);
                        vi += 4;
                    }
                }
            }
            dp.DrawMeshFalseColors(_groundMesh);
        }

        private static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);

        private static Color Lerp(Color a, Color b, double t)
        {
            t = Clamp01(t);
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }
    }
}
