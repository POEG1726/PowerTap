"""Read the PowerTap shared memory (v1) from Python. Standard library only.

    python read_shm.py            # print a line every second
    python read_shm.py --once     # print one sample and exit
    python read_shm.py --local    # use Local\\PowerTap (service running in a console)

Layout: host/include/powertap_shm.h, fields: docs/shared-memory.md.

Note: mmap.mmap(-1, 4096, tagname=...) does not work here. Python opens the name with CreateFileMapping, which asks
for more access than the read-only permission Everyone has on Global\\PowerTap, and fails with "Access is denied".
OpenFileMappingW(FILE_MAP_READ) + MapViewOfFile asks only for read access.
"""
import ctypes
import struct
import sys
import time
from ctypes import wintypes

GLOBAL_NAME = 'Global\\PowerTap'
LOCAL_NAME = 'Local\\PowerTap'
SIZE = 4096
MAGIC = 0x50415450
FILE_MAP_READ = 0x0004

HEADER = struct.Struct('<IHHIIQ')                  # magic, version, header_size, total_size, seq, update_count
DATA = struct.Struct('<qQII9diI32s16s6s6s4x')      # 168 bytes, see PowerTapShmData
SEQ_OFFSET = 12

FLAGS = ['online', 'lan', 'ble', 'relay_on', 'overcurrent', 'no_load', 'reverse', 'stale']

kernel32 = ctypes.WinDLL('kernel32', use_last_error=True)
kernel32.OpenFileMappingW.restype = wintypes.HANDLE
kernel32.OpenFileMappingW.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.LPCWSTR]
kernel32.MapViewOfFile.restype = ctypes.c_void_p
kernel32.MapViewOfFile.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.DWORD, wintypes.DWORD, ctypes.c_size_t]


def open_view(name):
    """Returns the address of a read-only view, or None when the mapping does not exist."""
    handle = kernel32.OpenFileMappingW(FILE_MAP_READ, False, name)
    if not handle:
        return None
    view = kernel32.MapViewOfFile(handle, FILE_MAP_READ, 0, 0, SIZE)
    if not view:
        raise ctypes.WinError(ctypes.get_last_error())
    return view  # the handle and view live until the process exits


def read_seq(base):
    return ctypes.c_uint32.from_address(base + SEQ_OFFSET).value


def read_sample(base, retries=8):
    """Sequence-lock read. Returns (header, data) or None while nothing consistent is available."""
    for _ in range(retries):
        s1 = read_seq(base)
        if s1 & 1:  # the writer is in the middle of an update
            time.sleep(0.001)
            continue
        raw = ctypes.string_at(base, SIZE)  # copy; x86/x64 keeps loads in order, so seq is read before the copy
        s2 = read_seq(base)
        if s1 != s2:
            continue
        header = HEADER.unpack_from(raw, 0)
        magic, version, header_size, _total, _seq, update_count = header
        if magic != MAGIC or version != 1 or update_count == 0:
            return None
        return header, DATA.unpack_from(raw, header_size)
    return None


def text(b):
    return b.split(b'\0', 1)[0].decode('utf-8', 'replace')


def describe(data):
    (pc_ms, uptime_ms, dev_seq, flags, v, i, i_fast, p, s, pf, hz, wh, temp, rssi, status,
     fw, ip, mac, ble) = data
    names = [n for bit, n in enumerate(FLAGS) if flags & (1 << bit)]
    age = time.time() - pc_ms / 1000
    return (f'{p:8.1f} W  {v:6.1f} V  {i:6.3f} A  PF {pf:4.2f}  {hz:5.2f} Hz  {wh:10.1f} Wh  '
            f'{temp:4.1f} C  rssi {rssi}  seq {dev_seq}  age {age:4.1f}s  [{",".join(names)}]  '
            f'fw {text(fw)}  ip {text(ip)}  mac {mac.hex(":")}  ble {ble.hex(":")}  status 0x{status:X}')


def main():
    names = [LOCAL_NAME] if '--local' in sys.argv else [GLOBAL_NAME, LOCAL_NAME]
    base = None
    for name in names:
        base = open_view(name)
        if base:
            print(f'opened {name}')
            break
    if not base:
        print('PowerTap service is not running (no shared memory found).')
        return 1
    last = None
    while True:
        result = read_sample(base)
        if result is None:
            print('no sample yet')
        else:
            header, data = result
            if header[5] != last:  # update_count: only print new samples
                last = header[5]
                print(describe(data))
        if '--once' in sys.argv:
            return 0
        time.sleep(1)


if __name__ == '__main__':
    sys.exit(main())
