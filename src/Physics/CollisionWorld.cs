using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Render;

namespace RhinoCraft
{
    public enum HitKind { None, Model, Ground, Block }

    internal struct RayHit
    {
        public double T;
        public Point3d Point;
        public Vector3d Normal;   // faces against the ray
        public HitKind Kind;
        public int BlockIndex;    // index into CollisionWorld.BlockList when Kind == Block
    }

    internal sealed class PlacedBlock
    {
        public Guid Id;
        public int Type;
        public BoundingBox Box;   // meters
    }

    internal struct SurfaceAppearance
    {
        public Color Color;
        public float Alpha;              // 1.0 = opaque, < 0.94 = translucent glass
        public bool HasExplicitMaterial; // true when shaded from a Material rather than bare wireframe color
        public bool IsGlass => Alpha < 0.94f;
    }

    /// <summary>
    /// A 28m x 28m spatial chunk holding:
    ///  1) A fast local MiniBVH for O(1)-locality physics collision & raycasts (includes glass so walls/bridges collide!)
    ///  2) A single pre-packed interleaved GPU vertex array (10 floats = 40 bytes/vert: [x, y, z, nx, ny, nz, r, g, b, a]):
    ///       [0 .. MajorVertCount)         -> Opaque Major triangles (>= 25cm: walls, roofs, floors, columns)
    ///       [MajorVertCount .. OpaqueVertCount) -> Opaque Detail triangles (< 25cm: stairs, mullions, chairs)
    ///       [OpaqueVertCount .. TotalVertCount) -> Translucent Glass triangles (excluded from shadow maps so sunlight shines through windows, drawn in alpha-blended Fresnel glass pass!)
    /// </summary>
    internal sealed class WorldChunk
    {
        public BoundingBox BoundsMeters;
        public BoundingBox BoundsRel;      // relative to CollisionWorld.SceneOriginMeters
        public TriangleBVH MiniBvh;

        // Interleaved GPU vertex buffer: [x, y, z, nx, ny, nz, r, g, b, a] * TotalVertCount
        public float[] GpuVerts;
        public int MajorVertCount;         // Opaque Major (drawn at all distances & far shadows)
        public int OpaqueVertCount;        // Opaque Major + Opaque Detail (drawn near & near shadows)
        public int TotalVertCount;         // OpaqueVertCount + GlassVertCount
        public int GlassVertCount => TotalVertCount - OpaqueVertCount;

        public uint Vbo;
        public long ByteSize;
        public long LastUsedFrame;
    }

    /// <summary>
    /// Multi-core optimized world builder & two-level chunk BVH designed for massive 200MB+ Rhino masterplan files.
    /// Accurately resolves Rhino 8 RenderMaterials (PBR, Glass, Plaster, Metal, Custom/D5/Enscape) and separates
    /// translucent glass geometry so windows are crystal-clear and let sunlight pass into interiors!
    /// </summary>
    internal sealed class CollisionWorld
    {
        public const double ChunkSizeMeters = 28.0;
        public const int FloatsPerGpuVert = 10; // pos(3) + normal(3) + rgba(4)

        public WorldChunk[] Chunks = Array.Empty<WorldChunk>();
        public TriangleBVH Dynamic;
        public readonly List<PlacedBlock> BlockList = new List<PlacedBlock>();
        public bool GroundEnabled;
        public double GroundZ;
        public BoundingBox Bounds = BoundingBox.Empty;
        public Point3d SceneOriginMeters = Point3d.Origin;

        public int SourceObjectCount { get; private set; }
        public int TriangleCount => _staticTriCount + (Dynamic?.Count ?? 0);
        public double BuildTimeMs { get; private set; }
        public bool IsLargeScene => SourceObjectCount >= 1800 || _staticTriCount >= 380_000;
        private int _staticTriCount;

        private struct ChunkNode
        {
            public BoundingBox Box;
            public int Left, Right;
            public int ChunkIdx;
        }
        private ChunkNode[] _chunkNodes;
        private int _chunkNodeCount;
        private int[] _chunkStack = new int[128];

        private readonly List<int> _tmpTris = new List<int>(256);

        // ------------------------------------------------------------------ Document-level cache
        private static CollisionWorld _cachedWorld;
        private static uint _cachedDocSerial;
        private static long _cachedDocRevision;
        private static double _cachedMetersPerUnit;
        private static long _docMutationCounter = 1;
        private static bool _docHooksInstalled;

        public static void EnsureDocHooks()
        {
            if (_docHooksInstalled) return;
            _docHooksInstalled = true;
            RhinoDoc.AddRhinoObject += OnDocMutated;
            RhinoDoc.DeleteRhinoObject += OnDocMutated;
            RhinoDoc.UndeleteRhinoObject += OnDocMutated;
            RhinoDoc.ReplaceRhinoObject += (_, __) => _docMutationCounter++;
            RhinoDoc.ModifyObjectAttributes += OnAttrMutated;
            RhinoDoc.LayerTableEvent += (_, __) => _docMutationCounter++;
            RhinoDoc.MaterialTableEvent += (_, __) => _docMutationCounter++;
            RhinoDoc.RenderMaterialsTableEvent += (_, __) => _docMutationCounter++;
            RhinoDoc.CloseDocument += (_, __) => { _cachedWorld = null; _docMutationCounter++; };
        }

        private static void OnDocMutated(object sender, RhinoObjectEventArgs e)
        {
            if (e.TheObject != null && !string.IsNullOrEmpty(e.TheObject.Attributes.GetUserString(Blocks.UserStringKey)))
                return;
            _docMutationCounter++;
        }

        private static void OnAttrMutated(object sender, RhinoModifyObjectAttributesEventArgs e)
        {
            if (e.RhinoObject != null && !string.IsNullOrEmpty(e.RhinoObject.Attributes.GetUserString(Blocks.UserStringKey)))
                return;
            _docMutationCounter++;
        }

        public static void InvalidateCache() => _docMutationCounter++;

        // ------------------------------------------------------------------ Extraction job structs
        private struct TemplatePiece
        {
            public Mesh Mesh;
            public SurfaceAppearance App;
            public bool ByParent;
        }

        private struct MeshInstanceJob
        {
            public Mesh Mesh;
            public Transform Xform;
            public bool IsIdentity;
            public SurfaceAppearance App;
            public bool SkipTinyDetails;
        }

        private struct RawTri
        {
            public Point3d A, B, C;
            public Vector3f Na, Nb, Nc;
            public float R, G, BCol, Alpha;
            public float MaxEdgeSq;
        }

        // ------------------------------------------------------------------ Build (or return cached)
        public static CollisionWorld Build(RhinoDoc doc, double metersPerUnit)
        {
            EnsureDocHooks();

            if (_cachedWorld != null &&
                doc != null &&
                _cachedDocSerial == doc.RuntimeSerialNumber &&
                _cachedDocRevision == _docMutationCounter &&
                Math.Abs(_cachedMetersPerUnit - metersPerUnit) < 1e-12)
            {
                _cachedWorld.RefreshPlacedBlocks(doc, metersPerUnit);
                return _cachedWorld;
            }

            var sw = Stopwatch.StartNew();
            var world = new CollisionWorld();
            if (doc == null) return world;

            if (_cachedWorld != null)
            {
                GameManager.Instance?.Shadows?.ClearWorldVbos();
            }

            // 1. Pre-cache layer appearances & RenderMaterial simulation results
            var rmCache = new Dictionary<Guid, SurfaceAppearance>(128);
            int layerCount = doc.Layers.Count;
            var layerDrawColors = new Color[layerCount];
            var layerMatApps = new SurfaceAppearance[layerCount];
            var layerHasMat = new bool[layerCount];

            for (int i = 0; i < layerCount; i++)
            {
                var lyr = doc.Layers[i];
                if (lyr == null) continue;
                layerDrawColors[i] = lyr.Color;

                RenderMaterial lrm = null;
                try { lrm = lyr.RenderMaterial; } catch { }
                if (lrm != null)
                {
                    layerMatApps[i] = GetOrSimulateRenderMaterial(lrm, rmCache);
                    layerHasMat[i] = true;
                }
                else
                {
                    int mi = lyr.RenderMaterialIndex;
                    if (mi >= 0 && mi < doc.Materials.Count && doc.Materials[mi] != null)
                    {
                        layerMatApps[i] = ExtractFromLegacyMaterial(doc.Materials[mi]);
                        layerHasMat[i] = true;
                    }
                }
            }

            // 2. Main-thread lightweight collection of Mesh references & Instance transforms
            var jobs = new List<MeshInstanceJob>(8192);
            var defCache = new Dictionary<int, List<TemplatePiece>>(256);
            int sourceObjCount = 0;
            long rawFaceEstimate = 0;

            var settings = new ObjectEnumeratorSettings
            {
                NormalObjects = true,
                LockedObjects = true,
                HiddenObjects = false,
                VisibleFilter = true,
                IncludeLights = false,
                IncludeGrips = false,
                ReferenceObjects = true,
            };

            foreach (var obj in doc.Objects.GetObjectList(settings))
            {
                if (obj == null) continue;

                string blockTag = obj.Attributes.GetUserString(Blocks.UserStringKey);
                if (!string.IsNullOrEmpty(blockTag))
                {
                    var bb = obj.Geometry.GetBoundingBox(true);
                    int.TryParse(blockTag, out int type);
                    world.BlockList.Add(new PlacedBlock
                    {
                        Id = obj.Id,
                        Type = Math.Max(0, Math.Min(Blocks.All.Length - 1, type)),
                        Box = new BoundingBox(bb.Min * metersPerUnit, bb.Max * metersPerUnit)
                    });
                    continue;
                }

                var ot = obj.ObjectType;
                if (ot == ObjectType.Curve || ot == ObjectType.Point || ot == ObjectType.PointSet ||
                    ot == ObjectType.Annotation || ot == ObjectType.TextDot || ot == ObjectType.Hatch ||
                    ot == ObjectType.ClipPlane || ot == ObjectType.Light)
                {
                    continue;
                }

                sourceObjCount++;
                SurfaceAppearance objApp = ResolveObjectAppearance(obj, doc, rmCache, layerDrawColors, layerMatApps, layerHasMat, out _);

                if (obj is InstanceObject iobj)
                {
                    CollectInstanceJobs(iobj, Transform.Identity, objApp, doc, rmCache, defCache, layerDrawColors, layerMatApps, layerHasMat, jobs, ref rawFaceEstimate, 0);
                }
                else
                {
                    var meshes = ExtractObjectMeshes(obj);
                    if (meshes != null)
                    {
                        for (int m = 0; m < meshes.Count; m++)
                        {
                            var mesh = meshes[m];
                            if (mesh == null || mesh.Faces.Count == 0) continue;
                            rawFaceEstimate += mesh.Faces.Count;
                            jobs.Add(new MeshInstanceJob
                            {
                                Mesh = mesh,
                                Xform = Transform.Identity,
                                IsIdentity = true,
                                App = objApp,
                                SkipTinyDetails = false
                            });
                        }
                    }
                }
            }

            world.SourceObjectCount = sourceObjCount;

            double minEdgeSqMeters = rawFaceEstimate > 3_500_000 ? (0.045 * 0.045)
                                   : rawFaceEstimate > 1_200_000 ? (0.020 * 0.020)
                                   : (0.004 * 0.004);

            // 3. Multi-threaded 16-Core Extraction & Spatial Chunk Binning
            var chunkBins = new ConcurrentDictionary<long, ConcurrentBag<RawTri[]>>();
            var threadBounds = new ConcurrentBag<BoundingBox>();

            int jobCount = jobs.Count;
            if (jobCount > 0)
            {
                int workerCount = Math.Max(1, System.Environment.ProcessorCount);
                int batchSize = Math.Max(1, (jobCount + workerCount * 4 - 1) / (workerCount * 4));
                int batchCount = (jobCount + batchSize - 1) / batchSize;

                Parallel.For(0, batchCount, bi =>
                {
                    int jStart = bi * batchSize;
                    int jEnd = Math.Min(jobCount, jStart + batchSize);
                    var localMap = new Dictionary<long, List<RawTri>>(64);
                    var localBox = BoundingBox.Empty;

                    for (int ji = jStart; ji < jEnd; ji++)
                    {
                        var job = jobs[ji];
                        ProcessMeshJob(job, metersPerUnit, minEdgeSqMeters, localMap, ref localBox);
                    }

                    if (localBox.IsValid) threadBounds.Add(localBox);

                    foreach (var kv in localMap)
                    {
                        if (kv.Value.Count == 0) continue;
                        var bag = chunkBins.GetOrAdd(kv.Key, _ => new ConcurrentBag<RawTri[]>());
                        bag.Add(kv.Value.ToArray());
                    }
                });
            }

            var globalBounds = BoundingBox.Empty;
            foreach (var b in threadBounds) globalBounds.Union(b);
            world.Bounds = globalBounds;
            world.SceneOriginMeters = globalBounds.IsValid ? globalBounds.Center : Point3d.Origin;

            // 4. Multi-threaded 16-Core Per-Chunk MiniBVH + 3-Slice (Major / Detail / Glass) GPU Vertex Packing
            var binKeys = new List<KeyValuePair<long, ConcurrentBag<RawTri[]>>>(chunkBins);
            var builtChunks = new ConcurrentBag<WorldChunk>();
            int totalStaticTris = 0;

            Point3d origin = world.SceneOriginMeters;
            Parallel.For(0, binKeys.Count, ki =>
            {
                var segments = binKeys[ki].Value;
                int total = 0;
                foreach (var seg in segments) total += seg.Length;
                if (total == 0) return;

                System.Threading.Interlocked.Add(ref totalStaticTris, total);

                const int maxPerChunk = 45000;
                var flat = new RawTri[total];
                int pos = 0;
                foreach (var seg in segments)
                {
                    Array.Copy(seg, 0, flat, pos, seg.Length);
                    pos += seg.Length;
                }

                for (int offset = 0; offset < total; offset += maxPerChunk)
                {
                    int n = Math.Min(maxPerChunk, total - offset);
                    builtChunks.Add(BuildSingleChunk(flat, offset, n, origin));
                }
            });

            world._staticTriCount = totalStaticTris;
            world.Chunks = builtChunks.ToArray();
            world.BuildTopChunkBvh();

            world.RebuildDynamic();
            if (world.Dynamic.Count > 0)
            {
                var b = world.Bounds; b.Union(world.Dynamic.Bounds); world.Bounds = b;
            }

            sw.Stop();
            world.BuildTimeMs = sw.Elapsed.TotalMilliseconds;

            _cachedWorld = world;
            _cachedDocSerial = doc.RuntimeSerialNumber;
            _cachedDocRevision = _docMutationCounter;
            _cachedMetersPerUnit = metersPerUnit;

            RhinoApp.WriteLine($"[RhinoCraft] 场景并行构建完成: {sourceObjCount:N0} 对象, {world._staticTriCount:N0} 三角面, {world.Chunks.Length} 分块, 耗时 {world.BuildTimeMs:0} ms ({System.Environment.ProcessorCount} 线程)");
            return world;
        }

        private void RefreshPlacedBlocks(RhinoDoc doc, double metersPerUnit)
        {
            BlockList.Clear();
            var settings = new ObjectEnumeratorSettings
            {
                NormalObjects = true,
                LockedObjects = false,
                HiddenObjects = false,
                VisibleFilter = true,
                IncludeLights = false,
                IncludeGrips = false
            };
            foreach (var obj in doc.Objects.GetObjectList(settings))
            {
                string tag = obj?.Attributes.GetUserString(Blocks.UserStringKey);
                if (string.IsNullOrEmpty(tag)) continue;
                var bb = obj.Geometry.GetBoundingBox(true);
                int.TryParse(tag, out int type);
                BlockList.Add(new PlacedBlock
                {
                    Id = obj.Id,
                    Type = Math.Max(0, Math.Min(Blocks.All.Length - 1, type)),
                    Box = new BoundingBox(bb.Min * metersPerUnit, bb.Max * metersPerUnit)
                });
            }
            RebuildDynamic();
        }

        // ------------------------------------------------------------------ Accurate Rhino 8 PBR / Glass / White Material Resolution
        private static int MaxChannel(Color c) => Math.Max(c.R, Math.Max(c.G, c.B));

        private static Color ColorFrom4f(Color4f c)
        {
            int r = (int)Math.Round(Math.Max(0f, Math.Min(1f, c.R)) * 255f);
            int g = (int)Math.Round(Math.Max(0f, Math.Min(1f, c.G)) * 255f);
            int b = (int)Math.Round(Math.Max(0f, Math.Min(1f, c.B)) * 255f);
            return Color.FromArgb(r, g, b);
        }

        private static bool IsGlassKeyword(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            return s.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("玻璃", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("glazing", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("transparent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("透明", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("water", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsIntentionallyBlackKeyword(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            return s.IndexOf("black", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("黑", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("charcoal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("asphalt", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("沥青", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("dark", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool TryGetRenderParamColor(RenderMaterial rm, out Color col, params string[] keys)
        {
            col = Color.Empty;
            if (rm == null) return false;
            foreach (var k in keys)
            {
                try
                {
                    object val = rm.GetParameter(k);
                    if (val is Color4f c4)
                    {
                        var cc = ColorFrom4f(c4);
                        if (MaxChannel(cc) > 8) { col = cc; return true; }
                    }
                    else if (val is Color sc)
                    {
                        if (MaxChannel(sc) > 8) { col = sc; return true; }
                    }
                }
                catch { }
            }
            return false;
        }

        private static double TryGetRenderParamDouble(RenderMaterial rm, string key, double fallback)
        {
            if (rm == null) return fallback;
            try
            {
                object v = rm.GetParameter(key);
                if (v is double d) return d;
                if (v is float f) return f;
                if (v != null && double.TryParse(v.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double p))
                    return p;
            }
            catch { }
            return fallback;
        }

        private static SurfaceAppearance GetOrSimulateRenderMaterial(RenderMaterial rm, Dictionary<Guid, SurfaceAppearance> cache)
        {
            if (cache.TryGetValue(rm.Id, out var cached)) return cached;

            Material sim = null;
            try { sim = rm.ToMaterial(RenderTexture.TextureGeneration.Skip); } catch { }

            string label = (rm.TypeName ?? "") + " " + (rm.Name ?? "");
            double trans = sim != null ? sim.Transparency : 0.0;

            if (sim != null && sim.IsPhysicallyBased && sim.PhysicallyBased != null)
            {
                var pb = sim.PhysicallyBased;
                trans = Math.Max(trans, 1.0 - pb.Opacity);
                trans = Math.Max(trans, 1.0 - pb.Alpha);
            }
            trans = Math.Max(trans, TryGetRenderParamDouble(rm, "transparency", 0.0));
            double opParam = TryGetRenderParamDouble(rm, "opacity", 1.0);
            if (opParam >= 0.0 && opParam < 0.99) trans = Math.Max(trans, 1.0 - opParam);

            if (IsGlassKeyword(label) && trans < 0.35)
                trans = 0.72;

            SurfaceAppearance result;
            if (trans > 0.06)
            {
                // GLASS / TRANSLUCENT MATERIAL!
                Color tint = Color.FromArgb(192, 224, 245); // clean architectural sky-tinted clear glass
                if (sim != null && MaxChannel(sim.TransparentColor) > 20)
                    tint = sim.TransparentColor;
                else if (sim != null && sim.IsPhysicallyBased && sim.PhysicallyBased != null && MaxChannel(ColorFrom4f(sim.PhysicallyBased.BaseColor)) > 20)
                    tint = ColorFrom4f(sim.PhysicallyBased.BaseColor);
                else if (TryGetRenderParamColor(rm, out Color pCol, "transparency-color", "color", "base-color", "diffuse"))
                    tint = pCol;
                else if (sim != null && MaxChannel(sim.DiffuseColor) > 20)
                    tint = sim.DiffuseColor;

                // Subtle sky-blue tint on pure-white clear glass so window panes look like real architectural glazing
                if (tint.R > 240 && tint.G > 240 && tint.B > 240)
                    tint = Color.FromArgb(202, 228, 246);

                float alpha = (float)Math.Max(0.22, Math.Min(0.65, 1.0 - trans * 0.78));
                result = new SurfaceAppearance { Color = tint, Alpha = alpha, HasExplicitMaterial = true };
            }
            else
            {
                // OPAQUE MATERIAL (Plaster, Paint, PBR, Metal, Wood, Concrete, D5/Enscape, etc.)
                Color col = Color.Empty;

                if (sim != null && sim.IsPhysicallyBased && sim.PhysicallyBased != null)
                {
                    Color pbc = ColorFrom4f(sim.PhysicallyBased.BaseColor);
                    if (MaxChannel(pbc) > 8) col = pbc;
                }
                if (col.IsEmpty && TryGetRenderParamColor(rm, out Color paramCol, "base-color", "diffuse", "color", "albedo", "BaseColor"))
                    col = paramCol;
                if (col.IsEmpty && sim != null && MaxChannel(sim.DiffuseColor) > 8)
                    col = sim.DiffuseColor;
                if (col.IsEmpty && sim != null && MaxChannel(sim.PreviewColor) > 8)
                    col = sim.PreviewColor;
                if (col.IsEmpty && sim != null && MaxChannel(sim.ReflectionColor) > 15 && sim.Reflectivity > 0.12)
                    col = sim.ReflectionColor;
                if (col.IsEmpty && sim != null && MaxChannel(sim.SpecularColor) > 30 && (sim.Shine > 8 || sim.Reflectivity > 0.1))
                    col = sim.SpecularColor;
                if (col.IsEmpty && sim != null && MaxChannel(sim.EmissionColor) > 15)
                    col = sim.EmissionColor;

                if (col.IsEmpty || MaxChannel(col) <= 8)
                {
                    // Prevent un-simulated PBR/White/Custom materials from ever turning pitch-black!
                    col = IsIntentionallyBlackKeyword(label)
                        ? Color.FromArgb(44, 46, 50)
                        : Color.FromArgb(245, 245, 245);
                }

                result = new SurfaceAppearance { Color = col, Alpha = 1.0f, HasExplicitMaterial = true };
            }

            cache[rm.Id] = result;
            return result;
        }

        private static SurfaceAppearance ExtractFromLegacyMaterial(Material m)
        {
            if (m == null)
                return new SurfaceAppearance { Color = Color.FromArgb(245, 245, 245), Alpha = 1.0f, HasExplicitMaterial = false };

            double trans = m.Transparency;
            if (m.IsPhysicallyBased && m.PhysicallyBased != null)
            {
                trans = Math.Max(trans, 1.0 - m.PhysicallyBased.Opacity);
                trans = Math.Max(trans, 1.0 - m.PhysicallyBased.Alpha);
            }
            if (IsGlassKeyword(m.Name) && trans < 0.35) trans = 0.72;

            if (trans > 0.06)
            {
                Color tint = MaxChannel(m.TransparentColor) > 20 ? m.TransparentColor
                           : MaxChannel(m.DiffuseColor) > 20 ? m.DiffuseColor
                           : Color.FromArgb(192, 224, 245);
                if (tint.R > 240 && tint.G > 240 && tint.B > 240)
                    tint = Color.FromArgb(202, 228, 246);
                float alpha = (float)Math.Max(0.22, Math.Min(0.65, 1.0 - trans * 0.78));
                return new SurfaceAppearance { Color = tint, Alpha = alpha, HasExplicitMaterial = true };
            }

            Color col = Color.Empty;
            if (m.IsPhysicallyBased && m.PhysicallyBased != null)
            {
                Color pbc = ColorFrom4f(m.PhysicallyBased.BaseColor);
                if (MaxChannel(pbc) > 8) col = pbc;
            }
            if (col.IsEmpty && MaxChannel(m.DiffuseColor) > 8) col = m.DiffuseColor;
            if (col.IsEmpty && MaxChannel(m.PreviewColor) > 8) col = m.PreviewColor;
            if (col.IsEmpty && MaxChannel(m.ReflectionColor) > 15 && m.Reflectivity > 0.12) col = m.ReflectionColor;
            if (col.IsEmpty && MaxChannel(m.EmissionColor) > 15) col = m.EmissionColor;

            if (col.IsEmpty || MaxChannel(col) <= 8)
            {
                col = IsIntentionallyBlackKeyword(m.Name)
                    ? Color.FromArgb(44, 46, 50)
                    : Color.FromArgb(245, 245, 245);
            }
            return new SurfaceAppearance { Color = col, Alpha = 1.0f, HasExplicitMaterial = true };
        }

        private static SurfaceAppearance ResolveObjectAppearance(
            RhinoObject obj, RhinoDoc doc,
            Dictionary<Guid, SurfaceAppearance> rmCache,
            Color[] layerDrawColors, SurfaceAppearance[] layerMatApps, bool[] layerHasMat,
            out bool isByParent)
        {
            var attr = obj.Attributes;
            isByParent = attr.ColorSource == ObjectColorSource.ColorFromParent ||
                         attr.MaterialSource == ObjectMaterialSource.MaterialFromParent;

            // 1. Object-assigned RenderMaterial (Rhino 8 PBR / Glass / Custom / D5 / Enscape)
            if (attr.MaterialSource == ObjectMaterialSource.MaterialFromObject)
            {
                RenderMaterial orm = null;
                try { orm = obj.RenderMaterial; } catch { }
                if (orm != null) return GetOrSimulateRenderMaterial(orm, rmCache);

                if (attr.MaterialIndex >= 0 && attr.MaterialIndex < doc.Materials.Count && doc.Materials[attr.MaterialIndex] != null)
                    return ExtractFromLegacyMaterial(doc.Materials[attr.MaterialIndex]);
            }

            // 2. Layer-assigned RenderMaterial / Material
            int li = attr.LayerIndex;
            if (attr.MaterialSource == ObjectMaterialSource.MaterialFromLayer &&
                li >= 0 && li < layerHasMat.Length && layerHasMat[li])
            {
                return layerMatApps[li];
            }

            // 3. Direct RenderMaterial query fallback (handles parent/plugin material bindings)
            try
            {
                var fallbackRm = obj.GetRenderMaterial(true);
                if (fallbackRm != null) return GetOrSimulateRenderMaterial(fallbackRm, rmCache);
            }
            catch { }

            // 4. Unassigned Material -> in SunLite SketchUp (UseObjectMaterial=y), default wireframe Black (0,0,0) on Layer "Default" shades as White Plaster!
            Color wireCol = attr.ColorSource == ObjectColorSource.ColorFromObject
                ? attr.ObjectColor
                : (li >= 0 && li < layerDrawColors.Length ? layerDrawColors[li] : Color.FromArgb(245, 245, 245));

            if (MaxChannel(wireCol) <= 16)
            {
                wireCol = Color.FromArgb(245, 245, 245); // Default Rhino White Plaster instead of black wireframe!
            }

            return new SurfaceAppearance { Color = wireCol, Alpha = 1.0f, HasExplicitMaterial = false };
        }

        private static void CollectInstanceJobs(
            InstanceObject iobj, Transform parentXf, SurfaceAppearance parentApp, RhinoDoc doc,
            Dictionary<Guid, SurfaceAppearance> rmCache,
            Dictionary<int, List<TemplatePiece>> defCache,
            Color[] layerDrawColors, SurfaceAppearance[] layerMatApps, bool[] layerHasMat,
            List<MeshInstanceJob> jobs, ref long rawFaceEstimate, int depth)
        {
            if (depth > 8) return;
            var idef = iobj.InstanceDefinition;
            if (idef == null || idef.IsDeleted) return;

            Transform worldXf = parentXf * iobj.InstanceXform;

            if (!defCache.TryGetValue(idef.Index, out var templateList))
            {
                templateList = new List<TemplatePiece>();
                defCache[idef.Index] = templateList;
                var subObjs = idef.GetObjects();
                if (subObjs != null)
                {
                    for (int i = 0; i < subObjs.Length; i++)
                    {
                        var sub = subObjs[i];
                        if (sub == null) continue;
                        if (sub is InstanceObject nestedInst)
                        {
                            var subApp = ResolveObjectAppearance(sub, doc, rmCache, layerDrawColors, layerMatApps, layerHasMat, out bool byP);
                            CollectInstanceJobs(nestedInst, worldXf, byP ? parentApp : subApp, doc, rmCache, defCache,
                                layerDrawColors, layerMatApps, layerHasMat, jobs, ref rawFaceEstimate, depth + 1);
                            continue;
                        }
                        var app = ResolveObjectAppearance(sub, doc, rmCache, layerDrawColors, layerMatApps, layerHasMat, out bool byParent);
                        var ms = ExtractObjectMeshes(sub);
                        if (ms == null) continue;
                        for (int m = 0; m < ms.Count; m++)
                        {
                            if (ms[m] != null && ms[m].Faces.Count > 0)
                                templateList.Add(new TemplatePiece { Mesh = ms[m], App = app, ByParent = byParent });
                        }
                    }
                }
            }
            else
            {
                var subObjs = idef.GetObjects();
                if (subObjs != null)
                {
                    for (int i = 0; i < subObjs.Length; i++)
                    {
                        if (subObjs[i] is InstanceObject nestedInst)
                        {
                            var subApp = ResolveObjectAppearance(subObjs[i], doc, rmCache, layerDrawColors, layerMatApps, layerHasMat, out bool byP);
                            CollectInstanceJobs(nestedInst, worldXf, byP ? parentApp : subApp, doc, rmCache, defCache,
                                layerDrawColors, layerMatApps, layerHasMat, jobs, ref rawFaceEstimate, depth + 1);
                        }
                    }
                }
            }

            int defTotalFaces = 0;
            for (int i = 0; i < templateList.Count; i++) defTotalFaces += templateList[i].Mesh.Faces.Count;
            bool denseProp = defTotalFaces > 3500;

            for (int i = 0; i < templateList.Count; i++)
            {
                var tp = templateList[i];
                rawFaceEstimate += tp.Mesh.Faces.Count;
                jobs.Add(new MeshInstanceJob
                {
                    Mesh = tp.Mesh,
                    Xform = worldXf,
                    IsIdentity = worldXf.IsIdentity,
                    App = tp.ByParent ? parentApp : tp.App,
                    SkipTinyDetails = denseProp
                });
            }
        }

        private static List<Mesh> ExtractObjectMeshes(RhinoObject obj)
        {
            var geo = obj.Geometry;
            if (geo == null) return null;

            if (geo is Mesh mesh)
                return mesh.Faces.Count > 0 ? new List<Mesh>(1) { mesh } : null;

            var rm = obj.GetMeshes(MeshType.Render);
            if (rm != null && rm.Length > 0)
            {
                var list = new List<Mesh>(rm.Length);
                for (int i = 0; i < rm.Length; i++)
                {
                    if (rm[i] != null && rm[i].Faces.Count > 0) list.Add(rm[i]);
                }
                if (list.Count > 0) return list;
            }

            try
            {
                if (geo is SubD sd)
                {
                    var sm = Mesh.CreateFromSubD(sd, 1);
                    return sm != null ? new List<Mesh>(1) { sm } : null;
                }
                Brep brep = geo as Brep ?? (geo as Extrusion)?.ToBrep(true) ?? (geo as Surface)?.ToBrep();
                if (brep != null)
                {
                    var bm = Mesh.CreateFromBrep(brep, MeshingParameters.FastRenderMesh);
                    if (bm != null && bm.Length > 0) return new List<Mesh>(bm);
                }
            }
            catch { }
            return null;
        }

        private static void ProcessMeshJob(
            MeshInstanceJob job, double m, double minEdgeSqMeters,
            Dictionary<long, List<RawTri>> localMap, ref BoundingBox localBox)
        {
            var mesh = job.Mesh;
            Point3f[] verts = mesh.Vertices.ToPoint3fArray();
            if (verts == null || verts.Length < 3) return;
            float[] norms = mesh.Normals.Count == verts.Length ? mesh.Normals.ToFloatArray() : null;

            // Match SunLite SketchUp (ShadeVertexColors=n): NEVER let dummy/black mesh VertexColors override an assigned Material!
            Color[] vcols = (!job.App.HasExplicitMaterial && mesh.VertexColors.Count == verts.Length)
                ? new Color[verts.Length]
                : null;
            if (vcols != null)
            {
                bool anyNonBlack = false;
                for (int i = 0; i < vcols.Length; i++)
                {
                    Color c = mesh.VertexColors[i];
                    vcols[i] = c;
                    if (MaxChannel(c) > 16) anyNonBlack = true;
                }
                if (!anyNonBlack) vcols = null;
            }

            bool id = job.IsIdentity;
            Transform xf = job.Xform;
            float defR = job.App.Color.R / 255f, defG = job.App.Color.G / 255f, defB = job.App.Color.B / 255f;
            float alpha = job.App.Alpha;
            double effectiveMinEdgeSq = job.SkipTinyDetails ? Math.Max(minEdgeSqMeters, 0.06 * 0.06) : minEdgeSqMeters;

            var faces = mesh.Faces;
            int fc = faces.Count;
            for (int fi = 0; fi < fc; fi++)
            {
                MeshFace f = faces[fi];
                if ((uint)f.A >= (uint)verts.Length || (uint)f.B >= (uint)verts.Length || (uint)f.C >= (uint)verts.Length)
                    continue;

                float r = defR, g = defG, bcol = defB;
                if (vcols != null)
                {
                    Color vc = vcols[f.A];
                    if (MaxChannel(vc) > 12)
                    {
                        r = vc.R / 255f; g = vc.G / 255f; bcol = vc.B / 255f;
                    }
                }

                AddFaceTri(f.A, f.B, f.C, verts, norms, id, ref xf, m, effectiveMinEdgeSq, r, g, bcol, alpha, localMap, ref localBox);
                if (f.IsQuad && (uint)f.D < (uint)verts.Length)
                {
                    AddFaceTri(f.A, f.C, f.D, verts, norms, id, ref xf, m, effectiveMinEdgeSq, r, g, bcol, alpha, localMap, ref localBox);
                }
            }
        }

        private static void AddFaceTri(
            int ia, int ib, int ic,
            Point3f[] verts, float[] norms, bool id, ref Transform xf, double m,
            double minEdgeSq, float r, float g, float bcol, float alpha,
            Dictionary<long, List<RawTri>> localMap, ref BoundingBox localBox)
        {
            Point3f va = verts[ia], vb = verts[ib], vc = verts[ic];
            Point3d a = new Point3d(va.X, va.Y, va.Z);
            Point3d b = new Point3d(vb.X, vb.Y, vb.Z);
            Point3d c = new Point3d(vc.X, vc.Y, vc.Z);
            if (!id) { a.Transform(xf); b.Transform(xf); c.Transform(xf); }
            a.X *= m; a.Y *= m; a.Z *= m;
            b.X *= m; b.Y *= m; b.Z *= m;
            c.X *= m; c.Y *= m; c.Z *= m;

            double e1x = b.X - a.X, e1y = b.Y - a.Y, e1z = b.Z - a.Z;
            double e2x = c.X - a.X, e2y = c.Y - a.Y, e2z = c.Z - a.Z;
            double e3x = c.X - b.X, e3y = c.Y - b.Y, e3z = c.Z - b.Z;
            double l1 = e1x * e1x + e1y * e1y + e1z * e1z;
            double l2 = e2x * e2x + e2y * e2y + e2z * e2z;
            double l3 = e3x * e3x + e3y * e3y + e3z * e3z;
            double maxEdgeSq = Math.Max(l1, Math.Max(l2, l3));
            if (maxEdgeSq < minEdgeSq) return;

            double nx = e1y * e2z - e1z * e2y;
            double ny = e1z * e2x - e1x * e2z;
            double nz = e1x * e2y - e1y * e2x;
            double nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (nl < 1e-11) return;
            Vector3f fn = new Vector3f((float)(nx / nl), (float)(ny / nl), (float)(nz / nl));

            Vector3f na = fn, nb = fn, nc = fn;
            if (norms != null && ic * 3 + 2 < norms.Length && ib * 3 + 2 < norms.Length && ia * 3 + 2 < norms.Length)
            {
                na = TransformNormal(new Vector3f(norms[ia * 3], norms[ia * 3 + 1], norms[ia * 3 + 2]), id, ref xf, fn);
                nb = TransformNormal(new Vector3f(norms[ib * 3], norms[ib * 3 + 1], norms[ib * 3 + 2]), id, ref xf, fn);
                nc = TransformNormal(new Vector3f(norms[ic * 3], norms[ic * 3 + 1], norms[ic * 3 + 2]), id, ref xf, fn);
            }

            localBox.Union(a); localBox.Union(b); localBox.Union(c);

            double cx = (a.X + b.X + c.X) * (1.0 / 3.0);
            double cy = (a.Y + b.Y + c.Y) * (1.0 / 3.0);
            int gx = (int)Math.Floor(cx / ChunkSizeMeters);
            int gy = (int)Math.Floor(cy / ChunkSizeMeters);
            long key = ((long)gx << 32) | (uint)gy;

            if (!localMap.TryGetValue(key, out var list))
            {
                list = new List<RawTri>(128);
                localMap[key] = list;
            }
            list.Add(new RawTri
            {
                A = a, B = b, C = c,
                Na = na, Nb = nb, Nc = nc,
                R = r, G = g, BCol = bcol, Alpha = alpha,
                MaxEdgeSq = (float)maxEdgeSq
            });
        }

        private static Vector3f TransformNormal(Vector3f n, bool id, ref Transform xf, Vector3f fallback)
        {
            Vector3d v = new Vector3d(n.X, n.Y, n.Z);
            if (!id) v.Transform(xf);
            if (!v.Unitize()) return fallback;
            return new Vector3f((float)v.X, (float)v.Y, (float)v.Z);
        }

        private static WorldChunk BuildSingleChunk(RawTri[] src, int offset, int count, Point3d origin)
        {
            const float majorEdgeSqThreshold = 0.25f * 0.25f;

            var bvhVerts = new List<Point3d>(count * 3);
            var bbMeters = BoundingBox.Empty;

            int opaqueMajorTris = 0;
            int opaqueDetailTris = 0;
            for (int i = 0; i < count; i++)
            {
                ref RawTri t = ref src[offset + i];
                if (t.Alpha < 0.94f) continue; // Glass slice goes last!
                if (t.MaxEdgeSq >= majorEdgeSqThreshold) opaqueMajorTris++;
                else opaqueDetailTris++;
            }

            int opaqueTris = opaqueMajorTris + opaqueDetailTris;
            var gpu = new float[count * 3 * FloatsPerGpuVert];
            int majorWrite = 0;
            int detailWrite = opaqueMajorTris * 3 * FloatsPerGpuVert;
            int glassWrite = opaqueTris * 3 * FloatsPerGpuVert;
            double ox = origin.X, oy = origin.Y, oz = origin.Z;

            for (int i = 0; i < count; i++)
            {
                ref RawTri t = ref src[offset + i];
                bvhVerts.Add(t.A); bvhVerts.Add(t.B); bvhVerts.Add(t.C);
                bbMeters.Union(t.A); bbMeters.Union(t.B); bbMeters.Union(t.C);

                if (t.Alpha < 0.94f)
                    WriteTriGpu(gpu, ref glassWrite, ref t, ox, oy, oz);
                else if (t.MaxEdgeSq >= majorEdgeSqThreshold)
                    WriteTriGpu(gpu, ref majorWrite, ref t, ox, oy, oz);
                else
                    WriteTriGpu(gpu, ref detailWrite, ref t, ox, oy, oz);
            }

            Point3d relMin = new Point3d(bbMeters.Min.X - ox, bbMeters.Min.Y - oy, bbMeters.Min.Z - oz);
            Point3d relMax = new Point3d(bbMeters.Max.X - ox, bbMeters.Max.Y - oy, bbMeters.Max.Z - oz);

            return new WorldChunk
            {
                BoundsMeters = bbMeters,
                BoundsRel = new BoundingBox(relMin, relMax),
                MiniBvh = new TriangleBVH(bvhVerts, null),
                GpuVerts = gpu,
                MajorVertCount = opaqueMajorTris * 3,
                OpaqueVertCount = opaqueTris * 3,
                TotalVertCount = count * 3,
                ByteSize = (long)gpu.Length * sizeof(float)
            };
        }

        private static void WriteTriGpu(float[] dst, ref int p, ref RawTri t, double ox, double oy, double oz)
        {
            dst[p++] = (float)(t.A.X - ox); dst[p++] = (float)(t.A.Y - oy); dst[p++] = (float)(t.A.Z - oz);
            dst[p++] = t.Na.X; dst[p++] = t.Na.Y; dst[p++] = t.Na.Z;
            dst[p++] = t.R; dst[p++] = t.G; dst[p++] = t.BCol; dst[p++] = t.Alpha;

            dst[p++] = (float)(t.B.X - ox); dst[p++] = (float)(t.B.Y - oy); dst[p++] = (float)(t.B.Z - oz);
            dst[p++] = t.Nb.X; dst[p++] = t.Nb.Y; dst[p++] = t.Nb.Z;
            dst[p++] = t.R; dst[p++] = t.G; dst[p++] = t.BCol; dst[p++] = t.Alpha;

            dst[p++] = (float)(t.C.X - ox); dst[p++] = (float)(t.C.Y - oy); dst[p++] = (float)(t.C.Z - oz);
            dst[p++] = t.Nc.X; dst[p++] = t.Nc.Y; dst[p++] = t.Nc.Z;
            dst[p++] = t.R; dst[p++] = t.G; dst[p++] = t.BCol; dst[p++] = t.Alpha;
        }

        // ------------------------------------------------------------------ Top-Level Chunk BVH
        private void BuildTopChunkBvh()
        {
            int n = Chunks.Length;
            if (n == 0) { _chunkNodes = Array.Empty<ChunkNode>(); _chunkNodeCount = 0; return; }
            _chunkNodes = new ChunkNode[n * 2 + 4];
            _chunkNodeCount = 0;
            int[] order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            BuildChunkNode(order, 0, n);
        }

        private int BuildChunkNode(int[] order, int start, int count)
        {
            int idx = _chunkNodeCount++;
            if (count == 1)
            {
                int ci = order[start];
                _chunkNodes[idx] = new ChunkNode { Box = Chunks[ci].BoundsMeters, Left = -1, Right = -1, ChunkIdx = ci };
                return idx;
            }

            var box = BoundingBox.Empty;
            var cbox = BoundingBox.Empty;
            for (int i = start; i < start + count; i++)
            {
                var cb = Chunks[order[i]].BoundsMeters;
                box.Union(cb);
                cbox.Union(cb.Center);
            }

            var d = cbox.Diagonal;
            int axis = d.X >= d.Y && d.X >= d.Z ? 0 : (d.Y >= d.Z ? 1 : 2);
            Array.Sort(order, start, count, Comparer<int>.Create((a, b) =>
                Chunks[a].BoundsMeters.Center[axis].CompareTo(Chunks[b].BoundsMeters.Center[axis])));

            int mid = count / 2;
            int left = BuildChunkNode(order, start, mid);
            int right = BuildChunkNode(order, start + mid, count - mid);
            _chunkNodes[idx] = new ChunkNode { Box = box, Left = left, Right = right, ChunkIdx = -1 };
            return idx;
        }

        public void RebuildDynamic()
        {
            var verts = new List<Point3d>(BlockList.Count * 36);
            var owners = new List<int>(BlockList.Count * 12);
            for (int i = 0; i < BlockList.Count; i++)
            {
                var box = BlockList[i].Box;
                var c = box.GetCorners();
                int[][] quads =
                {
                    new[] {0, 3, 2, 1}, new[] {4, 5, 6, 7},
                    new[] {0, 1, 5, 4}, new[] {1, 2, 6, 5},
                    new[] {2, 3, 7, 6}, new[] {3, 0, 4, 7}
                };
                foreach (var q in quads)
                {
                    verts.Add(c[q[0]]); verts.Add(c[q[1]]); verts.Add(c[q[2]]); owners.Add(i);
                    verts.Add(c[q[0]]); verts.Add(c[q[2]]); verts.Add(c[q[3]]); owners.Add(i);
                }
            }
            Dynamic = new TriangleBVH(verts, owners);
        }

        // ------------------------------------------------------------------ Fast Two-Level Physics Queries
        public bool Raycast(Point3d o, Vector3d dir, double maxT, out RayHit hit)
        {
            hit = new RayHit { T = maxT, Kind = HitKind.None, BlockIndex = -1 };
            bool any = false;

            if (_chunkNodeCount > 0)
            {
                var inv = new Vector3d(
                    Math.Abs(dir.X) > 1e-12 ? 1.0 / dir.X : 1e12,
                    Math.Abs(dir.Y) > 1e-12 ? 1.0 / dir.Y : 1e12,
                    Math.Abs(dir.Z) > 1e-12 ? 1.0 / dir.Z : 1e12);

                var stack = _chunkStack;
                int sp = 0;
                stack[sp++] = 0;
                while (sp > 0)
                {
                    int ni = stack[--sp];
                    ref ChunkNode node = ref _chunkNodes[ni];
                    if (!RayBoxFast(ref node.Box, o, inv, hit.T)) continue;
                    if (node.ChunkIdx >= 0)
                    {
                        var bvh = Chunks[node.ChunkIdx].MiniBvh;
                        if (bvh != null && bvh.Raycast(o, dir, hit.T, out double t, out int tri))
                        {
                            any = true;
                            hit.T = t; hit.Kind = HitKind.Model; hit.Normal = bvh.N[tri]; hit.BlockIndex = -1;
                        }
                    }
                    else
                    {
                        if (sp + 2 >= stack.Length) { Array.Resize(ref _chunkStack, stack.Length * 2); stack = _chunkStack; }
                        stack[sp++] = node.Left;
                        stack[sp++] = node.Right;
                    }
                }
            }

            if (Dynamic != null && Dynamic.Raycast(o, dir, hit.T, out double td, out int trid))
            {
                any = true;
                hit.T = td; hit.Kind = HitKind.Block; hit.Normal = Dynamic.N[trid]; hit.BlockIndex = Dynamic.Owner[trid];
            }

            if (GroundEnabled && Math.Abs(dir.Z) > 1e-9)
            {
                double tg = (GroundZ - o.Z) / dir.Z;
                if (tg >= 0 && tg < hit.T && o.Z >= GroundZ - 1e-6)
                {
                    any = true;
                    hit.T = tg; hit.Kind = HitKind.Ground; hit.Normal = Vector3d.ZAxis; hit.BlockIndex = -1;
                }
            }

            if (any)
            {
                hit.Point = o + dir * hit.T;
                if (hit.Normal * dir > 0) hit.Normal = -hit.Normal;
            }
            return any;
        }

        private static bool RayBoxFast(ref BoundingBox b, Point3d o, Vector3d inv, double tmax)
        {
            double t1 = (b.Min.X - o.X) * inv.X, t2 = (b.Max.X - o.X) * inv.X;
            double tmin = Math.Min(t1, t2), tmx = Math.Max(t1, t2);
            t1 = (b.Min.Y - o.Y) * inv.Y; t2 = (b.Max.Y - o.Y) * inv.Y;
            tmin = Math.Max(tmin, Math.Min(t1, t2)); tmx = Math.Min(tmx, Math.Max(t1, t2));
            t1 = (b.Min.Z - o.Z) * inv.Z; t2 = (b.Max.Z - o.Z) * inv.Z;
            tmin = Math.Max(tmin, Math.Min(t1, t2)); tmx = Math.Min(tmx, Math.Max(t1, t2));
            return tmx >= Math.Max(tmin, 0) && tmin <= tmax;
        }

        public Vector3d SpherePush(ref Point3d c, double r, bool horizontalOnly)
        {
            var total = Vector3d.Zero;

            if (_chunkNodeCount > 0)
            {
                var stack = _chunkStack;
                int sp = 0;
                stack[sp++] = 0;
                while (sp > 0)
                {
                    int ni = stack[--sp];
                    ref ChunkNode node = ref _chunkNodes[ni];
                    var b = node.Box;
                    if (b.Max.X < c.X - r || b.Min.X > c.X + r ||
                        b.Max.Y < c.Y - r || b.Min.Y > c.Y + r ||
                        b.Max.Z < c.Z - r || b.Min.Z > c.Z + r)
                        continue;

                    if (node.ChunkIdx >= 0)
                    {
                        PushAgainstBvh(Chunks[node.ChunkIdx].MiniBvh, ref c, r, horizontalOnly, ref total);
                    }
                    else
                    {
                        if (sp + 2 >= stack.Length) { Array.Resize(ref _chunkStack, stack.Length * 2); stack = _chunkStack; }
                        stack[sp++] = node.Left;
                        stack[sp++] = node.Right;
                    }
                }
            }

            PushAgainstBvh(Dynamic, ref c, r, horizontalOnly, ref total);

            if (GroundEnabled && !horizontalOnly && c.Z - r < GroundZ)
            {
                double dz = GroundZ - (c.Z - r);
                c.Z += dz; total.Z += dz;
            }
            return total;
        }

        private void PushAgainstBvh(TriangleBVH bvh, ref Point3d c, double r, bool horizontalOnly, ref Vector3d total)
        {
            if (bvh == null || bvh.Count == 0) return;
            _tmpTris.Clear();
            var q = new BoundingBox(c.X - r, c.Y - r, c.Z - r, c.X + r, c.Y + r, c.Z + r);
            bvh.Query(q, _tmpTris);
            for (int k = 0; k < _tmpTris.Count; k++)
            {
                int t = _tmpTris[k];
                var p = TriangleBVH.ClosestPointOnTriangle(c, bvh.A[t], bvh.B[t], bvh.C[t]);
                var d = c - p;
                double dist = d.Length;
                if (dist >= r) continue;
                Vector3d dir = dist < 1e-9 ? bvh.N[t] : d / dist;

                if (horizontalOnly)
                {
                    dir.Z = 0;
                    double hl = dir.Length;
                    if (hl < 0.35) continue;
                    dir /= hl;
                    double vert = c.Z - p.Z;
                    double needed = Math.Sqrt(Math.Max(0, r * r - vert * vert));
                    double hd = Math.Sqrt(Math.Max(0, d.X * d.X + d.Y * d.Y));
                    double push = needed - hd;
                    if (push <= 0) continue;
                    var v = dir * (push + 1e-4);
                    c += v; total += v;
                }
                else
                {
                    var v = dir * (r - dist + 1e-4);
                    c += v; total += v;
                }
            }
        }
    }
}
