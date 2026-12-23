#include "VfxRuntime.h"
#include <cstdio>
#include <vector>
#include <algorithm>

// Compare real GPU output against a native 3x model, then switch the same
// 3x session between explicit time and multiplier modes across a new pair.
int wmain(int argc,wchar_t** argv) {
    try {
        if(argc!=2)throw std::runtime_error("Expected runtime directory");
        vfxRuntime.initialize(std::wstring(argv[1])+L"\\vfx");auto& a=vfxRuntime;
        auto ck=[&](cudaError_t e){if(e)throw std::runtime_error(a.pcudaGetErrorString(e));};
        ck(a.pcudaSetDevice(0));
        auto dll=LoadLibraryExW((std::wstring(argv[1])+L"\\winfuse-vfg.dll").c_str(),nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
        if(!dll)throw std::runtime_error("Bridge missing");
        void*(*create)(void*,int,int,int,int,int,int,int,char*,int){};
        int(*pair)(void*,void*,void*,int,void*,void*,int,int,char*,int){};
        int(*run)(void*,int,void*,void*,int,char*,int){};
        int(*at)(void*,float,void*,void*,int,char*,int){};void(*destroy)(void*){};
        VfxRuntime::bind(dll,create,"winfuse_vfg_create");VfxRuntime::bind(dll,pair,"winfuse_vfg_pair_v2");
        VfxRuntime::bind(dll,run,"winfuse_vfg_run");VfxRuntime::bind(dll,at,"winfuse_vfg_run_at_v1");VfxRuntime::bind(dll,destroy,"winfuse_vfg_destroy");
        int(*context)(void**){};VfxRuntime::bind(LoadLibraryW(L"nvcuda.dll"),context,"cuCtxGetCurrent");
        for(int ten:{0,1})for(int quality:{0,2}) {
            const int w=640,h=360,pitch=w*(ten?2:1),bytes=pitch*h*3/2;
            void *input[3]{},*output{};std::vector<unsigned char> host(bytes),reference(bytes),actual(bytes);
            for(int n=0;n<3;n++) {
                for(int y=0;y<h*3/2;y++)for(int x=0;x<w;x++) {
                    int value=y<h?32+(x*7+y*3)%64:128;
                    if(y<h&&x>=200+n*20&&x<300+n*20&&y>=90&&y<270)value=210;
                    if(ten)((unsigned short*)host.data())[y*w+x]=(unsigned short)((value*4)<<6);else host[y*w+x]=(unsigned char)value;
                }
                ck(a.pcudaMalloc(&input[n],bytes));ck(a.pcudaMemcpy(input[n],host.data(),bytes,cudaMemcpyHostToDevice));
            }
            ck(a.pcudaMalloc(&output,bytes));void *ctx{};if(context(&ctx))throw std::runtime_error("No CUDA context");
            char error[256]{};auto baseline=create(ctx,w,h,ten,0,1,3,quality,error,sizeof(error));if(!baseline)throw std::runtime_error(error);
            auto candidate=create(ctx,w,h,ten,0,1,3,quality,error,sizeof(error));if(!candidate)throw std::runtime_error(error);
            auto uv=[&](void* p){return (unsigned char*)p+pitch*h;};
            unsigned maxDifference=0;
            for(int n=0;n<24;n++) {
                int left=n%3,right=(n+1)%3;
                for(auto s:{baseline,candidate})if(pair(s,input[left],uv(input[left]),pitch,input[right],uv(input[right]),pitch,n!=0&&n!=12,error,sizeof(error)))throw std::runtime_error(error);
                for(int i=1;i<3;i++) {
                    if(run(baseline,i,output,uv(output),pitch,error,sizeof(error)))throw std::runtime_error(error);
                    ck(a.pcudaMemcpy(reference.data(),output,bytes,cudaMemcpyDeviceToHost));
                    if(at(candidate,(float)i/3,output,uv(output),pitch,error,sizeof(error)))throw std::runtime_error(error);
                    ck(a.pcudaMemcpy(actual.data(),output,bytes,cudaMemcpyDeviceToHost));
                    for(int k=0;k<(ten?bytes/2:bytes);k++) {
                        int delta=ten?std::abs((int)(((unsigned short*)actual.data())[k]>>6)-(int)(((unsigned short*)reference.data())[k]>>6)):std::abs((int)actual[k]-(int)reference[k]);
                        maxDifference=std::max(maxDifference,(unsigned)delta);
                    }
                }
                // Restoration must select the requested 3x frame again.
                if(run(candidate,2,output,uv(output),pitch,error,sizeof(error)))throw std::runtime_error(error);
                ck(a.pcudaMemcpy(reference.data(),output,bytes,cudaMemcpyDeviceToHost));
                if(at(candidate,2.f/3,output,uv(output),pitch,error,sizeof(error)))throw std::runtime_error(error);
                ck(a.pcudaMemcpy(actual.data(),output,bytes,cudaMemcpyDeviceToHost));
                if(actual!=reference)throw std::runtime_error("Multiplier/explicit mode restoration changed phase pixels");
            }
            if(maxDifference>1)throw std::runtime_error("Uniform-time generated pixels diverged from native 3x reference");
            std::printf("PASS ten=%d quality=%d maxCodeDifference=%u; 1/3, 2/3 and mode restoration\n",ten,quality,maxDifference);
            destroy(candidate);destroy(baseline);for(auto p:input)ck(a.pcudaFree(p));ck(a.pcudaFree(output));
        }
        return 0;
    }catch(const std::exception& e){std::fprintf(stderr,"FAIL: %s\n",e.what());return 1;}
}
