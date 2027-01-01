"""Rekey an extracted HCA for recovery regression checks; never edits the source."""
from pathlib import Path
import struct

root = Path('artifacts/hca-key-fixtures')
source = (root / 'source.hca').read_bytes()
header_size = int.from_bytes(source[6:8], 'big')
header = bytes(b & 127 for b in source[:header_size])
codec = header.find(b'comp')
if codec < 0:
    codec = header.index(b'dec\0')
frame_size = int.from_bytes(source[codec + 4:codec + 6], 'big')
fmt = header.index(b'fmt\0')
frame_count = int.from_bytes(source[fmt + 8:fmt + 12], 'big')

def table(key):
    kc = ((key - 1) & ((1 << 64) - 1)).to_bytes(8, 'little')
    seed = [kc[1], kc[1]^kc[6], kc[2]^kc[3], kc[2], kc[2]^kc[1], kc[3]^kc[4], kc[3], kc[3]^kc[2],
            kc[4]^kc[5], kc[4], kc[4]^kc[3], kc[5]^kc[6], kc[5], kc[5]^kc[4], kc[6]^kc[1], kc[6]]
    def row(k):
        state, result = k >> 4, []
        for _ in range(16):
            state = (state * (((k & 1) << 3) | 5) + ((k & 14) | 1)) & 15
            result.append(state)
        return result
    base = [(hi << 4) | lo for hi, s in zip(row(kc[0]), seed) for lo in row(s)]
    return bytes([0] + [base[(i * 17) & 255] for i in range(1, 257) if base[(i * 17) & 255] not in (0, 255)] + [255])

def crc16(data):
    value = 0
    for b in data:
        value ^= b << 8
        for _ in range(8):
            value = ((value << 1) ^ (0x8005 if value & 0x8000 else 0)) & 65535
    return value

def rekey(key):
    inverse = bytearray(256)
    for i, b in enumerate(table(key)):
        inverse[b] = i
    mapping = bytes(inverse[b] for b in table(0x00DF4ED46995B1BC))
    result = bytearray(source)
    for start in range(header_size, header_size + frame_count * frame_size, frame_size):
        end = start + frame_size
        assert end <= len(source)
        result[start + 2:end - 2] = result[start + 2:end - 2].translate(mapping)
        result[end - 2:end] = crc16(result[start:end - 2]).to_bytes(2, 'big')
    return result

unknown = 0x005AB197E2034D68
(root / 'unknown.hca').write_bytes(rekey(unknown))
subkey = 0x1234
effective = unknown * ((subkey << 16) | ((~subkey + 2) & 65535)) & ((1 << 64) - 1)
hca = rekey(effective)
awb = bytearray(32)
struct.pack_into('<4sBBHIHHHII', awb, 0, b'AFS2', 1, 4, 2, 1, 32, subkey, 0, 32, 32 + len(hca))
(root / 'unknown-subkey.awb').write_bytes(awb + hca)
print('Created unknown-key HCA and AWB subkey=0x1234 fixtures')
