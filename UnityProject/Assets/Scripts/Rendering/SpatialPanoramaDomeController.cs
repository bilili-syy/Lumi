using PhotonVR.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace PhotonVR.Rendering
{
    [DefaultExecutionOrder(90)]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class SpatialPanoramaDomeController : MonoBehaviour
    {
        [SerializeField] private Camera viewer;
        [SerializeField] private Transform screen, header, rail, overlays, positionBar, badge;
        [SerializeField] private Transform[] corners;
        private Transform _anchor;
        private Vector3 _badgeHome;
        private Mesh _full, _half;
        private MeshRenderer _renderer;
        private Material _material;
        private Texture _texture;
        private Vector2 _target, _angles;
        private bool _frontOnly;
        public bool Active { get; private set; }
        public Vector2 Angles => _angles;
        private static readonly int Yaw = Shader.PropertyToID("_YawOffset"), Pitch = Shader.PropertyToID("_PitchOffset");
        private static readonly int Brightness = Shader.PropertyToID("_Brightness"), Flip = Shader.PropertyToID("_FlipY"), Sharpness = Shader.PropertyToID("_Sharpness");
        private SpatialScreenController _layout;

        public void Configure(Camera cam, Transform root, Transform top, Transform left, Transform panels, Transform bar,
            Transform toast, Transform[] handles, Material material)
        {
            viewer = cam; screen = root; header = top; rail = left; overlays = panels; positionBar = bar; badge = toast; corners = handles;
            var renderer = GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.enabled = false;
            gameObject.layer = 0;
        }

        private void Awake()
        {
            _renderer = GetComponent<MeshRenderer>();
            _renderer.enabled = false;
            _layout = screen.GetComponent<SpatialScreenController>();
            _badgeHome = badge.localPosition;
            _anchor = new GameObject("PanoramaHUD").transform;
            _material = _renderer.material;
            enabled = false;
        }

        public void Present(VideoProjectionMode mode, VideoStereoLayout stereo, bool swap, Texture source)
        {
            bool active = mode == VideoProjectionMode.Equirect180 || mode == VideoProjectionMode.Equirect360;
            if (active != Active)
            {
                Active = active;
                var parent = active ? _anchor : screen;
                header.SetParent(parent, false);
                rail.SetParent(parent, false);
                overlays.SetParent(parent, false);
                positionBar.gameObject.SetActive(!active);
                foreach (Transform handle in corners) if (handle != null) handle.gameObject.SetActive(!active);
                if (active) Recenter();
                else { badge.localPosition = _badgeHome; badge.localRotation = Quaternion.identity; }
                enabled = active;
            }
            if (!active) { _renderer.enabled = false; SetTexture(null); return; }
            _frontOnly = mode == VideoProjectionMode.Equirect180;
            if (_frontOnly && _half == null) _half = BuildSphere(true);
            if (!_frontOnly && _full == null) _full = BuildSphere(false);
            GetComponent<MeshFilter>().sharedMesh = _frontOnly ? _half : _full;
            _material.SetFloat("_HalfDome", _frontOnly ? 1 : 0);
            _material.SetFloat("_StereoLayout", (float)stereo);
            _material.SetFloat("_SwapEyes", swap ? 1 : 0);
            SetTexture(source);
            LateUpdate();
        }

        public void SetTexture(Texture source)
        {
            if (_texture != source) { _texture = source; _material.mainTexture = source; }
            _renderer.enabled = Active && source != null;
        }

        public static Vector2 DirectionAngles(Vector3 d) => new Vector2(Mathf.Atan2(d.x,d.z)*Mathf.Rad2Deg,
            Mathf.Asin(Mathf.Clamp(d.y,-1,1))*Mathf.Rad2Deg);
        public void Recenter()
        {
            _angles = _target = DirectionAngles(viewer.transform.forward);
            AnchorHud();
        }
        internal bool HudOutsideView => Vector3.Angle(viewer.transform.forward,
            _anchor.position - viewer.transform.position) > 45f;

        public void AnchorHud()
        {
            Vector2 gaze = DirectionAngles(viewer.transform.forward);
            Quaternion rotation = Quaternion.Euler(16f - gaze.y, gaze.x, 0);
            _anchor.SetPositionAndRotation(viewer.transform.position + rotation*Vector3.forward*1.9f, rotation);
        }
        public void Rotate(Vector2 delta)
        {
            _target.x = Mathf.DeltaAngle(0, _target.x + delta.x);
            _target.y = Mathf.Clamp(_target.y + delta.y, -90, 90);
        }
        public bool Covers(Vector3 direction) => !_frontOnly || Vector3.Dot(direction,
            Quaternion.Euler(-_angles.y, _angles.x, 0)*Vector3.forward) >= 0;

        private void OnEnable() => Application.onBeforeRender += LockCenter;
        private void OnDisable() => Application.onBeforeRender -= LockCenter;
        private void LockCenter()
        {
            if (!Active || viewer == null) return;
            var head = viewer.transform;
            transform.position = head.position;
            if (badge.gameObject.activeSelf) badge.SetPositionAndRotation(head.position + head.forward*1.9f, head.rotation);
        }
        private void LateUpdate()
        {
            LockCenter();
            float t = 1f - Mathf.Exp(-22f * Time.unscaledDeltaTime);
            _angles.x = Mathf.LerpAngle(_angles.x, _target.x, t);
            _angles.y = Mathf.Lerp(_angles.y, _target.y, t);
            _material.SetFloat(Yaw, _angles.x);
            _material.SetFloat(Pitch, _angles.y);
            _material.SetFloat(Brightness, _layout.CurrentBrightness);
            _material.SetFloat(Flip, _layout.CurrentFlipY ? 1 : 0);
            _material.SetFloat(Sharpness, _layout.CurrentSharpness);
        }

        private const float DomeRadius = 25f;

        // The viewer is inside a collider-free sphere. Only the outgoing intersection is visible.
        internal bool TryGetSurfacePoint(Ray ray, out Vector3 point)
        {
            Vector3 offset = ray.origin - transform.position;
            float projection = Vector3.Dot(offset, ray.direction);
            float discriminant = projection * projection + DomeRadius * DomeRadius - offset.sqrMagnitude;
            point = default;
            if (discriminant < 0f) return false;
            float distance = Mathf.Sqrt(discriminant) - projection;
            point = ray.GetPoint(distance);
            return distance > 0f && Covers(point - transform.position);
        }

        public static Mesh BuildSphere(bool half, bool inward = false)
        {
            const int rows = 32;
            int cols = half ? 32 : 64;
            var points = new Vector3[(rows+1)*(cols+1)];
            var indices = new int[rows*cols*6];
            int n = 0;
            for (int y=0; y<=rows; y++)
            {
                float lat = (y/(float)rows-.5f)*Mathf.PI;
                for (int x=0; x<=cols; x++)
                {
                    float lon = (x/(float)cols-.5f)*Mathf.PI*(half ? 1 : 2);
                    int v = y*(cols+1)+x;
                    points[v] = new Vector3(Mathf.Cos(lat)*Mathf.Sin(lon), Mathf.Sin(lat), Mathf.Cos(lat)*Mathf.Cos(lon))*DomeRadius;
                    if (!half && x==cols) points[v] = points[v-cols];
                    if (x==cols || y==rows) continue;
                    indices[n++]=v; indices[n++]=v+1; indices[n++]=v+cols+1;
                    indices[n++]=v+1; indices[n++]=v+cols+2; indices[n++]=v+cols+1;
                }
            }
            if (inward) System.Array.Reverse(indices);
            var mesh = new Mesh { name = half ? "Video180" : "Video360", vertices = points, triangles = indices };
            // The vertex shader can rotate the hemisphere into any octant.
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one*50f);
            return mesh;
        }
        private void OnDestroy()
        {
            if (_anchor != null) Destroy(_anchor.gameObject);
            if (_full != null) Destroy(_full);
            if (_half != null) Destroy(_half);
            if (_material != null) Destroy(_material);
        }
    }
}
