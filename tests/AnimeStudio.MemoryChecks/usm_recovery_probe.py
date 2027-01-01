"""Inspect the upstream USM recovery ABI without modifying input game files."""
import ctypes as c
import json
import sys
import time
from pathlib import Path

class Candidate(c.Structure):
    _fields_ = [('key', c.c_uint64), ('score', c.c_float), ('sources', c.c_uint32),
                ('evidence', c.c_uint32), ('unknown_bits', c.c_uint32), ('equivalents', c.c_uint32)]

lib = c.CDLL(str(Path('AnimeStudio.Libraries/cricodecs/AnimeStudio.CriCodecs.dll').resolve()))
lib.as_cri_usm_recover.argtypes = [c.c_char_p, c.POINTER(Candidate), c.c_int, c.c_char_p, c.c_int]
lib.as_cri_usm_recover.restype = c.c_int
for path in sys.argv[1:]:
    rows, error = (Candidate * 10)(), c.create_string_buffer(4096)
    start = time.monotonic()
    count = lib.as_cri_usm_recover(str(Path(path).resolve()).encode(), rows, len(rows), error, len(error))
    print(json.dumps({'file': path, 'seconds': time.monotonic() - start, 'count': count,
        'error': error.value.decode(errors='replace'),
        'candidates': [{'key': f'{r.key:016X}', 'score': r.score, 'evidence': r.evidence} for r in rows[:max(0, count)]]}, ensure_ascii=False), flush=True)
