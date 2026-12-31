using System;
using System.IO;
using System.Text;
using System.Threading;
using NUnit.Framework;
using PhotonVR.Core;
using PhotonVR.Rendering;
using PhotonVR.UI;
using PhotonVR.XR;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace PhotonVR.Tests.Rendering
{
    public class VideoProjectionTests
    {
        [TestCase("普通_1080p_60fps.mp4", 1, 1, false)]
        [TestCase("360/clip_1360_1800_360p.mkv", 1, 1, false)]
        [TestCase("Trip.VR180.sBs.mp4", 3, 2, false)]
        [TestCase("_180_hsbs.mov", 3, 2, false)]
        [TestCase("_360_fsbs.webm", 4, 2, false)]
        [TestCase("360_LR.mp4", 4, 2, false)]
        [TestCase("Movie_180_RL.mp4", 3, 2, true)]
        [TestCase("walk_360_TB.mp4", 4, 3, false)]
        [TestCase("Walk_ou.mov", 1, 3, false)]
        [TestCase("a_3dh.mp4", 1, 2, false)]
        [TestCase("b_3dv.mp4", 1, 3, false)]
        public void Tags(string file, int projection, int stereo, bool swap)
        {
            var info = VideoProjectionDetector.Detect(file);
            Assert.AreEqual(projection, (int)info.Projection);
            Assert.AreEqual(stereo, (int)info.Stereo);
            Assert.AreEqual(swap, info.SwapEyes);
        }

        private static byte[] Box(string type, params byte[][] children)
        {
            using var output = new MemoryStream();
            output.Write(new byte[4], 0, 4);
            output.Write(Encoding.ASCII.GetBytes(type), 0, 4);
            foreach (var data in children) output.Write(data, 0, data.Length);
            byte[] bytes = output.ToArray();
            for (int i = 0; i < 4; i++) bytes[i] = (byte)(bytes.Length >> (24 - i * 8));
            return bytes;
        }

        [TestCase(0, VideoStereoLayout.Mono)]
        [TestCase(1, VideoStereoLayout.TopBottom)]
        [TestCase(2, VideoStereoLayout.SideBySide)]
        [TestCase(3, VideoStereoLayout.SideBySide)]
        public void VisualSampleEntry(int mode, VideoStereoLayout expected)
        {
            var equi = new byte[20];
            if (mode == 3) equi[12] = equi[16] = 64;
            byte[] entry = Box("hvc1", new byte[78], Box("sv3d", Box("proj", Box("equi", equi))),
                Box("st3d", new byte[] {0,0,0,0,(byte)mode}));
            var stsd = Box("stsd", new byte[]{0,0,0,0,0,0,0,1}, entry);
            using var input = new MemoryStream(Box("moov", Box("trak", Box("mdia", Box("minf", Box("stbl", stsd))))));
            input.Position = 4;
            var info = VideoProjectionDetector.Detect("movie.mp4", input);
            Assert.AreEqual(4, input.Position);
            Assert.AreEqual(mode == 3 ? VideoProjectionMode.Equirect180 : VideoProjectionMode.Equirect360, info.Projection);
            Assert.AreEqual(expected, info.Stereo);
            Assert.AreEqual(mode == 3, info.SwapEyes);
            var item = new MediaItem { DetectedFormat = info, Projection = VideoProjectionMode.Flat2D, Stereo = VideoStereoLayout.Mono };
            Assert.IsFalse(item.IsPanorama);
            item.ResetProjection();
            Assert.IsTrue(item.IsPanorama);
            Assert.AreEqual(expected, item.ResolvedStereo);
            Assert.AreEqual(mode == 3, item.SwapEyes);
        }

        [Test]
        public void SphericalV1AndFilenameOverride()
        {
            var xml = Encoding.UTF8.GetBytes("<rdf xmlns:GSpherical='http://ns.google.com/videos/1.0/spherical/'><GSpherical:Spherical>true</GSpherical:Spherical><GSpherical:StereoMode>top-bottom</GSpherical:StereoMode></rdf>");
            var id = new byte[]{255,204,130,99,248,85,74,147,136,20,88,122,2,82,31,221};
            using var input = new MemoryStream(Box("moov", Box("trak", Box("uuid", id, xml))));
            var info = VideoProjectionDetector.Detect("clip.mp4", input);
            Assert.AreEqual(VideoProjectionMode.Equirect360, info.Projection);
            Assert.AreEqual(VideoStereoLayout.TopBottom, info.Stereo);
            Assert.AreEqual(VideoProjectionMode.Equirect180, VideoProjectionDetector.Detect("clip_180.mp4", input).Projection);
        }

        [Test]
        public void BrokenAndOversizedBoxesHaveBoundedFallback()
        {
            var bad = Box("moov", new byte[8]); bad[3] = 1; bad[8] = 255;
            var nested = Box("equi", new byte[20]);
            for (int i = 0; i < 50; ++i) nested = Box("moov", nested);
            foreach (byte[] data in new[]{bad, nested, new byte[]{0,0,0,4,1,2,3,4}, Box("uuid", new byte[262144]), new byte[7]})
            {
                using var input = new MemoryStream(data);
                Assert.AreEqual(VideoProjectionMode.Flat2D, VideoProjectionDetector.Detect("1080p.mp4", input).Projection);
            }
        }

        [TestCase(VideoStereoLayout.SideBySide, 3840, 1080)]
        [TestCase(VideoStereoLayout.TopBottom, 1920, 2160)]
        public void SingleEyeAspectBeforeRotation(VideoStereoLayout layout, int w, int h)
        {
            var item = new MediaItem { Width = w, Height = h, Stereo = layout };
            Assert.AreEqual(16f/9f, item.GetDisplayAspectRatio(), 1e-5f);
            item.RotationDegrees = 90;
            Assert.AreEqual(9f/16f, item.GetDisplayAspectRatio(), 1e-5f);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PointerOnlyPassDrawsLayerFiveWithoutIntermediateTexture(bool backdrop)
        {
            const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var featureType = typeof(SpatialPanoramaDomeController).Assembly.GetType("PhotonVR.Rendering.PhotonFrostedGlassFeature");
            var hud = featureType.GetProperty("IsHudLayerVisible");
            var pointer = featureType.GetProperty("IsPointerOnlyVisible");
            object oldHud = hud.GetValue(null), oldPointer = pointer.GetValue(null);
            float oldBackdrop = Shader.GetGlobalFloat("_PhotonGlassBackdropAvailable");
            float oldCapture = Shader.GetGlobalFloat("_PhotonGlassCaptureEnabled");
            var camera = new GameObject("PointerProbe").AddComponent<Camera>();
            var marker = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var mat = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            var target = RenderTexture.GetTemporary(65, 65, 24, RenderTextureFormat.ARGB32);
            try
            {
                camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.cullingMask = 1 << 5;
                camera.targetTexture = target;
                camera.transform.position = Vector3.up * 1000f;
                marker.layer = 5;
                marker.transform.position = camera.transform.position + Vector3.forward;
                marker.GetComponent<Renderer>().sharedMaterial = mat;
                hud.SetValue(null, false);
                pointer.SetValue(null, true);
                Shader.SetGlobalFloat("_PhotonGlassBackdropAvailable", backdrop ? 1 : 0);
                Shader.SetGlobalFloat("_PhotonGlassCaptureEnabled", 1);
                byte ReadCenter(int queue)
                {
                    mat.renderQueue = queue;
                    camera.Render();
                    var read = AsyncGPUReadback.Request(target, 0, TextureFormat.RGBA32);
                    read.WaitForCompletion();
                    Assert.IsFalse(read.hasError);
                    return read.GetData<Color32>()[32 * 65 + 32].r;
                }
                Assert.Less(ReadCenter(UiLayer.HudControl), 5, "Hidden controls must stay hidden");
                Assert.Greater(ReadCenter(UiLayer.Pointer), 240);
                Assert.Greater(ReadCenter(UiLayer.Reticle), 240);
                var feature = Array.Find(Resources.FindObjectsOfTypeAll(featureType), obj =>
                    featureType.GetField("_pass", hidden).GetValue(obj) != null);
                Assert.IsNotNull(feature);
                var pass = featureType.GetField("_pass", hidden).GetValue(feature);
                Assert.AreEqual(false, pass.GetType().GetProperty("requiresIntermediateTexture").GetValue(pass));
                pointer.SetValue(null, false);
                Assert.Less(ReadCenter(UiLayer.Pointer), 5);
            }
            finally
            {
                hud.SetValue(null, oldHud);
                pointer.SetValue(null, oldPointer);
                Shader.SetGlobalFloat("_PhotonGlassBackdropAvailable", oldBackdrop);
                Shader.SetGlobalFloat("_PhotonGlassCaptureEnabled", oldCapture);
                camera.targetTexture = null;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(marker);
                Object.DestroyImmediate(mat);
                Object.DestroyImmediate(camera.gameObject);
            }
        }

        [Test]
        public void PackedEyeCas_AllPixelsStayInsideEye([Values] bool vertical, [Values] bool swap, [Values] bool noMips)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires GPU");
            float oldNoMips = Shader.GetGlobalFloat("_PhotonVideoNoMips");
            var source = new Texture2D(64,64,TextureFormat.RGBA32,!noMips,true)
                { filterMode = noMips ? FilterMode.Bilinear : FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
            var mat = new Material(Shader.Find(VideoIntermediateBlitPass.ShaderName));
            var prev = RenderTexture.active;
            try
            {
                Shader.SetGlobalFloat("_PhotonVideoNoMips", noMips ? 1f : 0f);
                for (int y=0;y<64;y++) for (int x=0;x<64;x++) source.SetPixel(x,y,(vertical ? y>=32 : x<32) ? Color.red : Color.blue);
                source.Apply(!noMips);
                mat.SetFloat("_StereoLayout", vertical ? 3 : 2); mat.SetFloat("_SwapEyes", swap ? 1 : 0);
                mat.SetFloat("_Sharpness",1); mat.SetFloat("_BakeAlphaMask",0);
                foreach (int size in new[]{128,16,7})
                {
                    var rt = RenderTexture.GetTemporary(size,size,0,RenderTextureFormat.ARGB32);
                    try
                    {
                        Graphics.Blit(source, rt, mat, 0);
                        var read = AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32);
                        read.WaitForCompletion(); Assert.IsFalse(read.hasError);
                        foreach (var pixel in read.GetData<Color32>())
                            if (swap ? pixel.b < 250 || pixel.r > 1 : pixel.r < 250 || pixel.b > 1) Assert.Fail("Cross-eye sample: " + pixel);
                    }
                    finally { RenderTexture.active=prev; RenderTexture.ReleaseTemporary(rt); }
                }
            }
            finally
            {
                Shader.SetGlobalFloat("_PhotonVideoNoMips", oldNoMips);
                Object.DestroyImmediate(mat);
                Object.DestroyImmediate(source);
            }
        }

        [TestCase(true, 32)]
        [TestCase(false, 64)]
        public void DomeGeometry(bool half, int columns)
        {
            var mesh = SpatialPanoramaDomeController.BuildSphere(half);
            try
            {
                Assert.AreEqual(33*(columns+1), mesh.vertexCount);
                foreach (var v in mesh.vertices) { Assert.AreEqual(25f, v.magnitude, .0001f); if (half) Assert.GreaterOrEqual(v.z,-.0001f); }
                var vertices = mesh.vertices; int i=16*(columns+1);
                Assert.Greater(Vector3.Dot(vertices[i], Vector3.Cross(vertices[i+1]-vertices[i], vertices[i+columns+1]-vertices[i])),0);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void PanoramaSuspendsAndRestoresMrAndVirtualScene()
        {
            var go = new GameObject("env"); var scene = new GameObject("warm");
            try
            {
                var env = go.AddComponent<EnvironmentModeController>();
                var adapter = new EditorXRPlatformAdapter(); var cam = go.AddComponent<Camera>();
                env.Configure(cam,scene,null,adapter);
                env.SelectUserScene(SpatialSceneId.PassthroughMR,false);
                env.SetPanorama(VideoProjectionMode.Equirect180,true);
                Assert.IsTrue(adapter.IsPassthroughActive);
                env.SetPanorama(VideoProjectionMode.Equirect360,true);
                Assert.IsFalse(adapter.IsPassthroughActive); Assert.AreEqual(Color.black,cam.backgroundColor);
                env.SetPanorama(VideoProjectionMode.Equirect180,false);
                Assert.IsFalse(adapter.IsPassthroughActive);
                env.SetPanorama(VideoProjectionMode.Flat2D,false);
                Assert.IsTrue(adapter.IsPassthroughActive);
                env.SelectUserScene(SpatialSceneId.WarmLounge,false);
                env.SetPanorama(VideoProjectionMode.Equirect180,true);
                Assert.IsFalse(scene.activeSelf); Assert.IsFalse(adapter.IsPassthroughActive);
                env.SetPanorama(VideoProjectionMode.Curved2D,false);
                Assert.IsTrue(scene.activeSelf); Assert.AreEqual(SpatialSceneId.WarmLounge,env.CurrentScene);
            }
            finally { Object.DestroyImmediate(go); Object.DestroyImmediate(scene); }
        }

        [Test]
        public void ImportNeverOverwritesAndCancellationRemovesTemporaryFile()
        {
            string dir = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir,"clip_180.mp4"); File.WriteAllBytes(path,new byte[]{1,2,3});
                var progress = new Progress<string>();
                string copy = MinimalPlayerController.CopyLocal(path,dir,CancellationToken.None,progress);
                Assert.AreNotEqual(path,copy); CollectionAssert.AreEqual(File.ReadAllBytes(path),File.ReadAllBytes(copy));
                Assert.Throws<OperationCanceledException>(()=>MinimalPlayerController.CopyLocal(path,dir,new CancellationToken(true),progress));
                Assert.IsEmpty(Directory.GetFiles(dir,"*.part"));
            }
            finally { Directory.Delete(dir,true); }
        }
    }
}
