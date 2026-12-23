"""Build only Winfuse's optional RTX module; the SDK is supplied separately."""
from pathlib import Path
import argparse,os,subprocess,re,shutil
p=argparse.ArgumentParser()
for name in ['sdk','msvc','mingw','output']:p.add_argument('--'+name,type=Path,required=True)
p.add_argument('--vfx',type=Path,required=True,help='Extracted VFX SDK Core (VideoFX directory)')
p.add_argument('--truehdr',type=Path,required=True,help='Extracted nvvfxtruehdr feature directory')
p.add_argument('--vfg',type=Path,required=True,help='Extracted nvvfxvideoframegeneration feature directory')
p.add_argument('--cuda-include',type=Path,required=True,help='CUDA 12.8 include directory with crt headers')
p.add_argument('--placebo',type=Path,required=True,help='Installed libplacebo 7.375+ prefix built with the HDR hook patch')
a=p.parse_args();out=a.output.resolve();out.mkdir(parents=True,exist_ok=True)
a.sdk=a.sdk.resolve();a.msvc=a.msvc.resolve();a.mingw=a.mingw.resolve()
vc=max((a.msvc/'VC/Tools/MSVC').iterdir());kits=a.msvc/'Windows Kits/10'
version=max((kits/'Include').iterdir()).name
env=os.environ.copy()
env['INCLUDE']=';'.join(map(str,[vc/'include',kits/'Include'/version/'ucrt',kits/'Include'/version/'shared',kits/'Include'/version/'um']))
env['LIB']=';'.join(map(str,[vc/'lib/x64',kits/'Lib'/version/'ucrt/x64',kits/'Lib'/version/'um/x64']))
headers=out/'include';headers.mkdir(exist_ok=True)
for name in ['libplacebo']:
    shutil.copytree((a.placebo/'include' if name=='libplacebo' else a.mingw/'include')/name,headers/name,dirs_exist_ok=True)
def tool(name,*args):
    result=subprocess.run([str(vc/'bin/Hostx64/x64'/(name+'.exe')),*map(str,args)],cwd=out,env=env,capture_output=True,text=True,errors='replace')
    print(result.stdout,result.stderr);result.check_returncode();return result.stdout
placebo=next((a.placebo/'bin').glob('libplacebo-*.dll'))
for dll,prefix in [(placebo,'pl_')]:
    exports=tool('dumpbin','/nologo','/exports',dll)
    names=re.findall(r'^\s+\d+\s+[0-9A-F]+\s+[0-9A-F]+\s+('+prefix+r'\w+)',exports,re.M)
    if not names:raise RuntimeError('No exports in '+str(dll))
    (out/(dll.stem+'.def')).write_text('LIBRARY '+dll.name+'\nEXPORTS\n'+'\n'.join(names))
    tool('lib','/nologo','/machine:x64','/def:'+dll.stem+'.def','/out:'+dll.stem+'.lib')
tool('cl','/nologo','/utf-8','/std:c++20','/O2','/MT','/EHsc','/DNDEBUG','/DNOMINMAX',
     '/I'+str(headers),'/I'+str(a.sdk.resolve()/'include'),
     '/I'+str(a.vfx.resolve()/'nvvfx/include'),'/I'+str(a.truehdr.resolve()/'include'),'/I'+str(a.cuda_include.resolve()),
     Path(__file__).resolve().with_name('WinfuseRtxHook.cpp'),'/LD','/Fe:winfuse-rtx.dll','/link',
     '/LIBPATH:'+str(a.sdk.resolve()/'lib/Windows/x64'),'/LIBPATH:'+str(out),
     'nvsdk_ngx_s.lib',placebo.stem+'.lib','user32.lib','shell32.lib','advapi32.lib')
shutil.copy2(a.sdk/'bin/Windows/x64/rel/nvngx_vsr.dll',out/'nvngx_vsr.dll')
vfx=out/'vfx';vfx.mkdir(exist_ok=True)
for name in ['cudart64_12.dll','NVCVImage.dll','NVVideoEffects.dll','nvngxruntime.dll']:
    shutil.copy2(a.vfx/'bin'/name,vfx/name)
for name in ['nvVFXTrueHDR.dll','nvngx_truehdr.dll']:shutil.copy2(a.truehdr/'bin'/name,vfx/name)
tool('cl','/nologo','/utf-8','/std:c++20','/O2','/MT','/EHsc','/DNDEBUG','/DNOMINMAX',
     '/I'+str(a.vfx.resolve()/'nvvfx/include'),'/I'+str(a.truehdr.resolve()/'include'),
     '/I'+str(a.vfg.resolve()/'include'),'/I'+str(a.cuda_include.resolve()),
     Path(__file__).resolve().with_name('VfgBridge.cpp'),'/LD','/Fe:winfuse-vfg.dll')
shutil.copy2(a.vfg/'bin/nvVFXVideoFrameGeneration.dll',vfx/'nvVFXVideoFrameGeneration.dll')
