using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Networking;

namespace PhotonVR.UI
{
    [RequireComponent(typeof(MeshRenderer))]
    public sealed class PlayerAvatar : MonoBehaviour
    {
        private string _url;
        private Texture2D _image;
        private MeshRenderer _target;
        private UnityWebRequest _request;
        private MaterialPropertyBlock _properties;

        private void Awake()
        {
            _properties = new MaterialPropertyBlock();
            _target = GetComponent<MeshRenderer>();
        }

        public void SetSource(string url)
        {
            if (_url == url) return;
            CancelLoad();
            _url = url;
            if (_image != null) Destroy(_image);
            _image = null;
            _target.SetPropertyBlock(null);
            transform.localScale = new Vector3(.045f,.045f,1);
            if (isActiveAndEnabled) LoadIfNeeded();
        }

        private void OnEnable() => LoadIfNeeded();
        private void LoadIfNeeded()
        {
            if (_image == null && Uri.TryCreate(_url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                StartCoroutine(Load());
        }

        private IEnumerator Load()
        {
            // Let rapid switches settle before starting a thumbnail transfer.
            yield return new WaitForSecondsRealtime(.35f);
            _request = UnityWebRequest.Get(_url);
            _request.downloadHandler = new DownloadHandlerBuffer();
            _request.timeout = 6;
            _request.SetRequestHeader("Accept", "image/jpeg,image/png,image/webp,*/*;q=0.8");
            yield return _request.SendWebRequest();
            if (_request.result == UnityWebRequest.Result.Success)
            {
                byte[] bytes = _request.downloadHandler?.data;
                if (bytes != null && bytes.Length > 0)
                {
                    var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: true, linear: false);
                    if (SpatialImageDecoder.TryLoadImage(tex, bytes, 256))
                    {
                        tex.wrapMode = TextureWrapMode.Clamp;
                        tex.filterMode = FilterMode.Trilinear;
                        tex.anisoLevel = 8;
                        tex.Apply(updateMipmaps: true, makeNoLongerReadable: true);
                        _image = tex;
                        _properties.SetTexture("_MainTex", _image);
                        _properties.SetFloat("_IconId", -2);
                        _target.SetPropertyBlock(_properties);
                        transform.localScale = new Vector3(.064f,.064f,1);
                    }
                    else
                    {
                        Destroy(tex);
                    }
                }
            }
            _request.Dispose();
            _request = null;
        }

        private void CancelLoad()
        {
            StopAllCoroutines();
            _request?.Abort();
            _request?.Dispose();
            _request = null;
        }
        private void OnDisable() => CancelLoad();
        private void OnDestroy() { if (_image != null) Destroy(_image); }
    }
}
