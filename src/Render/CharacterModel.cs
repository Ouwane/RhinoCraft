using System;
using System.Collections.Generic;
using System.Drawing;
using Rhino.Display;
using Rhino.Geometry;

namespace RhinoCraft
{
    /// <summary>Draws a blocky "Steve"-like character out of boxes, with walk animation.</summary>
    internal static class CharacterModel
    {
        private const double Px = Player.Height / 32.0;   // Minecraft skin pixel -> meters

        private static readonly Color Skin = Color.FromArgb(198, 142, 107);
        private static readonly Color Hair = Color.FromArgb(59, 34, 19);
        private static readonly Color Beard = Color.FromArgb(106, 64, 48);
        private static readonly Color Shirt = Color.FromArgb(0, 168, 168);
        private static readonly Color Pants = Color.FromArgb(60, 56, 160);
        private static readonly Color Shoes = Color.FromArgb(90, 90, 90);
        private static readonly Color EyeWhite = Color.FromArgb(240, 240, 240);
        private static readonly Color EyeBlue = Color.FromArgb(73, 60, 140);

        private static readonly Dictionary<int, DisplayMaterial> Materials = new Dictionary<int, DisplayMaterial>();

        private static DisplayMaterial Mat(Color c, double transparency)
        {
            int key = c.ToArgb() ^ (int)(transparency * 1000) * 7919;
            if (!Materials.TryGetValue(key, out var m))
            {
                m = new DisplayMaterial(c, transparency);
                m.Specular = Color.FromArgb(20, 20, 20);
                m.Emission = Color.FromArgb(c.R / 5, c.G / 5, c.B / 5);
                Materials[key] = m;
            }
            return m;
        }

        public struct Pose
        {
            public Point3d Feet;       // meters
            public double BodyYaw;     // radians
            public double HeadYaw;     // radians (absolute)
            public double HeadPitch;   // radians
            public double LimbPhase;   // radians
            public double LimbAmp;     // 0..1.3
            public double ArmSwing;    // 0..1 attack swing
            public bool Sneaking;
            public double Transparency;
        }

        /// <summary>Draw the character. scale = model units per meter.</summary>
        public static void Draw(DisplayPipeline d, Pose p, double scale)
        {
            double swing = Math.Sin(p.LimbPhase) * 0.9 * Math.Min(1.0, p.LimbAmp);
            double sneakTilt = p.Sneaking ? 0.45 : 0.0;
            double sneakDrop = p.Sneaking ? 0.12 : 0.0;

            var world = Transform.Scale(Point3d.Origin, scale)
                      * Transform.Translation(p.Feet.X, p.Feet.Y, p.Feet.Z - sneakDrop)
                      * Transform.Rotation(p.BodyYaw, Vector3d.ZAxis, Point3d.Origin);

            // legs (pivot at hip z=12)
            var rLeg = Transform.Rotation(swing, Vector3d.YAxis, P(0, -2, 12));
            var lLeg = Transform.Rotation(-swing, Vector3d.YAxis, P(0, 2, 12));
            Box(d, world * rLeg, -2, -4, 3, 2, 0, 12, Pants, p.Transparency);
            Box(d, world * rLeg, -2.05, -4.05, 0, 2.05, 0.05, 3, Shoes, p.Transparency);
            Box(d, world * lLeg, -2, 0, 3, 2, 4, 12, Pants, p.Transparency);
            Box(d, world * lLeg, -2.05, -0.05, 0, 2.05, 4.05, 3, Shoes, p.Transparency);

            // upper body tilts when sneaking
            var torso = world * Transform.Rotation(sneakTilt, Vector3d.YAxis, P(0, 0, 12));
            Box(d, torso, -2, -4, 12, 2, 4, 24, Shirt, p.Transparency);

            // arms (pivot at shoulder z=22)
            double attack = -Math.Sin(p.ArmSwing * Math.PI) * 1.6;
            var rArm = Transform.Rotation(-swing * 0.9 + attack, Vector3d.YAxis, P(0, -6, 22))
                     * Transform.Rotation(attack * -0.15, Vector3d.XAxis, P(0, -6, 22));
            var lArm = Transform.Rotation(swing * 0.9, Vector3d.YAxis, P(0, 6, 22));
            Box(d, torso * rArm, -2, -8, 20, 2, -4, 24, Shirt, p.Transparency);
            Box(d, torso * rArm, -2, -8, 12, 2, -4, 20, Skin, p.Transparency);
            Box(d, torso * lArm, -2, 4, 20, 2, 8, 24, Shirt, p.Transparency);
            Box(d, torso * lArm, -2, 4, 12, 2, 8, 20, Skin, p.Transparency);

            // head (pivot at neck z=24): yaw relative to body + pitch
            double relYaw = Player.WrapAngle(p.HeadYaw - p.BodyYaw);
            var head = torso * Transform.Rotation(relYaw, Vector3d.ZAxis, P(0, 0, 24))
                             * Transform.Rotation(-p.HeadPitch, Vector3d.YAxis, P(0, 0, 24));
            Box(d, head, -4, -4, 24, 4, 4, 32, Skin, p.Transparency);
            // hair: cap + back + sides
            Box(d, head, -4.15, -4.15, 30, 4.15, 4.15, 32.15, Hair, p.Transparency);
            Box(d, head, -4.15, -4.15, 26, -2, 4.15, 32.1, Hair, p.Transparency);
            Box(d, head, -2, -4.15, 29, 4.15, -3.2, 30.05, Hair, p.Transparency);
            Box(d, head, -2, 3.2, 29, 4.15, 4.15, 30.05, Hair, p.Transparency);
            // face (front = +X)
            Box(d, head, 3.95, -3, 27, 4.1, -1, 28, EyeWhite, p.Transparency);
            Box(d, head, 3.95, 1, 27, 4.1, 3, 28, EyeWhite, p.Transparency);
            Box(d, head, 4.0, -2, 27, 4.15, -1, 28, EyeBlue, p.Transparency);
            Box(d, head, 4.0, 1, 27, 4.15, 2, 28, EyeBlue, p.Transparency);
            Box(d, head, 3.95, -2, 25, 4.1, 2, 26, Beard, p.Transparency);
        }

        private static Point3d P(double x, double y, double z) => new Point3d(x * Px, y * Px, z * Px);

        private static void Box(DisplayPipeline d, Transform xf, double x0, double y0, double z0, double x1, double y1, double z1, Color c, double transparency)
        {
            var bb = new BoundingBox(x0 * Px, y0 * Px, z0 * Px, x1 * Px, y1 * Px, z1 * Px);
            var mesh = Mesh.CreateFromBox(bb, 1, 1, 1);
            if (mesh == null) return;
            mesh.Transform(xf);
            mesh.Normals.ComputeNormals();
            d.DrawMeshShaded(mesh, Mat(c, transparency));
        }
    }
}
