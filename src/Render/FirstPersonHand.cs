using System;
using System.Drawing;
using Rhino.Display;
using Rhino.Geometry;

namespace RhinoCraft
{
    /// <summary>
    /// Draws the iconic Minecraft first-person held block / right hand in the bottom-right corner
    /// of the viewport, synced with walk bobbing and left/right click swing!
    /// </summary>
    internal static class FirstPersonHand
    {
        public static void Draw(DisplayPipeline dp, RhinoViewport vp, BlockType heldBlock, double bobPhase, double bobAmount, double swingProgress, double unitsPerMeter)
        {
            var camPos = vp.CameraLocation;
            var fwd = vp.CameraDirection;
            if (!fwd.Unitize()) return;
            var up = vp.CameraUp;
            if (!up.Unitize()) up = Vector3d.ZAxis;
            var right = Vector3d.CrossProduct(fwd, up);
            if (!right.Unitize()) return;
            up = Vector3d.CrossProduct(right, fwd);
            up.Unitize();

            double bobX = Math.Sin(bobPhase * 0.5) * 0.028 * bobAmount;
            double bobY = -Math.Abs(Math.Cos(bobPhase * 0.5)) * 0.028 * bobAmount;

            double sw = Math.Sin(swingProgress * Math.PI);
            double sw2 = Math.Sin(Math.Sqrt(swingProgress) * Math.PI);

            // Position in front-bottom-right of camera (scaled to model units)
            double s = unitsPerMeter;
            Point3d anchor = camPos
                           + fwd * ((0.54 - 0.14 * sw) * s)
                           + right * ((0.36 + bobX - 0.12 * sw2) * s)
                           + up * ((-0.30 + bobY - 0.08 * sw) * s);

            var basis = Transform.ChangeBasis(
                new Plane(anchor, right, up),
                Plane.WorldXY);

            var rot = Transform.Rotation(-0.55 - 0.9 * sw2, Vector3d.XAxis, Point3d.Origin)
                    * Transform.Rotation(0.68 + 0.45 * sw, Vector3d.ZAxis, Point3d.Origin)
                    * Transform.Rotation(-0.18 * sw2, Vector3d.YAxis, Point3d.Origin)
                    * Transform.Scale(Point3d.Origin, s);

            var xf = basis * rot;

            // Draw without depth test against world so held block never clips into nearby walls!
            dp.PushDepthTesting(false);
            try
            {
                if (heldBlock != null)
                {
                    DrawHeldCube(dp, xf, 0.19, heldBlock);
                }
                else
                {
                    // Bare Steve arm
                    DrawShadedBox(dp, xf, new BoundingBox(-0.06, -0.06, -0.18, 0.06, 0.06, 0.12), Color.FromArgb(198, 142, 107));
                }
            }
            finally
            {
                dp.PopDepthTesting();
            }
        }

        private static void DrawHeldCube(DisplayPipeline dp, Transform xf, double size, BlockType block)
        {
            double h = size * 0.5;
            var m = new Mesh();
            Point3d[] c =
            {
                new Point3d(-h, -h, -h), new Point3d(h, -h, -h), new Point3d(h, h, -h), new Point3d(-h, h, -h),
                new Point3d(-h, -h,  h), new Point3d(h, -h,  h), new Point3d(h, h,  h), new Point3d(-h, h,  h),
            };
            for (int i = 0; i < 8; i++) c[i].Transform(xf);

            Color top = block.Top;
            Color sideA = block.Side;
            Color sideB = Color.FromArgb((int)(sideA.R * 0.82), (int)(sideA.G * 0.82), (int)(sideA.B * 0.82));
            Color bot = Color.FromArgb((int)(sideA.R * 0.65), (int)(sideA.G * 0.65), (int)(sideA.B * 0.65));

            AddQuad(m, c[4], c[5], c[6], c[7], top);
            AddQuad(m, c[0], c[3], c[2], c[1], bot);
            AddQuad(m, c[0], c[1], c[5], c[4], sideA);
            AddQuad(m, c[2], c[3], c[7], c[6], sideA);
            AddQuad(m, c[1], c[2], c[6], c[5], sideB);
            AddQuad(m, c[3], c[0], c[4], c[7], sideB);

            dp.DrawMeshFalseColors(m);
            dp.DrawMeshWires(m, Color.FromArgb(90, 20, 20, 20), 1);
        }

        private static void AddQuad(Mesh m, Point3d a, Point3d b, Point3d c, Point3d d, Color col)
        {
            int idx = m.Vertices.Count;
            m.Vertices.Add(a); m.Vertices.Add(b); m.Vertices.Add(c); m.Vertices.Add(d);
            m.VertexColors.Add(col); m.VertexColors.Add(col); m.VertexColors.Add(col); m.VertexColors.Add(col);
            m.Faces.AddFace(idx, idx + 1, idx + 2, idx + 3);
        }

        private static void DrawShadedBox(DisplayPipeline dp, Transform xf, BoundingBox bb, Color col)
        {
            var mesh = Mesh.CreateFromBox(bb, 1, 1, 1);
            if (mesh == null) return;
            mesh.Transform(xf);
            mesh.Normals.ComputeNormals();
            dp.DrawMeshShaded(mesh, new DisplayMaterial(col));
        }
    }
}
