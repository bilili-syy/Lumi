#!/usr/bin/env python3
"""Prepare a GitHub release locally. Never contact GitHub or run the printed command."""
import argparse
import datetime
import hashlib
import json
from pathlib import Path
import re
import shlex
import struct
from urllib.parse import quote
import xml.etree.ElementTree as ET
import zipfile

REPO = 'bilili-syy/Lumi'
CERT = 'a118930b4bc293bfe22a8edfb899a0c188850fe166a15ffc3e3418a14cc30c00'
PLATFORMS = {'metaquest': 'quest', 'quest': 'quest', 'pico': 'pico'}


def require(condition, error):
    if not condition:
        raise ValueError(error)


def load(path):
    obj = json.loads(path.read_text(encoding='utf-8-sig'))
    require(isinstance(obj, dict), f'Invalid object in {path}')
    return obj


def apk_identity(path):
    """Extract package and versionCode from the Android binary XML root, without Android SDK tools."""
    with zipfile.ZipFile(path) as archive:
        require(archive.getinfo('AndroidManifest.xml').file_size <= 8 * 1024 * 1024, 'Manifest too large')
        data = archive.read('AndroidManifest.xml')
    if data.lstrip().startswith(b'<'):
        root = ET.fromstring(data)
        return root.attrib['package'], int(root.attrib['{http://schemas.android.com/apk/res/android}versionCode'])

    def u32(pos):
        return struct.unpack_from('<I', data, pos)[0]

    def length(pos, unit):
        mask = 1 << (8 * unit - 1)
        fmt = '<B' if unit == 1 else '<H'
        n = struct.unpack_from(fmt, data, pos)[0]
        pos += unit
        if n & mask:
            n = ((n ^ mask) << (8 * unit)) | struct.unpack_from(fmt, data, pos)[0]
            pos += unit
        return n, pos

    def string(index):
        require(index < u32(pool + 8), 'Invalid Android string index')
        offset = pool + u32(pool + 20) + u32(offsets + 4 * index)
        utf8 = u32(pool + 16) & 256
        if utf8:
            _, offset = length(offset, 1)
        unit = 1 if utf8 else 2
        n, offset = length(offset, unit)
        return data[offset:offset + n * unit].decode('utf-8' if utf8 else 'utf-16-le')

    kind, pos, end = struct.unpack_from('<HHI', data)
    require(kind == 3 and pos >= 8 and end <= len(data), 'Invalid Android manifest header')
    pool = offsets = None
    while pos < end:
        kind, header, size = struct.unpack_from('<HHI', data, pos)
        require(8 <= header <= size <= end - pos, 'Invalid Android XML chunk')
        if kind == 1:
            pool, offsets = pos, pos + header
        elif kind == 0x102:
            ext = pos + header
            require(pool is not None and string(u32(ext + 4)) == 'manifest', 'Invalid Android root')
            start, stride, count = struct.unpack_from('<HHH', data, ext + 8)
            require(stride >= 20 and ext + start + stride * count <= pos + size, 'Invalid attribute list')
            attrs = {}
            for i in range(count):
                at = ext + start + i * stride
                name = string(u32(at + 4))
                value = u32(at + 16)
                attrs[name] = string(value) if data[at + 15] == 3 else value
            return attrs['package'], int(attrs['versionCode'])
        pos += size
    raise ValueError('Missing Android manifest root')


def release(apk, manifest, args, notes):
    require(apk.is_file() and re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9._-]*\.apk', apk.name), 'Expected a GitHub-safe APK filename')
    audit = load(manifest) if manifest else {}
    digest = hashlib.sha256()
    size = 0
    with apk.open('rb') as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b''):
            size += len(chunk)
            digest.update(chunk)
    require(size > 0, 'Empty APK')
    sha = digest.hexdigest()
    if manifest:
        require(sha == audit['sha256'].lower(), 'APK SHA-256 mismatch')
        require(Path(audit.get('apk', apk.name)).name == apk.name, 'APK filename mismatch')
        require(audit.get('signingCertSha256', CERT).lower() == CERT, 'Signing certificate mismatch')
    if zipfile.is_zipfile(apk):
        package, code = apk_identity(apk)
    else:
        # Non-ZIP byte fixtures can exercise the offline manifest workflow using an explicit audit.
        require(manifest, 'Missing build-manifest.json or invalid APK')
        package, code = audit['packageId'], audit['versionCode']
        print('WARNING: non-ZIP fixture, using build manifest identity only')
    platform = package.rsplit('.', 1)[-1]
    require(platform in ('quest', 'pico') and package == 'com.photonvr.player.' + platform, 'Invalid packageId')
    require(type(code) is int and 0 < code <= 2100000000 and 0 <= args.min_supported <= code, 'Invalid versionCode or minimum')
    match = re.match(r'PhotonVR-(quest|pico)-(personal-|stable-)?', apk.name, re.I)
    channel = audit.get('channel', args.channel or ('personal' if match and match[2] == 'personal-' else 'stable'))
    require(channel in ('stable', 'personal') and (not args.channel or args.channel == channel), 'Invalid channel')
    if match:
        require(match[1].lower() == platform and ('personal' if (match[2] or '').lower() == 'personal-' else 'stable') == channel,
                'APK filename disagrees with platform or channel')
    if manifest:
        require(audit['packageId'] == package and PLATFORMS.get(audit['platform'].lower()) == platform, 'Build packageId or platform mismatch')
        require(type(audit['versionCode']) is int and audit['versionCode'] == code and audit['channel'] == channel, 'Build versionCode or channel mismatch')
        if 'define' in audit:
            defines = audit['define'].split(';')
            require(('ENABLE_PERSONAL_DOUYIN' in defines) == (channel == 'personal') and ('TARGET_PICO' in defines) == (platform == 'pico'), 'Build define mismatch')
    version = audit.get('versionName', args.tag.lstrip('v'))
    require(isinstance(version, str) and version.strip(), 'Missing versionName')
    return dict(platform=platform, channel=channel, packageId=package, versionCode=code, versionName=version,
                minSupportedVersionCode=args.min_supported, force=args.force, size=size, sha256=sha,
                signingCertSha256=CERT, minOsSdk=32 if platform == 'quest' else 29, notes=notes, rollout=100,
                releasedAt=datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ'),
                url=f'https://github.com/{args.repo}/releases/download/{quote(args.tag, safe="")}/{apk.name}')


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--apk', type=Path, action='append', default=[])
    p.add_argument('--manifest', type=Path, action='append', default=[])
    p.add_argument('--repo', default=REPO)
    p.add_argument('--tag', required=True)
    group = p.add_mutually_exclusive_group()
    group.add_argument('--notes', default='')
    group.add_argument('--notes-file', type=Path)
    p.add_argument('--channel', choices=['personal', 'stable'])
    p.add_argument('--min-supported', type=int, default=0)
    p.add_argument('--force', action='store_true')
    p.add_argument('--existing', type=Path)
    p.add_argument('--out', type=Path, default=Path('releases.json'))
    args = p.parse_args()
    try:
        require(args.repo == REPO and re.fullmatch(r'[a-zA-Z0-9][\w.-]*', args.tag, re.ASCII), 'Invalid repository or tag')
        notes = args.notes_file.read_text(encoding='utf-8-sig') if args.notes_file else args.notes
        if not args.apk:
            args.apk = [m.parent / load(m)['apk'] for m in args.manifest]
        require(args.apk and (not args.manifest or len(args.manifest) == len(args.apk)), 'Supply APKs with one audit per APK, or use adjacent build-manifest.json')
        require(len({a.name.lower() for a in args.apk}) == len(args.apk), 'Duplicate asset name')
        data = load(args.existing) if args.existing else {'schema': 1, 'releases': {}}
        require(data.get('schema') == 1 and isinstance(data.get('releases'), dict), 'Invalid existing releases.json')
        rows = data['releases']
        added = set()
        for index, apk in enumerate(args.apk):
            adjacent = apk.with_name('build-manifest.json')
            audit = args.manifest[index] if args.manifest else adjacent if adjacent.exists() else None
            item = release(apk, audit, args, notes)
            key = item['platform'] + ':' + item['channel']
            require(key not in added, 'Duplicate channel ' + key)
            if key in rows:
                old = rows[key]
                require(item['versionCode'] > old['versionCode'], 'Non-increasing versionCode for ' + key)
                require(old['packageId'] == item['packageId'] and old['signingCertSha256'].lower() == CERT, 'Changed package or signer for ' + key)
            added.add(key)
            rows[key] = item
            print(key, item['versionCode'], item['size'], item['sha256'])
        payload = (json.dumps(data, indent=2, ensure_ascii=False, sort_keys=True, allow_nan=False) + '\n').encode('utf-8')
        require(len(payload) <= 256 * 1024 and args.out.suffix.lower() == '.json', 'Check output name or manifest size')
        args.out.parent.mkdir(parents=True, exist_ok=True)
        args.out.write_bytes(payload)
        asset = str(args.out) if args.out.name == 'releases.json' else str(args.out.with_name('releases.json'))
        if asset != str(args.out):
            print('Before upload copy the output to', asset)
        cmd = ['gh', 'release', 'create', args.tag, '--repo', args.repo, '--latest', '--title', args.tag]
        cmd += ['--notes-file', str(args.notes_file)] if args.notes_file else ['--notes', notes]
        print('Manual command only (POSIX shell):')
        print(shlex.join(cmd + [asset] + [str(a) for a in args.apk]))
    except (ValueError, KeyError, AttributeError, TypeError, OSError, struct.error, zipfile.BadZipFile, ET.ParseError) as exc:
        p.error(str(exc))


if __name__ == '__main__':
    main()
