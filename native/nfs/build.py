"""Build the pinned libnfs source as a Windows x64 shared library; no system mount."""
import argparse, os, subprocess
from pathlib import Path
p=argparse.ArgumentParser()
for name in ('source','build','cmake','compiler','ninja'):p.add_argument('--'+name,required=True)
a=p.parse_args();env=os.environ.copy();env['PATH']=str(Path(a.compiler).resolve().parent)+';'+env['PATH']
subprocess.run([a.cmake,'-S',a.source,'-B',a.build,'-G','Ninja','-DCMAKE_BUILD_TYPE=Release',
    '-DCMAKE_C_COMPILER='+str(Path(a.compiler).resolve()),'-DCMAKE_MAKE_PROGRAM='+str(Path(a.ninja).resolve()),
    '-DENABLE_NFS4_2=OFF','-DENABLE_MULTITHREADING=OFF','-DENABLE_TLS=OFF',
    '-DC_ACCEPTS_WALL=OFF','-DCMAKE_SHARED_LINKER_FLAGS=-static-libgcc'],env=env,check=True)
subprocess.run([a.cmake,'--build',a.build,'-j','8'],env=env,check=True)
