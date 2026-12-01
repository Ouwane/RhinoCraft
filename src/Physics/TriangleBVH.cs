using System;
using System.Collections.Generic;
using Rhino.Geometry;

namespace RhinoCraft
{
    /// <summary>
    /// Bounding volume hierarchy over a triangle soup (coordinates in meters).
    /// Supports ray casts and box overlap queries.
    /// </summary>
    internal sealed class TriangleBVH
    {
        public Point3d[] A, B, C;
        public Vector3d[] N;
        public int[] Owner;          // user tag per triangle (e.g. block index)
        public int Count;

        private struct Node
        {
            public BoundingBox Box;
            public int Left, Right;  // child node indices (-1 for leaf)
            public int Start, Num;   // triangle range in _order (leaf)
        }

        private Node[] _nodes;
        private int _nodeCount;
        private int[] _order;
        private Point3d[] _cent;
        private BoundingBox[] _tbox;
        private int[] _stack = new int[128];
        private const int LeafSize = 6;

        public BoundingBox Bounds => _nodeCount > 0 ? _nodes[0].Box : BoundingBox.Empty;

        public TriangleBVH(List<Point3d> verts, List<int> owners)
        {
            Count = verts.Count / 3;
            A = new Point3d[Count]; B = new Point3d[Count]; C = new Point3d[Count];
            N = new Vector3d[Count];
            Owner = owners != null ? new int[Count] : null;
            _cent = new Point3d[Count];
            _tbox = new BoundingBox[Count];
            _order = new int[Count];
            for (int i = 0; i < Count; i++)
            {
                A[i] = verts[3 * i]; B[i] = verts[3 * i + 1]; C[i] = verts[3 * i + 2];
                var n = Vector3d.CrossProduct(B[i] - A[i], C[i] - A[i]);
                if (!n.Unitize()) n = Vector3d.ZAxis;
                N[i] = n;
                if (Owner != null) Owner[i] = owners[i];
                _cent[i] = new Point3d((A[i].X + B[i].X + C[i].X) / 3.0, (A[i].Y + B[i].Y + C[i].Y) / 3.0, (A[i].Z + B[i].Z + C[i].Z) / 3.0);
                var bb = new BoundingBox(A[i], A[i]);
                bb.Union(B[i]); bb.Union(C[i]);
                _tbox[i] = bb;
                _order[i] = i;
            }
            _nodes = new Node[Math.Max(1, 2 * Count / LeafSize + 4)];
            _nodeCount = 0;
            if (Count > 0) BuildNode(0, Count);
            _cent = null;
        }

        private int NewNode()
        {
            if (_nodeCount >= _nodes.Length) Array.Resize(ref _nodes, _nodes.Length * 2);
            return _nodeCount++;
        }

        private int BuildNode(int start, int num)
        {
            int idx = NewNode();
            var box = BoundingBox.Empty;
            var cbox = BoundingBox.Empty;
            for (int i = start; i < start + num; i++)
            {
                box.Union(_tbox[_order[i]]);
                cbox.Union(_cent[_order[i]]);
            }
            _nodes[idx].Box = box;
            _nodes[idx].Left = _nodes[idx].Right = -1;
            _nodes[idx].Start = start;
            _nodes[idx].Num = num;
            if (num <= LeafSize) return idx;

            var d = cbox.Diagonal;
            int axis = d.X >= d.Y && d.X >= d.Z ? 0 : (d.Y >= d.Z ? 1 : 2);
            double mid = (cbox.Min[axis] + cbox.Max[axis]) * 0.5;
            int i0 = start, i1 = start + num - 1;
            while (i0 <= i1)
            {
                if (_cent[_order[i0]][axis] < mid) i0++;
                else { int t = _order[i0]; _order[i0] = _order[i1]; _order[i1] = t; i1--; }
            }
            int leftNum = i0 - start;
            if (leftNum == 0 || leftNum == num)
            {
                // degenerate split: sort by axis and cut in half
                Array.Sort(_order, start, num, Comparer<int>.Create((a, b) => _cent[a][axis].CompareTo(_cent[b][axis])));
                leftNum = num / 2;
            }
            int l = BuildNode(start, leftNum);
            int r = BuildNode(start + leftNum, num - leftNum);
            _nodes[idx].Left = l;
            _nodes[idx].Right = r;
            _nodes[idx].Num = 0;
            return idx;
        }

        private static bool RayBox(ref BoundingBox b, Point3d o, Vector3d inv, double tmax)
        {
            double t1 = (b.Min.X - o.X) * inv.X, t2 = (b.Max.X - o.X) * inv.X;
            double tmin = Math.Min(t1, t2), tmx = Math.Max(t1, t2);
            t1 = (b.Min.Y - o.Y) * inv.Y; t2 = (b.Max.Y - o.Y) * inv.Y;
            tmin = Math.Max(tmin, Math.Min(t1, t2)); tmx = Math.Min(tmx, Math.Max(t1, t2));
            t1 = (b.Min.Z - o.Z) * inv.Z; t2 = (b.Max.Z - o.Z) * inv.Z;
            tmin = Math.Max(tmin, Math.Min(t1, t2)); tmx = Math.Min(tmx, Math.Max(t1, t2));
            return tmx >= Math.Max(tmin, 0) && tmin <= tmax;
        }

        /// <summary>Closest hit along a ray. dir must be unit length.</summary>
        public bool Raycast(Point3d o, Vector3d dir, double maxT, out double tHit, out int triHit)
        {
            tHit = maxT; triHit = -1;
            if (Count == 0) return false;
            var inv = new Vector3d(
                Math.Abs(dir.X) > 1e-12 ? 1.0 / dir.X : 1e12,
                Math.Abs(dir.Y) > 1e-12 ? 1.0 / dir.Y : 1e12,
                Math.Abs(dir.Z) > 1e-12 ? 1.0 / dir.Z : 1e12);
            var stack = _stack;
            int sp = 0;
            stack[sp++] = 0;
            while (sp > 0)
            {
                int ni = stack[--sp];
                if (!RayBox(ref _nodes[ni].Box, o, inv, tHit)) continue;
                if (_nodes[ni].Left < 0)
                {
                    int end = _nodes[ni].Start + _nodes[ni].Num;
                    for (int k = _nodes[ni].Start; k < end; k++)
                    {
                        int t = _order[k];
                        if (RayTri(o, dir, A[t], B[t], C[t], out double th) && th < tHit && th >= 0)
                        {
                            tHit = th; triHit = t;
                        }
                    }
                }
                else
                {
                    if (sp + 2 >= stack.Length) { Array.Resize(ref _stack, stack.Length * 2); stack = _stack; }
                    stack[sp++] = _nodes[ni].Left;
                    stack[sp++] = _nodes[ni].Right;
                }
            }
            return triHit >= 0;
        }

        /// <summary>Collect triangles whose bounding box overlaps the query box.</summary>
        public void Query(BoundingBox q, List<int> result)
        {
            if (Count == 0) return;
            var stack = _stack;
            int sp = 0;
            stack[sp++] = 0;
            while (sp > 0)
            {
                int ni = stack[--sp];
                var b = _nodes[ni].Box;
                if (b.Max.X < q.Min.X || b.Min.X > q.Max.X || b.Max.Y < q.Min.Y || b.Min.Y > q.Max.Y || b.Max.Z < q.Min.Z || b.Min.Z > q.Max.Z)
                    continue;
                if (_nodes[ni].Left < 0)
                {
                    int end = _nodes[ni].Start + _nodes[ni].Num;
                    for (int k = _nodes[ni].Start; k < end; k++)
                    {
                        int t = _order[k];
                        var tb = _tbox[t];
                        if (tb.Max.X < q.Min.X || tb.Min.X > q.Max.X || tb.Max.Y < q.Min.Y || tb.Min.Y > q.Max.Y || tb.Max.Z < q.Min.Z || tb.Min.Z > q.Max.Z)
                            continue;
                        result.Add(t);
                    }
                }
                else
                {
                    if (sp + 2 >= stack.Length) { Array.Resize(ref _stack, stack.Length * 2); stack = _stack; }
                    stack[sp++] = _nodes[ni].Left;
                    stack[sp++] = _nodes[ni].Right;
                }
            }
        }

        /// <summary>Möller–Trumbore, double sided.</summary>
        public static bool RayTri(Point3d o, Vector3d d, Point3d a, Point3d b, Point3d c, out double t)
        {
            t = 0;
            var e1 = b - a;
            var e2 = c - a;
            var p = Vector3d.CrossProduct(d, e2);
            double det = e1 * p;
            if (Math.Abs(det) < 1e-14) return false;
            double inv = 1.0 / det;
            var s = o - a;
            double u = (s * p) * inv;
            if (u < -1e-9 || u > 1 + 1e-9) return false;
            var q = Vector3d.CrossProduct(s, e1);
            double v = (d * q) * inv;
            if (v < -1e-9 || u + v > 1 + 1e-9) return false;
            t = (e2 * q) * inv;
            return t >= 0;
        }

        /// <summary>Closest point on triangle (Ericson, Real-Time Collision Detection).</summary>
        public static Point3d ClosestPointOnTriangle(Point3d p, Point3d a, Point3d b, Point3d c)
        {
            var ab = b - a; var ac = c - a; var ap = p - a;
            double d1 = ab * ap, d2 = ac * ap;
            if (d1 <= 0 && d2 <= 0) return a;
            var bp = p - b;
            double d3 = ab * bp, d4 = ac * bp;
            if (d3 >= 0 && d4 <= d3) return b;
            double vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) { double v = d1 / (d1 - d3); return a + ab * v; }
            var cp = p - c;
            double d5 = ab * cp, d6 = ac * cp;
            if (d6 >= 0 && d5 <= d6) return c;
            double vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) { double w = d2 / (d2 - d6); return a + ac * w; }
            double va = d3 * d6 - d5 * d4;
            if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0)
            {
                double w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                return b + (c - b) * w;
            }
            double denom = 1.0 / (va + vb + vc);
            double vv = vb * denom, ww = vc * denom;
            return a + ab * vv + ac * ww;
        }
    }
}
