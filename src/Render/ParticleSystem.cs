using System;
using System.Collections.Generic;
using System.Drawing;
using Rhino.Display;
using Rhino.Geometry;

namespace RhinoCraft
{
    /// <summary>
    /// Tiny blocky voxel particles for breaking blocks, sprinting dust, and heavy landings.
    /// Positions and velocities are stored in meters.
    /// </summary>
    internal sealed class ParticleSystem
    {
        private sealed class Particle
        {
            public Point3d Pos;
            public Vector3d Vel;
            public Color Color;
            public double Size;
            public double Life, MaxLife;
        }

        private readonly List<Particle> _list = new List<Particle>(256);
        private readonly Random _rng = new Random(99);

        public void Clear() => _list.Clear();

        public void BurstBlock(BoundingBox boxMeters, Color topCol, Color sideCol, int count = 28)
        {
            var center = boxMeters.Center;
            for (int i = 0; i < count; i++)
            {
                if (_list.Count > 320) _list.RemoveAt(0);
                double ox = (_rng.NextDouble() - 0.5) * 0.8;
                double oy = (_rng.NextDouble() - 0.5) * 0.8;
                double oz = (_rng.NextDouble() - 0.5) * 0.8;
                var p = new Point3d(center.X + ox, center.Y + oy, center.Z + oz);
                var v = new Vector3d(ox * 4.5 + (_rng.NextDouble() - 0.5) * 2.0,
                                     oy * 4.5 + (_rng.NextDouble() - 0.5) * 2.0,
                                     1.5 + _rng.NextDouble() * 3.8);
                _list.Add(new Particle
                {
                    Pos = p,
                    Vel = v,
                    Color = _rng.NextDouble() < 0.35 ? topCol : sideCol,
                    Size = 0.08 + _rng.NextDouble() * 0.07,
                    Life = 0,
                    MaxLife = 0.45 + _rng.NextDouble() * 0.45
                });
            }
        }

        public void SpawnFootDust(Point3d feetMeters, Vector3d backDir, Color groundCol, int count = 3)
        {
            for (int i = 0; i < count; i++)
            {
                if (_list.Count > 320) _list.RemoveAt(0);
                _list.Add(new Particle
                {
                    Pos = new Point3d(
                        feetMeters.X + (_rng.NextDouble() - 0.5) * 0.35,
                        feetMeters.Y + (_rng.NextDouble() - 0.5) * 0.35,
                        feetMeters.Z + 0.05),
                    Vel = backDir * (1.2 + _rng.NextDouble() * 1.4) + new Vector3d(0, 0, 1.0 + _rng.NextDouble() * 1.5),
                    Color = groundCol,
                    Size = 0.06 + _rng.NextDouble() * 0.05,
                    Life = 0,
                    MaxLife = 0.28 + _rng.NextDouble() * 0.25
                });
            }
        }

        public void Update(double dt, CollisionWorld world)
        {
            for (int i = _list.Count - 1; i >= 0; i--)
            {
                var p = _list[i];
                p.Life += dt;
                if (p.Life >= p.MaxLife) { _list.RemoveAt(i); continue; }
                p.Vel.Z -= 22.0 * dt;
                p.Pos += p.Vel * dt;
                if (world != null && world.GroundEnabled && p.Pos.Z < world.GroundZ + p.Size * 0.5)
                {
                    p.Pos.Z = world.GroundZ + p.Size * 0.5;
                    p.Vel.X *= 0.6; p.Vel.Y *= 0.6; p.Vel.Z = 0;
                }
            }
        }

        public void Draw(DisplayPipeline dp, double unitsPerMeter)
        {
            if (_list.Count == 0) return;
            var mesh = new Mesh();
            int vi = 0;
            for (int i = 0; i < _list.Count; i++)
            {
                var p = _list[i];
                double s = p.Size * 0.5 * (1.0 - 0.4 * (p.Life / p.MaxLife)) * unitsPerMeter;
                var c = p.Pos * unitsPerMeter;
                // fast 8-vert cube
                Point3d[] v =
                {
                    new Point3d(c.X - s, c.Y - s, c.Z - s),
                    new Point3d(c.X + s, c.Y - s, c.Z - s),
                    new Point3d(c.X + s, c.Y + s, c.Z - s),
                    new Point3d(c.X - s, c.Y + s, c.Z - s),
                    new Point3d(c.X - s, c.Y - s, c.Z + s),
                    new Point3d(c.X + s, c.Y - s, c.Z + s),
                    new Point3d(c.X + s, c.Y + s, c.Z + s),
                    new Point3d(c.X - s, c.Y + s, c.Z + s),
                };
                Color dark = Color.FromArgb((int)(p.Color.R * 0.78), (int)(p.Color.G * 0.78), (int)(p.Color.B * 0.78));
                for (int k = 0; k < 8; k++)
                {
                    mesh.Vertices.Add(v[k]);
                    mesh.VertexColors.Add(k >= 4 ? p.Color : dark);
                }
                mesh.Faces.AddFace(vi + 4, vi + 5, vi + 6, vi + 7);
                mesh.Faces.AddFace(vi + 0, vi + 3, vi + 2, vi + 1);
                mesh.Faces.AddFace(vi + 0, vi + 1, vi + 5, vi + 4);
                mesh.Faces.AddFace(vi + 1, vi + 2, vi + 6, vi + 5);
                mesh.Faces.AddFace(vi + 2, vi + 3, vi + 7, vi + 6);
                mesh.Faces.AddFace(vi + 3, vi + 0, vi + 4, vi + 7);
                vi += 8;
            }
            dp.DrawMeshFalseColors(mesh);
        }
    }
}
