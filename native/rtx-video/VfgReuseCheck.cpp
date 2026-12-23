#include "VfxRuntime.h"
#include <chrono>
#include <cstdio>
#include <vector>
#include <algorithm>

// Exercises the actual GPU bridge with identical image pairs, including an
// explicit discontinuity, rather than testing only the cache state machine.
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
        int(*run)(void*,int,void*,void*,int,char*,int){};void(*destroy)(void*){};
        VfxRuntime::bind(dll,create,"winfuse_vfg_create");VfxRuntime::bind(dll,pair,"winfuse_vfg_pair_v2");
        VfxRuntime::bind(dll,run,"winfuse_vfg_run");VfxRuntime::bind(dll,destroy,"winfuse_vfg_destroy");
        auto driver=LoadLibraryW(L"nvcuda.dll");int(*context)(void**){};VfxRuntime::bind(driver,context,"cuCtxGetCurrent");
        for(int ten:{0,1})for(int quality:{0,2}) {
            const int w=1280,h=720,pitch=w*(ten?2:1),bytes=pitch*h*3/2,count=24;
            void *input[3]{},*output{};std::vector<unsigned char> host(bytes),actual(bytes);
            for(int frame=0;frame<3;frame++) {
                for(int y=0;y<h*3/2;y++)for(int x=0;x<w;x++) {
                    int value=y<h?32+(x*7+y*3)%64:128;
                    if(y<h&&x>=400+frame*24&&x<600+frame*24&&y>=180&&y<540)value=210;
                    if(ten)((unsigned short*)host.data())[y*w+x]=(unsigned short)((value*4)<<6);else host[y*w+x]=(unsigned char)value;
                }
                ck(a.pcudaMalloc(&input[frame],bytes));ck(a.pcudaMemcpy(input[frame],host.data(),bytes,cudaMemcpyHostToDevice));
            }
            ck(a.pcudaMalloc(&output,bytes));void *ctx{};if(context(&ctx))throw std::runtime_error("No CUDA context");
            std::vector<std::vector<unsigned char>> expected;double elapsed[4]{};unsigned different=0,maxDifference=0;
            for(int round=0;round<4;round++) {
                bool reuse=(round&1)!=0;char error[256]{};
                auto session=create(ctx,w,h,ten,0,1,3,quality,error,sizeof(error));if(!session)throw std::runtime_error(error);
                auto execute=[&](int n,bool warm) {
                    int left=n%3,right=(n+1)%3;
                    // Model a seek: reuse must be explicitly rejected even if
                    // the allocator returns identical CUDA plane addresses.
                    bool continuous=!warm&&n>0&&n!=12;
                    if(n>=12){left=(n+1)%3;right=(n+2)%3;}
                    auto uv=[&](void* p){return (unsigned char*)p+pitch*h;};
                    if(pair(session,input[left],uv(input[left]),pitch,input[right],uv(input[right]),pitch,reuse&&continuous,error,sizeof(error)))throw std::runtime_error(error);
                    for(int index=1;index<3;index++) {
                        if(run(session,index,output,uv(output),pitch,error,sizeof(error)))throw std::runtime_error(error);
                        if(!warm&&round<2) {
                            ck(a.pcudaMemcpy(actual.data(),output,bytes,cudaMemcpyDeviceToHost));
                            if(!reuse)expected.push_back(actual);
                            else {
                                auto& reference=expected[n*2+index-1];
                                if(ten)for(int i=0;i<bytes/2;i++) {unsigned delta=(unsigned)std::abs((int)(((unsigned short*)actual.data())[i]>>6)-(int)(((unsigned short*)reference.data())[i]>>6));different+=delta!=0;maxDifference=std::max(maxDifference,delta);}
                                else for(int i=0;i<bytes;i++){unsigned delta=(unsigned)std::abs((int)actual[i]-(int)reference[i]);different+=delta!=0;maxDifference=std::max(maxDifference,delta);}
                            }
                        }
                    }
                };
                for(int warm=0;warm<6;warm++)execute(warm,true);
                auto clock=std::chrono::steady_clock::now();
                for(int n=0;n<count;n++)execute(n,false);
                elapsed[round]=std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-clock).count()/count;
                destroy(session);
            }
            std::printf("{\"tenBit\":%d,\"quality\":%d,\"multiplier\":3,\"pairs\":%d,\"differentSamples\":%u,\"maxCodeDifference\":%u,\"baselinePairMs\":%.6f,\"reusePairMs\":%.6f}\n",ten,quality,count,different,maxDifference,elapsed[2],elapsed[3]);
            if(different)throw std::runtime_error("Cache changed generated pixels");
            for(auto p:input)ck(a.pcudaFree(p));ck(a.pcudaFree(output));
        }
        return 0;
    }catch(const std::exception& e){std::fprintf(stderr,"FAIL: %s\n",e.what());return 1;}
}
