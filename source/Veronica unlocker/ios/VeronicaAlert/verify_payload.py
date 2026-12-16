"""Verify actual arm64 iOS load commands, exported entry point and signed pages."""
from pathlib import Path
import hashlib
import json
import plistlib
import struct

root = Path(__file__).resolve().parent
reports = []
for name, kind in [('VeronicaCompletion.dylib', 6), ('VeronicaAlertHost', 2)]:
    data = (root / 'bin' / name).read_bytes()
    header = struct.unpack_from('<8I', data)
    assert header[0] == 0xfeedfacf and header[1] == 0x0100000c and header[3] == kind
    cursor, commands, sections, dependencies = 32, {}, [], []
    for _ in range(header[4]):
        command, size = struct.unpack_from('<II', data, cursor)
        assert size >= 8 and cursor + size <= len(data)
        commands[command] = cursor
        if command == 0xc:
            offset = struct.unpack_from('<I', data, cursor + 8)[0]
            dependencies.append(data[cursor + offset:cursor + size].split(b'\0')[0].decode())
        if command == 0x19:
            for i in range(struct.unpack_from('<I', data, cursor + 64)[0]):
                sections.append(data[cursor + 72 + i * 80:cursor + 88 + i * 80].split(b'\0')[0].decode())
        cursor += size
    assert set(dependencies) == {'/usr/lib/libSystem.B.dylib'}, dependencies
    platform, minimum = struct.unpack_from('<II', data, commands[0x32] + 8)
    assert platform == 2 and minimum == 0x000f0000, (platform, minimum)
    if kind == 6:
        for marker in [b'SBUserNotificationAllowInSetupKey', b'SBUserNotificationDisplayActionButtonOnLockScreen',
                       b'SBUserNotificationHideButtonsInAwayView', b'The operation completed successfully.', b'OK']:
            assert marker in data, (name, 'missing alert behavior', marker)
        assert '__mod_init_func' in sections
        symoff, count, stroff, _ = struct.unpack_from('<4I', data, commands[2] + 8)
        exports = []
        for i in range(count):
            index, symbol_type, _, _, _ = struct.unpack_from('<IBBHQ', data, symoff + 16 * i)
            if symbol_type & 0xf == 0xf:
                exports.append(data[stroff + index:].split(b'\0')[0].decode())
        assert '_VeronicaShowCompletion' in exports
    else:
        assert 0x80000028 in commands, 'Missing executable main entry'
    sigoff, sigsize = struct.unpack_from('<II', data, commands[0x1d] + 8)
    assert sigoff + sigsize <= len(data)
    magic, _, entries = struct.unpack_from('>3I', data, sigoff)
    assert magic == 0xfade0cc0
    directories, entitlements = [], None
    for i in range(entries):
        slot, offset = struct.unpack_from('>II', data, sigoff + 12 + i * 8)
        base = sigoff + offset
        magic, length = struct.unpack_from('>II', data, base)
        if magic == 0xfade7171:
            entitlements = plistlib.loads(data[base + 8:base + length])
        if magic != 0xfade0c02:
            continue
        hash_offset, _, special, count, limit = struct.unpack_from('>5I', data, base + 16)
        hash_size, hash_type, _, page_power = struct.unpack_from('>4B', data, base + 36)
        algorithm = {1: 'sha1', 2: 'sha256', 3: 'sha256', 4: 'sha384'}[hash_type]
        page = 1 << page_power
        assert limit == sigoff and count == (limit + page - 1) // page
        for index in range(count):
            actual = hashlib.new(algorithm, data[index * page:min((index + 1) * page, limit)]).digest()[:hash_size]
            expected = data[base + hash_offset + index * hash_size:base + hash_offset + (index + 1) * hash_size]
            assert actual == expected, (name, 'signed page', index)
        directories.append({'Hash': algorithm, 'VerifiedPages': count})
    assert directories
    if kind == 2:
        expected = plistlib.loads((root / 'Host.entitlements.plist').read_bytes())
        assert entitlements == expected
    reports.append({'File': name, 'Architecture': 'arm64', 'MinimumIOS': '15.0',
                    'Dependencies': dependencies, 'SignedPages': directories,
                    'SHA256': hashlib.sha256(data).hexdigest()})
print(json.dumps(reports, indent=2))
