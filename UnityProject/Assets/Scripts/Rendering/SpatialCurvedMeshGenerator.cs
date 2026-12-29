using UnityEngine;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// R4 + Round 3 Stage C Zero-Allocation Metric Curved Screen & Matched Hollow Perimeter Glow Ring Generator.
    /// - BOTH video screen AND hollow glow ring are built directly in exact local meters using the EXACT SAME
    ///   cylindrical radius R = screenWidth / radTotal and shared horizontal arc coordinates (0.0mm curved Z mismatch!).
    /// - Stage C Fix: Reuses a single dynamic Mesh and preallocated vertex/normal/UV/index arrays across continuous
    ///   corner-drag & two-hand scaling -> ZERO Mesh allocations and ZERO per-frame GC allocations!
    /// </summary>
    [RequireComponent(typeof(MeshFilter))]
    public sealed class SpatialCurvedMeshGenerator : MonoBehaviour
    {
        private const int RingNx = 29; // 4 + 2 + 16 + 2 + 4 + 1
        private const int RingNy = 15; // 3 + 2 + 4 + 2 + 3 + 1

        [SerializeField] private int horizontalSegments = 28;
        [SerializeField] private int verticalSegments = 2;
        [SerializeField] private float curvatureDegrees = 0f;
        [SerializeField] private bool isHollowGlowRing = false;

        private const int ReliefLongSegments = 96;
        private const int ReliefShortSegments = 54;
        internal const float MaxRecessMeters = 1.45f;
        private bool _dense;
        private float _depthMargin;
        private ScreenGrid _lightGrid, _landscapeGrid, _portraitGrid;

        private sealed class ScreenGrid
        {
            public readonly Vector3[] Vertices, Normals;
            public readonly Vector2[] Uvs;
            public readonly int[] Triangles;

            public ScreenGrid(int cols, int rows)
            {
                int vCount = cols * rows;

                Vertices = new Vector3[vCount];
                Normals = new Vector3[vCount];
                Uvs = new Vector2[vCount];
                Triangles = new int[(cols - 1) * (rows - 1) * 6];

                int ti = 0;
                for (int y = 0; y < rows; y++)
                {
                    float v = (float)y / (rows - 1);
                    for (int x = 0; x < cols; x++)
                    {
                        float u = (float)x / (cols - 1);
                        int idx = y * cols + x;
                        Uvs[idx] = new Vector2(u, v);
                        if (x < cols - 1 && y < rows - 1)
                        {
                            Triangles[ti++] = idx;
                            Triangles[ti++] = idx + cols;
                            Triangles[ti++] = idx + 1;
                            Triangles[ti++] = idx + 1;
                            Triangles[ti++] = idx + cols;
                            Triangles[ti++] = idx + cols + 1;
                        }
                    }
                }
            }
        }

        private Mesh _mesh;
        private bool _builtAsRing;
        private Vector3[] _vertices;
        private Vector3[] _normals;
        private Vector2[] _uvs;
        private int[] _tris;
        private float[] _ringX;
        private float[] _ringY;

        private float _appliedCurvature = -999f;
        private float _metricWidth = 0.855f;
        private float _metricHeight = 1.52f;
        private float _ringMarginNorm = 0.24f;
        private float _featherNorm = 0.016f;

        public static int TotalMeshesCreatedCount { get; private set; }

        public float CurvatureDegrees
        {
            get { return curvatureDegrees; }
            set
            {
                float clamped = Mathf.Clamp(value, 0f, 36f);
                if (Mathf.Abs(clamped - _appliedCurvature) > 0.05f)
                {
                    curvatureDegrees = clamped;
                    if (isHollowGlowRing)
                    {
                        RebuildHollowRing(_metricWidth, _metricHeight, _ringMarginNorm, _featherNorm, clamped);
                    }
                    else
                    {
                        RebuildMetricScreen(_metricWidth, _metricHeight, clamped);
                    }
                }
            }
        }

        private void Awake()
        {
            EnsureMesh();
            if (isHollowGlowRing)
            {
                RebuildHollowRing(_metricWidth, _metricHeight, _ringMarginNorm, _featherNorm, curvatureDegrees);
            }
            else
            {
                RebuildMetricScreen(_metricWidth, _metricHeight, curvatureDegrees);
            }
        }

        public void SetHollowGlowRingMode(bool enabled)
        {
            if (isHollowGlowRing == enabled && _mesh != null && _builtAsRing == enabled)
            {
                return; // Stage C zero-alloc fix: NEVER destroy/recreate mesh when mode is unchanged!
            }
            isHollowGlowRing = enabled;
            if (_mesh != null)
            {
                if (Application.isPlaying) Destroy(_mesh);
                else DestroyImmediate(_mesh);
                _mesh = null;
            }
            EnsureMesh();
        }

        public void EnsureMesh()
        {
            if (_mesh != null && _builtAsRing == isHollowGlowRing) return;

            var mf = GetComponent<MeshFilter>();
            if (_mesh != null)
            {
                if (Application.isPlaying) Destroy(_mesh);
                else DestroyImmediate(_mesh);
            }

            _builtAsRing = isHollowGlowRing;
            _mesh = new Mesh { name = isHollowGlowRing ? "SpatialHollowGlowRing" : "SpatialMetricCurvedScreen" };
            _mesh.MarkDynamic();
            TotalMeshesCreatedCount++;

            if (!isHollowGlowRing)
            {
                BindScreenGrid();
            }
            else
            {
                int vCount = RingNx * RingNy;
                _ringX = new float[RingNx];
                _ringY = new float[RingNy];
                _vertices = new Vector3[vCount];
                _normals = new Vector3[vCount];
                _uvs = new Vector2[vCount];

                // Precompute static hollow-ring index topology ONCE!
                // Interior cells are xi in [6..21] (between -inX and +inX) and yi in [5..8] (between -inY and +inY).
                int cellCount = 0;
                for (int yi = 0; yi < RingNy - 1; yi++)
                {
                    for (int xi = 0; xi < RingNx - 1; xi++)
                    {
                        if (IsHollowInteriorCell(xi, yi)) continue;
                        cellCount++;
                    }
                }
                _tris = new int[cellCount * 6];
                int ti = 0;
                for (int yi = 0; yi < RingNy - 1; yi++)
                {
                    for (int xi = 0; xi < RingNx - 1; xi++)
                    {
                        if (IsHollowInteriorCell(xi, yi)) continue;
                        int idx = yi * RingNx + xi;
                        _tris[ti++] = idx;
                        _tris[ti++] = idx + RingNx;
                        _tris[ti++] = idx + 1;
                        _tris[ti++] = idx + 1;
                        _tris[ti++] = idx + RingNx;
                        _tris[ti++] = idx + RingNx + 1;
                    }
                }

                RebuildHollowRing(_metricWidth, _metricHeight, _ringMarginNorm, _featherNorm, curvatureDegrees);
                _mesh.triangles = _tris;
            }

            mf.sharedMesh = _mesh;
        }

        public void SetDenseReliefMode(bool enabled, float depthMarginMeters = 2.5f)
        {
            if (isHollowGlowRing) return;
            float margin = enabled ? Mathf.Max(MaxRecessMeters, depthMarginMeters) : 0f;
            if (_dense == enabled && _depthMargin == margin) return;
            _dense = enabled;
            _depthMargin = margin;
            if (_mesh == null) EnsureMesh();
            else BindScreenGrid();
        }

        private bool IsLandscape => _metricWidth >= _metricHeight;
        private int Columns => (_dense ? (IsLandscape ? ReliefLongSegments : ReliefShortSegments) : Mathf.Max(2, horizontalSegments)) + 1;
        private int Rows => (_dense ? (IsLandscape ? ReliefShortSegments : ReliefLongSegments) : Mathf.Max(1, verticalSegments)) + 1;

        private void BindScreenGrid()
        {
            ScreenGrid grid;
            if (_dense)
            {
                // Warm both topologies together so the first orientation flip allocates nothing.
                _landscapeGrid ??= new ScreenGrid(ReliefLongSegments + 1, ReliefShortSegments + 1);
                _portraitGrid ??= new ScreenGrid(ReliefShortSegments + 1, ReliefLongSegments + 1);
                grid = IsLandscape ? _landscapeGrid : _portraitGrid;
            }
            else
            {
                grid = _lightGrid ??= new ScreenGrid(Columns, Rows);
            }
            // Equal-size orientation flips can reuse the mesh buffers, but must rebind UVs and indices.
            if (_mesh.vertexCount != grid.Vertices.Length) _mesh.Clear();
            _vertices = grid.Vertices;
            _normals = grid.Normals;
            RebuildMetricScreen(_metricWidth, _metricHeight, curvatureDegrees, grid);
        }

        public void UpdateMetricScreen(float screenWidth, float screenHeight, float deg)
        {
            if (_mesh != null && !_builtAsRing && _metricWidth == screenWidth && _metricHeight == screenHeight && _appliedCurvature == deg) return;
            bool wasLandscape = IsLandscape;
            isHollowGlowRing = false;
            _metricWidth = Mathf.Max(0.1f, screenWidth);
            _metricHeight = Mathf.Max(0.1f, screenHeight);
            curvatureDegrees = Mathf.Clamp(deg, 0f, 36f);
            if (_mesh == null || _builtAsRing) EnsureMesh();
            else if (_dense && wasLandscape != IsLandscape) BindScreenGrid();
            else RebuildMetricScreen(_metricWidth, _metricHeight, curvatureDegrees);
        }

        public void UpdatePerimeterRing(float screenWidth, float screenHeight, float marginShortFrac, float deg, float featherWidthNorm = 0.016f)
        {
            if (_mesh != null && _builtAsRing && _metricWidth == screenWidth && _metricHeight == screenHeight &&
                _appliedCurvature == deg && _ringMarginNorm == marginShortFrac && _featherNorm == featherWidthNorm) return;
            isHollowGlowRing = true;
            _metricWidth = Mathf.Max(0.1f, screenWidth);
            _metricHeight = Mathf.Max(0.1f, screenHeight);
            _ringMarginNorm = Mathf.Clamp(marginShortFrac, 0.08f, 0.40f);
            _featherNorm = Mathf.Clamp(featherWidthNorm, 0f, 0.08f);
            curvatureDegrees = Mathf.Clamp(deg, 0f, 36f);
            EnsureMesh();
            RebuildHollowRing(_metricWidth, _metricHeight, _ringMarginNorm, _featherNorm, curvatureDegrees);
        }

        private void RebuildMetricScreen(float w, float h, float deg, ScreenGrid bindGrid = null)
        {
            if (_mesh == null || _vertices == null) return;
            _appliedCurvature = deg;

            int cols = Columns;
            int rows = Rows;
            float radTotal = deg * Mathf.Deg2Rad;
            bool flat = radTotal < 0.002f;
            float cylRadius = flat ? 0f : (w / radTotal);

            for (int y = 0; y < rows; y++)
            {
                float py = (((float)y / (rows - 1)) - 0.5f) * h;
                for (int x = 0; x < cols; x++)
                {
                    float arcX = (((float)x / (cols - 1)) - 0.5f) * w;
                    MapCylinderPoint(arcX, py, flat, cylRadius, out Vector3 vPos, out Vector3 vNorm);
                    int idx = y * cols + x;
                    _vertices[idx] = vPos;
                    _normals[idx] = vNorm;
                }
            }

            _mesh.vertices = _vertices;
            _mesh.normals = _normals;
            if (bindGrid != null)
            {
                // Compute submesh bounds with the new indices before expanding the screen bounds.
                _mesh.uv = bindGrid.Uvs;
                _mesh.SetTriangles(bindGrid.Triangles, 0, calculateBounds: true);
            }
            else _mesh.RecalculateBounds();
            if (_dense)
            {
                Bounds bounds = _mesh.bounds;
                bounds.Expand(2f * _depthMargin);
                _mesh.bounds = bounds;
            }
        }

        private void RebuildHollowRing(float w, float h, float marginShortFrac, float featherNorm, float deg)
        {
            if (_mesh == null || _vertices == null || _ringX == null || _ringY == null) return;
            _appliedCurvature = deg;

            float shortSide = Mathf.Min(w, h);
            float margin = shortSide * marginShortFrac;
            float insetFrac = Mathf.Max(0.072f, featherNorm + 0.055f);
            float inset = Mathf.Min(shortSide * insetFrac, shortSide * 0.42f);

            float hw = w * 0.5f;
            float hh = h * 0.5f;
            float outX = hw + margin;
            float outY = hh + margin;
            float inX = Mathf.Max(0.01f, hw - inset);
            float inY = Mathf.Max(0.01f, hh - inset);

            int p = 0;
            FillSegmentCoords(_ringX, ref p, -outX, -hw, 4, true);
            FillSegmentCoords(_ringX, ref p, -hw, -inX, 2, false);
            FillSegmentCoords(_ringX, ref p, -inX, inX, 16, false);
            FillSegmentCoords(_ringX, ref p, inX, hw, 2, false);
            FillSegmentCoords(_ringX, ref p, hw, outX, 4, false);

            int q = 0;
            FillSegmentCoords(_ringY, ref q, -outY, -hh, 3, true);
            FillSegmentCoords(_ringY, ref q, -hh, -inY, 2, false);
            FillSegmentCoords(_ringY, ref q, -inY, inY, 4, false);
            FillSegmentCoords(_ringY, ref q, inY, hh, 2, false);
            FillSegmentCoords(_ringY, ref q, hh, outY, 3, false);

            float radTotal = deg * Mathf.Deg2Rad;
            bool flat = radTotal < 0.002f;
            float cylRadius = flat ? 0f : (w / radTotal);
            float invShort = 1.0f / Mathf.Max(shortSide, 0.001f);

            for (int yi = 0; yi < RingNy; yi++)
            {
                float y = _ringY[yi];
                for (int xi = 0; xi < RingNx; xi++)
                {
                    float arcX = _ringX[xi];
                    MapCylinderPoint(arcX, y, flat, cylRadius, out Vector3 vPos, out Vector3 vNorm);
                    int idx = yi * RingNx + xi;
                    _vertices[idx] = vPos;
                    _normals[idx] = vNorm;
                    _uvs[idx] = new Vector2(arcX * invShort, y * invShort);
                }
            }

            // Stage C Zero-Alloc: update buffers in place without Clear() or reallocating triangles!
            _mesh.vertices = _vertices;
            _mesh.normals = _normals;
            _mesh.uv = _uvs;
            _mesh.RecalculateBounds();
        }

        private static bool IsHollowInteriorCell(int xi, int yi)
        {
            // X indices: [0..4] = [-outX..-hw], [4..6] = [-hw..-inX], [6..22] = [-inX..inX], [22..24] = [inX..hw], [24..28] = [hw..outX]
            // Y indices: [0..3] = [-outY..-hh], [3..5] = [-hh..-inY], [5..9] = [-inY..inY], [9..11] = [inY..hh], [11..14] = [hh..outY]
            return xi >= 6 && xi < 22 && yi >= 5 && yi < 9;
        }

        private static void MapCylinderPoint(float arcX, float y, bool flat, float cylRadius, out Vector3 pos, out Vector3 normal)
        {
            if (flat || cylRadius <= 0.001f)
            {
                pos = new Vector3(arcX, y, 0f);
                normal = Vector3.back;
                return;
            }
            float angle = arcX / cylRadius;
            float px = Mathf.Sin(angle) * cylRadius;
            float pz = -(cylRadius - Mathf.Cos(angle) * cylRadius);
            pos = new Vector3(px, y, pz);
            normal = new Vector3(-Mathf.Sin(angle), 0f, -Mathf.Cos(angle)).normalized;
        }

        private static void FillSegmentCoords(float[] dst, ref int cursor, float a, float b, int steps, bool includeStart)
        {
            int start = includeStart ? 0 : 1;
            for (int i = start; i <= steps; i++)
            {
                dst[cursor++] = Mathf.Lerp(a, b, (float)i / steps);
            }
        }

        private void OnDestroy()
        {
            if (_mesh != null)
            {
                if (Application.isPlaying) Destroy(_mesh);
                else DestroyImmediate(_mesh);
                _mesh = null;
            }
        }
    }
}
