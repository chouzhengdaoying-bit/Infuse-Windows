# Read-only NFSv4 transport

libnfs commit `7613236464317bee2d9636f087f995148de4db27` from
https://github.com/sahlberg/libnfs is included as an unmodified source archive
in dependency-sources. The LGPL 2.1 library is loaded dynamically from the
absolute application NativeTools/Nfs/libnfs.dll path. The user may replace it
with a compatible x64 build implementing libnfs high-level API version 2.
Generated RPC code retains its BSD license. Runtime hashes are in manifest.json.

Build with CMake 4.1.2, Ninja and MinGW UCRT GCC 16.2.0:

```powershell
python native/nfs/build.py --source C:/Build/libnfs-source --build C:/Build/libnfs --cmake C:/Tools/cmake.exe --compiler C:/Tools/ucrt64/bin/gcc.exe --ninja C:/Tools/ninja.exe
```

NFSv4.0 is enabled; NFSv4.2, TLS and internal multithreading are disabled.
The managed transport serializes calls per context, sets an 8-second RPC
timeout and one reconnect retry, limits a single read to 1 MiB, and exposes
only read/seek operations. Directory snapshots are bounded to eight folders
per short-lived scan session. A separate localhost range gateway serves
capability-addressed playback URLs, with at most two concurrent range requests.
No Windows mount, file upload or remote mutation is required.

Select NFSv3 / NFSv4 in Add Source; default remains v3 for existing sources.
UID/GID default to 65534. NAS export permissions and NFSv4 namespace must match
the supplied address. Protocol v4.0 is not an NFSv4.1/4.2 feature claim. Loading
the actual DLL and rejecting a closed loopback port have been tested; real NAS
NFSv4 authentication, scanning and playback remain to be validated.
