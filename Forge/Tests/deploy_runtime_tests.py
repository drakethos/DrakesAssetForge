#!/usr/bin/env python3
"""Installs what the DrakesForge-Runtime TestLab suite needs into a Valheim mod profile.

  - the Debug Forge Runtime (test hooks) into <profile>/BepInEx/plugins/DrakeMods-DrakesForgeRuntime/
  - the suite into <profile>/BepInEx/config/DrakesTestLab/suites/DrakesForge-Runtime/
  - the test packs (Forge/Tests/packs/*) and the samples into the Forge push folder (~/.local/share/DrakesAssetForge/Push)

The DLL is replaced as a new file (never written through), so a Gale-installed copy hard-linked into Gale's package
cache is not changed. The previous DLL is kept as DrakesForgeRuntime.dll.before-tests next to it (put back with --restore).

  deploy_runtime_tests.py --profile-path ~/.local/share/com.kesomannen.gale/valheim/profiles/drakeTest
  deploy_runtime_tests.py --make-minimal ~/Modding/Vahleim/Profiles/forgeNoJotunn --from <a profile with TestLab>
  deploy_runtime_tests.py --profile-path <profile> --restore      # put the runtime DLL back, remove suite and test packs

--make-minimal builds a profile with only BepInEx (core + config), DrakesTestLab and Forge Runtime: no Jotunn, nothing
else. Run it inside a Valheim queue turn when the profile is the one the game uses.
"""
import argparse
import os
import shutil
import sys
from pathlib import Path

FORGE = Path(__file__).resolve().parents[1]
DLL = FORGE / "Runtime" / "bin" / "Debug" / "DrakesForgeRuntime.dll"
SUITE = FORGE / "Tests" / "suites" / "DrakesForge-Runtime"
PACKS = FORGE / "Tests" / "packs"
SAMPLES = FORGE / "samples"
PUSH = Path(os.environ.get("XDG_DATA_HOME") or Path.home() / ".local" / "share") / "DrakesAssetForge" / "Push"
RUNTIME_FOLDER = "DrakeMods-DrakesForgeRuntime"
BACKUP = "DrakesForgeRuntime.dll.before-tests"


def replace_file(src: Path, dst: Path) -> None:
    """New inode at dst (unlink first): a hard-linked original elsewhere is left as it was."""
    dst.parent.mkdir(parents=True, exist_ok=True)
    if dst.exists() or dst.is_symlink():
        dst.unlink()
    shutil.copy2(src, dst)


def copy_tree(src: Path, dst: Path) -> None:
    if dst.exists():
        shutil.rmtree(dst)
    shutil.copytree(src, dst)


def deploy(profile: Path) -> None:
    if not DLL.exists():
        sys.exit(f"no Debug build at {DLL} (dotnet msbuild Forge/Runtime/Forge.Runtime.csproj -p:Configuration=Debug -p:ProfileName=)")
    plugins = profile / "BepInEx" / "plugins"
    if not plugins.is_dir():
        sys.exit(f"{profile} has no BepInEx/plugins")
    target = plugins / RUNTIME_FOLDER / "DrakesForgeRuntime.dll"
    backup = target.with_name(BACKUP)
    if target.exists() and not backup.exists():
        replace_file(target, backup)
    replace_file(DLL, target)
    manifest = target.with_name("manifest.json")
    if not manifest.exists():
        manifest.write_text('{"name": "DrakesForgeRuntime", "version_number": "0.4.0", "author": "DrakeMods", '
                            '"description": "Forge Runtime (test build)", "website_url": "", "dependencies": []}\n')

    suites = profile / "BepInEx" / "config" / "DrakesTestLab" / "suites"
    suites.mkdir(parents=True, exist_ok=True)
    copy_tree(SUITE, suites / SUITE.name)

    PUSH.mkdir(parents=True, exist_ok=True)
    for pack in sorted(p for p in PACKS.iterdir() if (p / "forgepack.json").exists()):
        copy_tree(pack, PUSH / pack.name)
    for pack in sorted(p for p in SAMPLES.iterdir() if (p / "forgepack.json").exists()):
        if not (PUSH / pack.name).exists():
            copy_tree(pack, PUSH / pack.name)
    print(f"Deployed: runtime -> {target}\n          suite -> {suites / SUITE.name}\n          packs -> {PUSH}")


def restore(profile: Path) -> None:
    target = profile / "BepInEx" / "plugins" / RUNTIME_FOLDER / "DrakesForgeRuntime.dll"
    backup = target.with_name(BACKUP)
    if backup.exists():
        if target.exists():
            target.unlink()
        backup.rename(target)
        print(f"Runtime DLL put back from {backup.name}")
    suite = profile / "BepInEx" / "config" / "DrakesTestLab" / "suites" / SUITE.name
    if suite.exists():
        shutil.rmtree(suite)
    for pack in PACKS.iterdir():
        if (PUSH / pack.name).exists():
            shutil.rmtree(PUSH / pack.name)
    print("Suite and test packs removed.")


def make_minimal(path: Path, source: Path) -> None:
    src = source / "BepInEx"
    if not (src / "core" / "BepInEx.Preloader.dll").exists():
        sys.exit(f"{source} has no BepInEx/core")
    testlab = next((p for p in (src / "plugins").iterdir() if p.name.endswith("DrakesTestLab")), None)
    if testlab is None:
        sys.exit(f"{source} has no DrakesTestLab plugin")
    if path.exists():
        shutil.rmtree(path)
    dst = path / "BepInEx"
    shutil.copytree(src / "core", dst / "core")
    (dst / "plugins").mkdir(parents=True)
    (dst / "patchers").mkdir()
    shutil.copytree(testlab, dst / "plugins" / testlab.name)
    skip = next((p for p in (src / "plugins").iterdir() if "Skip_Intro" in p.name), None)
    if skip is not None:
        shutil.copytree(skip, dst / "plugins" / skip.name)
    config = dst / "config"
    config.mkdir()
    for f in (src / "config").glob("*.cfg"):
        if f.name.lower().startswith(("bepinex", "com.drakemods.testlab", "drakestestlab", "com.drakemods.forgeruntime")):
            shutil.copy2(f, config / f.name)
    lab = src / "config" / "DrakesTestLab"
    if lab.is_dir():
        shutil.copytree(lab, config / "DrakesTestLab", ignore=shutil.ignore_patterns("results*", "*.log"))
        suites = config / "DrakesTestLab" / "suites"
        for s in suites.iterdir():
            if s.is_dir() and not s.name.startswith("_") and s.name != SUITE.name:
                shutil.rmtree(s)
    (dst / "plugins" / RUNTIME_FOLDER).mkdir()
    print(f"Minimal profile (BepInEx + TestLab, no Jotunn) at {path}; plugins: "
          + ", ".join(sorted(p.name for p in (dst / "plugins").iterdir())))


def main() -> None:
    a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    a.add_argument("--profile-path", type=Path)
    a.add_argument("--restore", action="store_true")
    a.add_argument("--make-minimal", type=Path)
    a.add_argument("--from", dest="source", type=Path)
    args = a.parse_args()
    if args.make_minimal:
        if not args.source:
            sys.exit("--make-minimal needs --from <profile with BepInEx and DrakesTestLab>")
        make_minimal(args.make_minimal.expanduser(), args.source.expanduser())
        deploy(args.make_minimal.expanduser())
        return
    if not args.profile_path:
        sys.exit("--profile-path is required")
    if args.restore:
        restore(args.profile_path.expanduser())
    else:
        deploy(args.profile_path.expanduser())


if __name__ == "__main__":
    main()
