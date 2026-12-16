#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Plist patching utility with direct device firmware identification."""

import os
import re
import sys
import base64
import plistlib
import argparse
import subprocess
from pathlib import Path
from typing import Dict, Optional, Tuple, Any

# Offset patches for newer iOS versions — patching inside <key>CacheData</key><data>...</data>
OFFSET_PATCHES: Dict[str, Dict[str, int]] = {
    '18.6': {'offset': 0x15C0, 'value': 0x01},
    '18.6.0': {'offset': 0x15C0, 'value': 0x01},
    '18.6.1': {'offset': 0x15C0, 'value': 0x01},
    '18.6.2': {'offset': 0x15C0, 'value': 0x01},
    '18.7': {'offset': 0x15C0, 'value': 0x01},
    '18.7.0': {'offset': 0x15C0, 'value': 0x01},
    '18.7.1': {'offset': 0x15C0, 'value': 0x01},
    '18.7.2': {'offset': 0x15C0, 'value': 0x01},
    '26': {'offset': 0x16CB, 'value': 0x01},
    '26.0': {'offset': 0x16CB, 'value': 0x01},
    '26.0.1': {'offset': 0x16CB, 'value': 0x01},
    '26.1': {'offset': 0x16CB, 'value': 0x01},
}

# Legacy pattern-based patches for iOS 15–18.5
LEGACY_PATTERNS = {
    'iPhone': bytes([
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
    ]),
    'iPad': bytes([
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
    ])
}
D0_SEQ = bytes([0xD0, 0x07, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00])
MIN_OFFSET = 0x700


def normalize_version(version: Optional[str]) -> str:
    """Normalize iOS version string for comparison."""
    if not version:
        return ''
    v = version.strip().lower()
    v = re.sub(r'\.0+(?=\.|$)', '', v)
    v = v.rstrip('.') 
    return v


def is_supported_offset_version(version: Optional[str]) -> Tuple[bool, Optional[str]]:
    """Check if version matches offset-patchable versions. Returns (is_match, matched_key)."""
    if not version:
        return False, None
    v = normalize_version(version)
    for key in OFFSET_PATCHES:
        if v == normalize_version(key) or v.startswith(normalize_version(key) + '.'):
            return True, key
    return False, None


def read_connected_device_info(udid: Optional[str] = None) -> Dict[str, str]:
    """Read one fresh identity response from the selected device; no build lookup."""
    tool_dir = Path(__file__).resolve().parent

    def run(name, arguments):
        result = subprocess.run(
            [str(tool_dir / name), *arguments], capture_output=True, text=True,
            encoding='utf-8', errors='replace', timeout=10,
            creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        if result.returncode != 0:
            raise OSError(f"{name} failed: {result.stderr.strip() or result.stdout.strip()}")
        return result.stdout

    def valid_id(value):
        return re.fullmatch(r'(?:[0-9a-fA-F]{40}|[0-9a-fA-F]{8}-[0-9a-fA-F]{16})', value) is not None

    if udid is None:
        devices = {line.strip().lower() for line in run('idevice_id.exe', ['-l']).splitlines() if valid_id(line.strip())}
        if len(devices) != 1:
            raise ValueError('Firmware detection requires exactly one selected device.')
        udid = devices.pop()
    if not valid_id(udid):
        raise ValueError('A valid selected device identifier is required.')
    values = {}
    for line in run('ideviceinfo.exe', ['-u', udid]).splitlines():
        key, separator, value = line.partition(':')
        if separator:
            key = key.strip()
            if key in values and key in ('ProductType', 'ProductVersion', 'BuildVersion', 'UniqueDeviceID'):
                raise ValueError('Duplicate device firmware identity fields.')
            values[key] = value.strip()
    if values.get('UniqueDeviceID', '').lower() != udid.lower():
        raise ValueError('The firmware response does not match the selected device.')
    extract_device_info(b'', '', values)  # Validate the returned identity before using it.
    return values


def extract_device_info(content: bytes, filename: str, device_values: Optional[Dict[str, str]] = None) -> Dict[str, Any]:
    """Use authoritative device values, or explicit offline plist fields, without byte-pattern guesses."""
    empty = {'device_model': None, 'ios_version': None, 'build_version': None, 'device_type': None, 'found_builds': []}
    if device_values is None:
        try:
            fields = plistlib.loads(content)
            if not isinstance(fields, dict):
                return empty
            return extract_device_info(b'', '', fields)
        except (ValueError, TypeError, plistlib.InvalidFileException):
            return empty
    model = device_values.get('ProductType', '')
    version = device_values.get('ProductVersion', '')
    build = device_values.get('BuildVersion', '')
    if not isinstance(model, str) or not re.fullmatch(r'[A-Za-z]+[0-9]+,[0-9]+', model):
        raise ValueError('The device did not report a valid ProductType.')
    if not isinstance(version, str) or not re.fullmatch(r'[0-9]+(?:\.[0-9]+){1,3}', version):
        raise ValueError('The device did not report a valid ProductVersion.')
    if not isinstance(build, str) or not re.fullmatch(r'[A-Za-z0-9]{3,64}', build):
        raise ValueError('The device did not report a valid BuildVersion.')
    family = device_values.get('DeviceClass', '')
    if not isinstance(family, str) or not re.fullmatch(r'[A-Za-z]+', family):
        family = re.match(r'[A-Za-z]+', model).group(0)
    return {'device_model': model, 'ios_version': version, 'build_version': build,
            'device_type': family, 'found_builds': [build]}


def patch_cache_data(data: bytearray, offset: int, value: int) -> bool:
    """Patch specific offset inside CacheData binary blob."""
    if offset >= len(data):
        return False
    if data[offset] == value:
        return True  # Already patched
    data[offset] = value
    return True


def patch_plist_offset(content: bytes, version_key: str) -> Tuple[bool, str, bytes]:
    """
    Patch plist using offset method inside <key>CacheData</key><data>...</data>.
    Returns (success, message, patched_content).
    """
    patch_info = OFFSET_PATCHES.get(version_key)
    if not patch_info:
        return False, f"No offset patch defined for {version_key}", content

    offset = patch_info['offset']
    value = patch_info['value']

    # Try XML plist first
    try:
        plist_data = plistlib.loads(content)
        if 'CacheData' in plist_data and isinstance(plist_data['CacheData'], bytes):
            cache = bytearray(plist_data['CacheData'])
            if patch_cache_data(cache, offset, value):
                plist_data['CacheData'] = bytes(cache)
                return True, f"✓ Patched offset 0x{offset:X} → 0x{value:02X} in CacheData", plistlib.dumps(plist_data)
            else:
                return False, f"✗ Offset 0x{offset:X} out of bounds (CacheData size: {len(plist_data['CacheData'])})", content
    except Exception:
        pass

    # Fallback: raw XML parsing for <key>CacheData</key><data>...</data>
    try:
        # Match <key>CacheData</key> followed by <data>...</data>
        pattern = rb'(<key>CacheData</key>\s*<data>\s*)([A-Za-z0-9+/=\s]*)(\s*</data>)'
        match = re.search(pattern, content, re.DOTALL)
        if match:
            prefix, b64_data, suffix = match.groups()
            # Decode base64, removing whitespace
            clean_b64 = re.sub(rb'\s+', b'', b64_data)
            decoded = bytearray(base64.b64decode(clean_b64))
            
            if offset >= len(decoded):
                return False, f"✗ Offset 0x{offset:X} out of bounds (CacheData decoded size: {len(decoded)})", content
            
            if patch_cache_data(decoded, offset, value):
                # Re-encode with line breaks every 76 chars (standard base64)
                reencoded = base64.b64encode(bytes(decoded))
                formatted = b'\n\t' + re.sub(r'(.{1,76})', r'\1\n\t', reencoded.decode()).strip() + '\n\t'
                new_content = content[:match.start()] + prefix + formatted.encode() + suffix + content[match.end():]
                return True, f"✓ Raw XML: patched offset 0x{offset:X} → 0x{value:02X} in CacheData", new_content
    except Exception as e:
        pass

    return False, f"✗ Could not locate or patch CacheData section", content


def patch_plist_legacy(content: bytes, device_type: str, ios_version: str) -> Tuple[bool, str, bytes]:
    """Legacy pattern-based patching for iOS 15–18.5."""
    is_ios18 = bool(re.match(r'^18(\.[0-5])?(\.|$)', ios_version or ''))
    pattern = LEGACY_PATTERNS.get(device_type, LEGACY_PATTERNS['iPhone'])
    
    patched = False
    match_count = 0
    pos = 0
    result = bytearray(content)

    while (pos := result.find(D0_SEQ, pos)) != -1:
        if pos < MIN_OFFSET:
            pos += 1
            continue
        pat_pos = result.rfind(pattern, 0, pos)
        if pat_pos != -1:
            match_count += 1
            patch_len = 8 if is_ios18 else 16
            result[pat_pos:pat_pos + patch_len] = b'\x00' * patch_len
            patched = True
            if is_ios18:
                break
        pos += 1

    if patched:
        return True, f"✓ Legacy patch applied ({match_count} matches, {1 if is_ios18 else match_count} patched)", bytes(result)
    return False, "✗ No legacy pattern matches found", content


def process_plist(file_path: str, output_dir: Optional[str] = None, force_offset: bool = False,
                  device_values: Optional[Dict[str, str]] = None) -> Dict[str, Any]:
    """Main processing function."""
    result = {
        'success': False,
        'message': '',
        'output_path': None,
        'device_info': {},
        'logs': []
    }

    try:
        with open(file_path, 'rb') as f:
            content = f.read()
    except Exception as e:
        result['message'] = f"❌ Failed to read file: {e}"
        return result

    filename = os.path.basename(file_path)
    try:
        values = read_connected_device_info() if device_values is None else device_values
        info = extract_device_info(content, filename, values)
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        result['message'] = f"Device firmware query failed: {error}"
        return result
    result['device_info'] = info
    log = result['logs']
    
    log.append(f"=== Processing: {filename} ===")
    log.append(f"Device: {info['device_type']} | Model: {info['device_model'] or 'unknown'}")
    log.append(f"Detected iOS: {info['ios_version'] or 'NOT DETECTED'}")
    log.append(f"Device build: {info['build_version']}")

    # Check for offset-patchable versions first
    is_offset_version, matched_key = is_supported_offset_version(info['ios_version'])
    
    
    if is_offset_version:
        log.append(f"→ Using OFFSET patching for {matched_key}")
        success, msg, patched_content = patch_plist_offset(content, matched_key)
        result['success'] = success
        result['message'] = msg
        log.append(msg)
        
        if success and output_dir:
            model_folder = (info['device_model'] or 'Unknown-Model').replace(',', '-')
            version_folder = info['ios_version'] or 'Unknown'
            save_dir = Path(output_dir) / model_folder / version_folder
            save_dir.mkdir(parents=True, exist_ok=True)
            save_path = save_dir / 'com.apple.MobileGestalt.plist'
            
            if save_path.exists():
                result['message'] = f"⚠️ File already exists: {save_path}"
            else:
                try:
                    with open(save_path, 'wb') as f:
                        f.write(patched_content)
                    result['output_path'] = str(save_path)
                    result['message'] = f"🎉 Successfully patched & saved!"
                except Exception as e:
                    result['message'] = f"❌ Failed to save: {e}"
        elif success:
            result['output_path'] = 'stdout'
            
    elif tuple(int(part) for part in info['ios_version'].split('.')[:2]) >= (15, 0) and tuple(int(part) for part in info['ios_version'].split('.')[:2]) < (18, 6):
        # Try legacy patching for older versions
        log.append(f"→ Using LEGACY pattern patching for iOS {info['ios_version']}")
        success, msg, patched_content = patch_plist_legacy(content, info['device_type'], info['ios_version'])
        result['success'] = success
        result['message'] = msg
        log.append(msg)
        
        if success and output_dir:
            
            model_folder = (info['device_model'] or 'Unknown-Model').replace(',', '-')
            version_folder = info['ios_version'] or f'Unknown-{matched_key}'
            save_dir = Path(output_dir) / model_folder / version_folder
            save_dir.mkdir(parents=True, exist_ok=True)
            save_path = save_dir / 'com.apple.MobileGestalt.plist'
            
            
            if save_path.exists():
                result['message'] = f"⚠️ File already exists: {save_path}"
                log.append(result['message'])
            else:
                try:
                    with open(save_path, 'wb') as f:
                        f.write(patched_content)
                    result['output_path'] = str(save_path)
                    result['message'] = f"🎉 Successfully patched & saved!"
                    log.append(result['message'])
                except Exception as e:
                    result['message'] = f"❌ Patch applied but failed to save: {e}"
                    log.append(result['message'])
    else:
        result['message'] = f"❌ No patching method available for iOS {info['ios_version'] or 'unknown'}"
        log.append(result['message'])

    return result


def main():
    """Read firmware from the selected connected device before choosing an existing patch method."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('input', help='Input plist file')
    parser.add_argument('--udid', help='Selected device identifier; otherwise exactly one connected device is required')
    args = parser.parse_args()
    input_path = os.path.expanduser(os.path.expandvars(args.input))
    
    
    script_dir = os.path.dirname(os.path.abspath(__file__))
    output_dir = os.path.join(script_dir, 'Maker')
    
    if not os.path.isfile(input_path):
        print(f"❌ File not found: {input_path}", file=sys.stderr)
        sys.exit(1)
    
    try:
        device_values = read_connected_device_info(args.udid)
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        print(f"Device firmware query failed: {error}", file=sys.stderr)
        sys.exit(1)
    result = process_plist(input_path, output_dir, device_values=device_values)
    
    # Output results
    for line in result['logs']:
        print(line)
    
    status_icon = '✅' if result['success'] else '❌'
    print(f"\n{status_icon} {result['message']}")
    
    if result['output_path']:
        print(f"📁 Output: {result['output_path']}")
    
    sys.exit(0 if result['success'] else 1)

if __name__ == '__main__':
    main()
