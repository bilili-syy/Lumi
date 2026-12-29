using System;
using System.Reflection;
using NUnit.Framework;
using PhotonVR.XR;
using UnityEngine;
using Object = UnityEngine.Object;
using Rules = PhotonVR.Core.SpatialHandVisualRules;

namespace PhotonVR.Tests.XR
{
    [TestFixture]
    public sealed class SpatialHandVisualTests
    {
        [Test]
        public void NoSubsystemDoesNotCreateRenderers()
        {
            var root = new GameObject("Test Origin");
            try
            {
                var visuals = root.AddComponent<SpatialHandVisualController>();
                visuals.Configure(root.AddComponent<Camera>(), null);
                var render = (Action)Delegate.CreateDelegate(typeof(Action), visuals,
                    typeof(SpatialHandVisualController).GetMethod("RenderHands", BindingFlags.NonPublic | BindingFlags.Instance));
                render();
                Assert.AreEqual(0, root.GetComponentsInChildren<Renderer>(true).Length);
            }
            finally { Object.DestroyImmediate(root); }
        }

        private static void VerifyGlassRendering(SkinnedMeshRenderer renderer, Transform origin, string label, bool back)
        {
            var camera = new GameObject("Hand test camera").AddComponent<Camera>();
            var target = RenderTexture.GetTemporary(256, 256, 24, RenderTextureFormat.ARGB32);
            var previous = RenderTexture.active;
            var read = new Texture2D(256, 256, TextureFormat.RGBA32, false);
            try
            {
                camera.enabled = false;
                camera.transform.SetParent(origin, false);
                camera.transform.localPosition = Vector3.up * .08f + Vector3.forward * (back ? 1f : 0f);
                camera.transform.localRotation = Quaternion.Euler(0, back ? 180 : 0, 0);
                camera.orthographic = true;
                camera.orthographicSize = .135f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.clear;
                camera.targetTexture = target;
                renderer.gameObject.layer = 30;
                camera.cullingMask = 1 << 30;
                camera.Render();
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, 256, 256), 0, 0);
                read.Apply();
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PHOTON_HAND_CAPTURE")))
                    System.IO.File.WriteAllBytes(System.IO.Path.Combine(Environment.GetEnvironmentVariable("PHOTON_HAND_CAPTURE"),
                        label + (back ? "-back.png" : "-front.png")), read.EncodeToPNG());
                int cyan = 0;
                foreach (Color32 pixel in read.GetPixels32())
                    if (pixel.b > pixel.r && pixel.g > pixel.r && pixel.b > 12) ++cyan;
                Assert.Greater(cyan, 3500, "Hand glass must render visible cyan geometry");
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(read);
            }
        }

        [TestCase("LeftHand")]
        [TestCase("RightHand")]
        public void OfficialSkinFollowsOriginReusesBonesAndHides(string label)
        {
            var shader = Shader.Find("PhotonVR/SpatialHandVisual");
            Assert.IsNotNull(shader);
            Assert.IsTrue(shader.isSupported);
            Assert.IsFalse(UnityEditor.ShaderUtil.ShaderHasError(shader));
            var prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/XR/Hands/" + label + ".fbx");
            Assert.IsNotNull(prefab);
            var material = new Material(shader);
            var origin = new GameObject("Camera Offset").transform;
            var type = typeof(SpatialHandVisualController).GetNestedType("HandMesh", BindingFlags.NonPublic);
            var hand = Activator.CreateInstance(type, prefab, material, origin);
            var baked = new Mesh();
            try
            {
                var update = (Action<Pose[], Transform>)Delegate.CreateDelegate(
                    typeof(Action<Pose[], Transform>), hand, type.GetMethod("Update"));
                var renderer = origin.GetComponentInChildren<SkinnedMeshRenderer>(true);
                Assert.IsFalse(renderer.enabled);
                Assert.AreSame(material, renderer.sharedMaterial);
                Assert.AreSame(prefab.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh, renderer.sharedMesh);
                Assert.Greater(renderer.sharedMesh.vertexCount, 1000);
                var bones = (Transform[])type.GetField("_bones", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(hand);
                Assert.AreEqual(26, bones.Length);
                Assert.AreEqual(26, new System.Collections.Generic.HashSet<Transform>(bones).Count);
                Assert.IsTrue(bones[Rules.IndexTip].name.EndsWith("_IndexTip"));
                Assert.IsTrue(bones[Rules.ThumbTip].name.EndsWith("_ThumbTip"));
                // Rotate the imported bind pose as one rigid hand. A flipped axis, missing joint or
                // double-applied parent transform will change the baked surface relative to the wrist.
                Vector3 wrist = bones[0].position;
                Vector3 up = (bones[15].position - wrist).normalized;
                Vector3 normal = Vector3.Cross(bones[10].position - bones[25].position, up).normalized;
                var turn = Quaternion.Inverse(Quaternion.LookRotation(normal, up));
                var shift = Vector3.forward * .5f;
                var poses = new Pose[bones.Length];
                for (int i = 0; i < poses.Length; ++i)
                    poses[i] = new Pose(shift + turn * (bones[i].position - wrist), turn * bones[i].rotation);
                renderer.BakeMesh(baked);
                var expected = baked.vertices;
                for (int i = 0; i < expected.Length; ++i)
                    expected[i] = shift + turn * (renderer.transform.TransformPoint(expected[i]) - wrist);
                origin.SetPositionAndRotation(new Vector3(3, 1, -2), Quaternion.Euler(0, 65, 0));
                update(poses, origin);
                Assert.IsTrue(renderer.enabled);
                renderer.BakeMesh(baked);
                var actual = baked.vertices;
                float worst = 0f;
                for (int i = 0; i < actual.Length; ++i)
                    worst = Mathf.Max(worst, Vector3.Distance(origin.TransformPoint(expected[i]), renderer.transform.TransformPoint(actual[i])));
                Assert.Less(worst, .0001f, "Skin moved relative to the imported bind pose");
                VerifyGlassRendering(renderer, origin, label, false);
                VerifyGlassRendering(renderer, origin, label, true);
                poses[Rules.ThumbTip].position = poses[Rules.IndexTip].position + Vector3.left * .025f;
                update(poses, origin);
                var block = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(block);
                Assert.AreEqual(1f, block.GetFloat("_PinchGlow"));
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 64; ++i)
                {
                    poses[Rules.ThumbTip].position = poses[Rules.IndexTip].position + Vector3.left * (.032f + .0002f * i);
                    update(poses, origin);
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
                Assert.AreEqual(0L, allocated, "Steady skin updates must not allocate managed memory");
                type.GetMethod("Hide").Invoke(hand, null);
                Assert.IsFalse(renderer.enabled);
                for (int i = 0; i < poses.Length; ++i) poses[i].position += Vector3.right * .35f;
                update(poses, origin);
                Assert.IsTrue(renderer.enabled);
                for (int i = 0; i < poses.Length; ++i)
                    Assert.Less(Vector3.Distance(origin.TransformPoint(poses[i].position), bones[i].position), .0001f);
                Array.Clear(poses, 0, poses.Length);
                update(poses, origin);
                Assert.IsFalse(renderer.enabled);
            }
            finally
            {
                type.GetMethod("Dispose").Invoke(hand, null);
                Object.DestroyImmediate(baked);
                Object.DestroyImmediate(origin.gameObject);
                Object.DestroyImmediate(material);
            }
        }
    }
}
