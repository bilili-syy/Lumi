"""Prepare a project-local embedded OpenXR 1.18.0 for Photon video layers.
Run with Unity closed after UPM resolves the stock package. Never edits the shared cache.
The copy is disposable. Remove Packages/com.unity.xr.openxr to revert to stock.
"""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import tempfile

PACKAGE = 'com.unity.xr.openxr'
HANDLER = Path('Runtime/CompositionLayers/OpenXRCustomLayerHandler.cs')
SOURCE_HASH = '84884145c407795ce4b34e034dd88a6e457894f7a0962b7c9d275e3b7cbf877c'

# Only explicitly marked video RTs participate. Keep Unity's ownership of image acquisition,
# graphics-thread callbacks, swapchain release, extension chains, and all AndroidSurface layers.
HELPER = '''
namespace UnityEngine.XR.OpenXR.CompositionLayers
{
    [UnityEngine.Scripting.Preserve]
    internal static class PhotonVideoSwapchain
    {
        internal static void Write(RenderTexture source, RenderTexture destination)
        {
            if (source.mipmapCount > 1 && source.mipmapCount == destination.mipmapCount &&
                source.width == destination.width && source.height == destination.height &&
                source.graphicsFormat == destination.graphicsFormat && source.dimension == destination.dimension &&
                (SystemInfo.copyTextureSupport & Rendering.CopyTextureSupport.Basic) != 0)
            {
                // Copy all levels in one operation. Both textures contain premultiplied color.
                Graphics.CopyTexture(source, destination);
                return;
            }
            OpenXRLayerUtility.WriteToRenderTexture(source, destination);
            if (destination.useMipMap && !destination.autoGenerateMips) destination.GenerateMips();
        }
    }
}
'''

WRITE = '''                if (container.Texture is RenderTexture source && renderTexture != null && !isVideo)
                {
                    // Each acquired image has independent content, even when the source is paused.
                    if (swapchainImageInfo.Source != source || swapchainImageInfo.RenderTexture != renderTexture)
                    {
                        swapchainImageInfo.Source = source;
                        swapchainImageInfo.RenderTexture = renderTexture;
                        swapchainImageInfo.IsWritten = false;
                        swapchainImageInfo.IsPhotonVideo = source.name.StartsWith("VideoCompositionBaked_RT_", StringComparison.Ordinal);
                    }
                    if (swapchainImageInfo.IsPhotonVideo)
                    {
                        uint revision = source.updateCount;
                        if (!swapchainImageInfo.IsWritten || swapchainImageInfo.Revision != revision)
                        {
                            PhotonVideoSwapchain.Write(source, renderTexture);
                            swapchainImageInfo.IsWritten = true;
                            swapchainImageInfo.Revision = revision;
                        }
                        continue;
                    }
                }

'''


def prepare(project, cache):
    output = project / 'Packages' / PACKAGE
    if (project / 'Temp/UnityLockfile').exists():
        raise RuntimeError('Close the editor before embedding a package')
    sources = [p for p in cache.glob(PACKAGE + '@*') if (p / HANDLER).is_file()
               and json.loads((p / 'package.json').read_text(encoding='utf-8'))['version'] == '1.18.0']
    if not sources:
        raise RuntimeError('Resolve OpenXR 1.18.0 in Unity first or specify --cache')
    source = sources[0]
    text = (source / HANDLER).read_text(encoding='utf-8')
    if hashlib.sha256(text.encode()).hexdigest() != SOURCE_HASH:
        raise RuntimeError('Unknown OpenXR 1.18 handler revision. Recheck swapchain lifecycle before updating.')
    text = text.replace('public bool IsWritten;', '''public bool IsWritten;
                public bool IsPhotonVideo;
                public RenderTexture Source;
                public uint Revision;''')
    anchor = '                if (container.IsNewTexture || isVideo || isRenderTexture)'
    text = text.replace(anchor, WRITE + anchor)
    text = text.replace('if (container.Texture.width != texturesExtension.LeftTexture.width',
                        '''if (container.Texture.mipmapCount != texturesExtension.LeftTexture.mipmapCount
                        || container.Texture.width != texturesExtension.LeftTexture.width''')
    text += HELPER
    if output.exists():
        if (output / HANDLER).read_text(encoding='utf-8') == text:
            print('Photon video handler already installed')
            return
        raise RuntimeError('Existing embedded package left untouched: ' + str(output))
    with tempfile.TemporaryDirectory(dir=project) as temp:
        staging = Path(temp) / PACKAGE
        shutil.copytree(source, staging)
        # Replace only the copied source, even if the cached file is read-only.
        target = staging / HANDLER
        target.chmod(0o644)
        target.write_text(text, encoding='utf-8')
        # Keep the registry package's default test visibility. Embedding would otherwise
        # auto-discover vendor build-hook tests in the application's EditMode suite.
        if (staging / 'Tests').is_dir():
            (staging / 'Tests').rename(staging / 'Tests~')
            (staging / 'Tests.meta').unlink(missing_ok=True)
        (staging / '.gitignore').write_text('*\n', encoding='utf-8')
        staging.rename(output)
    print('Prepared', output)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--project', type=Path, default=Path(__file__).resolve().parents[1] / 'UnityProject')
    parser.add_argument('--cache', type=Path)
    args = parser.parse_args()
    prepare(args.project.resolve(), args.cache or args.project / 'Library/PackageCache')
