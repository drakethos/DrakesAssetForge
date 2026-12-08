"""Packs a folder as a .tar.gz with the given files marked executable (zip from Windows would lose the bit).

    python make-tarball.py <folder> <out.tar.gz> <top-level folder name> <executable> [<executable> ...]
"""
import os
import sys
import tarfile

folder, out, top, *executables = sys.argv[1:]


def mode(info: tarfile.TarInfo) -> tarfile.TarInfo:
    name = info.name.split("/", 1)[1] if "/" in info.name else ""
    info.mode = 0o755 if info.isdir() or name in executables else 0o644
    info.uid = info.gid = 0
    info.uname = info.gname = ""
    return info


with tarfile.open(out, "w:gz") as tar:
    tar.add(folder, arcname=top, filter=mode)
print(f"wrote {out} ({os.path.getsize(out):,} bytes)")
