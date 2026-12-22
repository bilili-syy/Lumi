using System;
using System.IO;
using System.Text;
using System.Xml;

namespace PhotonVR.Core
{
    [Serializable]
    public struct VideoProjectionInfo
    {
        public VideoProjectionMode Projection;
        public VideoStereoLayout Stereo;
        public bool SwapEyes;
        public bool HasMp4Metadata;
    }

    public static class VideoProjectionDetector
    {
        public static VideoProjectionInfo Detect(string filename, Stream stream = null)
        {
            var result = new VideoProjectionInfo();
            long saved = -1;
            try
            {
                if (stream != null && stream.CanRead && stream.CanSeek)
                {
                    saved = stream.Position;
                    new BoxReader(stream).Read(ref result);
                }
            }
            catch (Exception) { /* Malformed or revoked documents still have a usable filename. */ }
            finally { if (saved >= 0) { try { stream.Position = saved; } catch (Exception) { } } }

            result.HasMp4Metadata = result.Projection != VideoProjectionMode.Auto || result.Stereo != VideoStereoLayout.Auto;
            // Explicit filename tokens override only their own axis. Never match directory names,
            // substrings of dimensions, frame rates, or the 180 inside an ordinary serial number.
            string name = filename ?? "";
            name = name.Substring(Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\')) + 1);
            int start = 0;
            for (int i = 0; i <= name.Length; i++)
            {
                if (i < name.Length && char.IsLetterOrDigit(name[i])) continue;
                if (i > start && i - start <= 8)
                {
                    switch (name.Substring(start, i - start).ToUpperInvariant())
                    {
                        case "VR180": case "180": case "180VR": result.Projection = VideoProjectionMode.Equirect180; break;
                        case "VR360": case "360": case "360VR": result.Projection = VideoProjectionMode.Equirect360; break;
                        case "RL": result.Stereo = VideoStereoLayout.SideBySide; result.SwapEyes = true; break;
                        case "LR": result.SwapEyes = false; goto case "SBS";
                        case "SBS": case "HSBS": case "FSBS": case "3DH": result.Stereo = VideoStereoLayout.SideBySide; break;
                        case "TB": case "OU": case "3DV": case "HTB": case "FTB":
                            result.Stereo = VideoStereoLayout.TopBottom; result.SwapEyes = false; break;
                        case "MONO": result.Stereo = VideoStereoLayout.Mono; result.SwapEyes = false; break;
                    }
                }
                start = i + 1;
            }
            if (result.Stereo == VideoStereoLayout.Auto) result.Stereo = VideoStereoLayout.Mono;
            if (result.Projection == VideoProjectionMode.Auto) result.Projection = VideoProjectionMode.Flat2D;
            return result;
        }

        public static VideoProjectionInfo DetectFile(string path, string displayName = null)
        {
            try
            {
                using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    return Detect(displayName ?? path, stream);
            }
            catch (Exception) { return Detect(displayName ?? path); }
        }

        private sealed class BoxReader
        {
            private readonly Stream input;
            private readonly byte[] buffer = new byte[24];
            private int remaining = 4096, xmlBudget = 128 * 1024;
            private bool stereoV2, projectionV2;
            private static readonly byte[] SphericalId = { 0xff,0xcc,0x82,0x63,0xf8,0x55,0x4a,0x93,0x88,0x14,0x58,0x7a,0x02,0x52,0x1f,0xdd };
            internal BoxReader(Stream stream) { input = stream; }
            internal void Read(ref VideoProjectionInfo info) { Boxes(0, input.Length, 0, ref info); }

            private void Fill(long at, byte[] bytes, int count)
            {
                input.Position = at;
                int got = 0;
                while (got < count)
                {
                    int n = input.Read(bytes, got, count - got);
                    if (n <= 0) throw new EndOfStreamException();
                    got += n;
                }
            }
            private uint U32(int i) { return (uint)(buffer[i] << 24 | buffer[i+1] << 16 | buffer[i+2] << 8 | buffer[i+3]); }

            private void Boxes(long at, long end, int depth, ref VideoProjectionInfo info)
            {
                if (depth > 14) return;
                while (end - at >= 8 && remaining-- > 0)
                {
                    Fill(at, buffer, 8);
                    long size = U32(0), header = 8;
                    string kind = Encoding.ASCII.GetString(buffer, 4, 4);
                    if (size == 1)
                    {
                        if (end - at < 16) return;
                        Fill(at + 8, buffer, 8);
                        size = ((long)U32(0) << 32) | U32(4);
                        header = 16;
                    }
                    if (size == 0) size = end - at;
                    if (size < header || size > end - at) return;
                    long data = at + header, next = at + size, length = size - header;
                    switch (kind)
                    {
                        case "moov": case "trak": case "mdia": case "minf": case "stbl": case "udta":
                        case "sv3d": case "proj": Boxes(data, next, depth + 1, ref info); break;
                        case "stsd": if (length >= 8) Boxes(data + 8, next, depth + 1, ref info); break;
                        case "avc1": case "avc3": case "hvc1": case "hev1": case "av01": case "vp09":
                        case "mp4v": case "encv": case "dvh1": case "dvhe":
                            if (length >= 78) Boxes(data + 78, next, depth + 1, ref info);
                            break;
                        case "st3d":
                            if (length < 5) break;
                            Fill(data, buffer, 5);
                            if (buffer[0] != 0 || buffer[4] > 3) break;
                            stereoV2 = true;
                            info.Stereo = buffer[4] == 0 ? VideoStereoLayout.Mono : buffer[4] == 1 ? VideoStereoLayout.TopBottom : VideoStereoLayout.SideBySide;
                            info.SwapEyes = buffer[4] == 3;
                            break;
                        case "equi":
                            if (length < 4) break;
                            Fill(data, buffer, length >= 20 ? 20 : 4);
                            if (buffer[0] != 0) break;
                            projectionV2 = true;
                            // Horizontal crop is stored as two unsigned 0.32 fixed point fractions.
                            long crop = length >= 20 ? (long)U32(12) + U32(16) : 0;
                            info.Projection = Math.Abs(crop - 0x80000000L) < 0x01000000 ? VideoProjectionMode.Equirect180 : VideoProjectionMode.Equirect360;
                            break;
                        case "uuid":
                            if (length <= 16 || length - 16 > xmlBudget) break;
                            Fill(data, buffer, 16);
                            int k = 0;
                            while (k < 16 && SphericalId[k] == buffer[k]) ++k;
                            if (k != 16) break;
                            var xml = new byte[(int)length - 16];
                            xmlBudget -= xml.Length;
                            Fill(data + 16, xml, xml.Length);
                            try { ParseXml(xml, ref info); } catch (XmlException) { }
                            break;
                    }
                    at = next; // mdat and all unrecognized boxes are skipped without reading their payload.
                }
            }

            private void ParseXml(byte[] bytes, ref VideoProjectionInfo info)
            {
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 131072 };
                string field = "", stereo = "";
                bool sphere = false;
                int full = 0, cropped = 0;
                using (var xml = XmlReader.Create(new StringReader(Encoding.UTF8.GetString(bytes).Trim('\0','\uFEFF')), settings))
                while (xml.Read())
                {
                    if (xml.Depth > 32) return;
                    if (xml.NodeType == XmlNodeType.Element) field = xml.LocalName;
                    if (xml.NodeType != XmlNodeType.Text && xml.NodeType != XmlNodeType.CDATA) continue;
                    string value = xml.Value.Trim().ToLowerInvariant();
                    switch (field)
                    {
                        case "Spherical": sphere |= value == "true"; break;
                        case "ProjectionType": sphere |= value == "equirectangular"; break;
                        case "StereoMode": stereo = value; break;
                        case "FullPanoWidthPixels": int.TryParse(value, out full); break;
                        case "CroppedAreaImageWidthPixels": int.TryParse(value, out cropped); break;
                    }
                }
                if (sphere && !projectionV2) info.Projection = full > 0 && full == cropped * 2L ? VideoProjectionMode.Equirect180 : VideoProjectionMode.Equirect360;
                if (stereoV2) return;
                switch (stereo)
                {
                    case "top-bottom": info.Stereo = VideoStereoLayout.TopBottom; break;
                    case "left-right": case "right-left": info.Stereo = VideoStereoLayout.SideBySide; break;
                    case "mono": info.Stereo = VideoStereoLayout.Mono; break;
                    default: return;
                }
                info.SwapEyes = stereo == "right-left";
            }
        }
    }
}
