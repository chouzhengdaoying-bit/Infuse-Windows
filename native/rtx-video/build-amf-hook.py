"""Build the AMD D3D11 hook using AMF headers and patched libplacebo ABI 375."""
from pathlib import Path
import argparse
import os
import re
import shutil
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
for name in ("amf", "msvc", "placebo", "output"):
    parser.add_argument("--" + name, type=Path, required=True)
parser.add_argument("--probe", action="store_true", help="Also build the grayscale/VideoSR probe")
args = parser.parse_args()
out = args.output.resolve()
out.mkdir(parents=True, exist_ok=True)
vc = max((args.msvc.resolve() / "VC/Tools/MSVC").iterdir())
kits = args.msvc.resolve() / "Windows Kits/10"
version = max((kits / "Include").iterdir()).name
env = os.environ.copy()
env["PATH"] = str(vc / "bin/Hostx64/x64") + os.pathsep + env["PATH"]
env["INCLUDE"] = ";".join(map(str, (vc / "include", kits / "Include" / version / "ucrt", kits / "Include" / version / "shared", kits / "Include" / version / "um")))
env["LIB"] = ";".join(map(str, (vc / "lib/x64", kits / "Lib" / version / "ucrt/x64", kits / "Lib" / version / "um/x64")))
headers = out / "include"
# Copy only the AMF/libplacebo trees; MinGW's Windows headers must not shadow MSVC's.
shutil.copytree(args.amf.resolve() / "AMF", headers / "AMF", dirs_exist_ok=True)
shutil.copytree(args.placebo.resolve() / "include/libplacebo", headers / "libplacebo", dirs_exist_ok=True)

def tool(name, *arguments):
    result = subprocess.run([str(vc / "bin/Hostx64/x64" / (name + ".exe")), *map(str, arguments)], cwd=out, env=env, capture_output=True, text=True, errors="replace")
    print(result.stdout, result.stderr)
    result.check_returncode()
    return result.stdout

dll = args.placebo.resolve() / "bin/libplacebo-375.dll"
exports = tool("dumpbin", "/nologo", "/exports", dll)
names = re.findall(r"^\s+\d+\s+[0-9A-F]+\s+[0-9A-F]+\s+(pl_\w+)", exports, re.M)
if not names:
    raise RuntimeError("No libplacebo exports found")
(out / "libplacebo.def").write_text("LIBRARY " + dll.name + "\nEXPORTS\n" + "\n".join(names))
tool("lib", "/nologo", "/machine:x64", "/def:libplacebo.def", "/out:libplacebo.lib")
common = ("/nologo", "/std:c++20", "/utf-8", "/O2", "/MT", "/EHsc", "/DNOMINMAX", "/I" + str(headers))
source = Path(__file__).resolve().parent
libraries = ("/link", "/LIBPATH:" + str(out), "libplacebo.lib", "d3d11.lib", "dxgi.lib", "user32.lib", "ole32.lib")
tool("cl", *common, source / "WinfuseAmfHook.cpp", "/LD", "/Fe:winfuse-amf.dll", *libraries)
if args.probe:
    tool("cl", *common, source / "AmfProbe.cpp", "/Fe:amf-probe.exe", *libraries)
print("Built AMD hook. Use the existing libplacebo runtime dependencies and AMD's installed amfrt64.dll.")
