#include "VfxRuntime.h"
#include "VfgColorPtx.h"
#include "DoviTransform.h"
#include <nvVFXVideoFrameGeneration.h>
#include <filesystem>
#include <mutex>
#include <cstdio>
using Context=void*;using Module=void*;using Kernel=void*;
struct Driver {
    HMODULE library{};
    int (*push)(Context){};int (*pop)(Context*){};
    int (*moduleLoad)(Module*,const void*){};int (*moduleUnload)(Module){};
    int (*function)(Kernel*,Module,const char*){};
    int (*launch)(Kernel,unsigned,unsigned,unsigned,unsigned,unsigned,unsigned,unsigned,void*,void**,void**){};
    void init() {
        library=LoadLibraryW(L"nvcuda.dll");if(!library)throw std::runtime_error("CUDA driver missing");
        VfxRuntime::bind(library,push,"cuCtxPushCurrent_v2");VfxRuntime::bind(library,pop,"cuCtxPopCurrent_v2");
        VfxRuntime::bind(library,moduleLoad,"cuModuleLoadData");VfxRuntime::bind(library,moduleUnload,"cuModuleUnload");
        VfxRuntime::bind(library,function,"cuModuleGetFunction");VfxRuntime::bind(library,launch,"cuLaunchKernel");
    }
};
static Driver driver;static std::once_flag initOnce;
static void cudaCheck(cudaError_t e){if(e!=cudaSuccess)throw std::runtime_error(vfxRuntime.pcudaGetErrorString(e));}
static void fxCheck(NvCV_Status e){if(e)throw std::runtime_error("VFG status "+std::to_string(e));}
static void cuCheck(int e){if(e)throw std::runtime_error("CUDA driver status "+std::to_string(e));}
struct ScopedContext {Context dummy{};ScopedContext(Context c){cuCheck(driver.push(c));}~ScopedContext(){driver.pop(&dummy);}};
struct Session {
    Context context{};Module module{};Kernel pack{},unpack{},doviPack{};NvVFX_Handle effect{},hdrEffect{};
    NvCVImage hdrInput{},hdrOutput{};
    WfDoviTransform* doviData{};
    NvCVImage previous{},current{},generated{};
    NvCVImage *previousInput=&previous,*currentInput=&current;
    bool pairReady{},timestepMode{};
    int w{},h{},ten{},full{},multiplier{};float kr{},kb{};
    ~Session() noexcept {if(!context)return;
        // Device loss during teardown must never unwind through the C filter ABI.
        const bool pushed=driver.push(context)==0;
        if(pushed)vfxRuntime.pcudaStreamSynchronize(nullptr);
        if(effect)vfxRuntime.pNvVFX_DestroyEffect(effect);if(hdrEffect)vfxRuntime.pNvVFX_DestroyEffect(hdrEffect);if(module)driver.moduleUnload(module);
        vfxRuntime.pNvCVImage_Dealloc(&hdrInput);vfxRuntime.pNvCVImage_Dealloc(&hdrOutput);std::memset(&hdrInput,0,sizeof(hdrInput));std::memset(&hdrOutput,0,sizeof(hdrOutput));
        if(doviData)vfxRuntime.pcudaFree(doviData);
        vfxRuntime.pNvCVImage_Dealloc(&previous);vfxRuntime.pNvCVImage_Dealloc(&current);vfxRuntime.pNvCVImage_Dealloc(&generated);
        std::memset(&previous,0,sizeof(previous));std::memset(&current,0,sizeof(current));std::memset(&generated,0,sizeof(generated));
        if(pushed){Context discarded{};driver.pop(&discarded);}}
};
static void failure(char* error,int size,const std::exception& e){if(error&&size>0)snprintf(error,size,"%s",e.what());}
extern "C" __declspec(dllexport) void* winfuse_vfg_create(Context context,int w,int h,int ten,int full,int matrix,int multiplier,int quality,char* error,int size) {
    Session* s=nullptr;
    try {
        if(!context||w<32||h<32||(w&1)||(h&1)||multiplier<1||multiplier>3||quality<0||quality>2)throw std::runtime_error("Invalid VFG configuration");
        std::call_once(initOnce,[]{HMODULE self{};GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,(LPCWSTR)&winfuse_vfg_create,&self);
            wchar_t path[32768]{};if(!GetModuleFileNameW(self,path,32768))throw std::runtime_error("VFG runtime directory unavailable");
            vfxRuntime.initialize((std::filesystem::path(path).parent_path()/L"vfx").wstring());vfxRuntime.load(L"nvVFXVideoFrameGeneration.dll");driver.init();});
        s=new Session;s->context=context;s->w=w;s->h=h;s->ten=ten;s->full=full;s->multiplier=multiplier;
        s->kr=matrix==2?.2627f:matrix==0?.299f:.2126f;s->kb=matrix==2?.0593f:matrix==0?.114f:.0722f;
        ScopedContext scope(context);cuCheck(driver.moduleLoad(&s->module,vfg_color_ptx.c_str()));cuCheck(driver.function(&s->pack,s->module,"vfg_pack"));cuCheck(driver.function(&s->unpack,s->module,"vfg_unpack"));
        cuCheck(driver.function(&s->doviPack,s->module,"vfg_dovi_pack"));
        for(auto image:{&s->previous,&s->current,&s->generated})if(multiplier>1||image==&s->current)fxCheck(vfxRuntime.pNvCVImage_Alloc(image,w,h,ten?NVCV_RGB10A2:NVCV_RGBA,ten?NVCV_P32:NVCV_U8,NVCV_INTERLEAVED,NVCV_CUDA,1));
        // The 1x stage converts source HDR only, without loading a VFG model.
        if(multiplier==1)return s;
        fxCheck(vfxRuntime.pNvVFX_CreateEffect(NVVFX_FX_VIDEO_FRAME_GENERATION,&s->effect));
        fxCheck(vfxRuntime.pNvVFX_SetCudaStream(s->effect,NVVFX_CUDA_STREAM,nullptr));
        fxCheck(vfxRuntime.pNvVFX_SetU32(s->effect,NVVFX_INPUT_WIDTH,w));fxCheck(vfxRuntime.pNvVFX_SetU32(s->effect,NVVFX_INPUT_HEIGHT,h));
        fxCheck(vfxRuntime.pNvVFX_SetU32(s->effect,NVVFXVIDEOFRAMEGENERATION_MODE,quality));
        fxCheck(vfxRuntime.pNvVFX_SetU32(s->effect,NVVFXVIDEOFRAMEGENERATION_AUTOMATIC_SHOT_CHANGE_DETECTION_ENABLED,1));
        fxCheck(vfxRuntime.pNvVFX_Load(s->effect));fxCheck(vfxRuntime.pNvVFX_SetImage(s->effect,NVVFX_OUTPUT_IMAGE,&s->generated));
        fxCheck(vfxRuntime.pNvVFX_SetU32(s->effect,NVVFXVIDEOFRAMEGENERATION_FRAME_MULTIPLIER,multiplier));return s;
    }catch(const std::exception& e){failure(error,size,e);delete s;return nullptr;}
}
extern "C" __declspec(dllexport) int winfuse_vfg_normalize_dovi_v2(void* session,void* y,void* uv,int pitch,const WfDoviTransform* data,void* elY,void* elUv,int elPitch,void* outY,void* outUv,int outPitch,char* error,int size) {
    try {
        auto s=(Session*)session;ScopedContext scope(s->context);
        if(!s->ten||!data)throw std::runtime_error("Dolby Vision reconstruction requires P010 and parsed RPU");
        if(data->nlq_active&&(!elY||!elUv||data->el_width<2||data->el_height<2))throw std::runtime_error("Dolby Vision FEL requires its matched enhancement frame");
        if(!s->doviData)cudaCheck(vfxRuntime.pcudaMalloc((void**)&s->doviData,sizeof(WfDoviTransform)));
        cudaCheck(vfxRuntime.pcudaMemcpy(s->doviData,data,sizeof(WfDoviTransform),cudaMemcpyHostToDevice));
        void* rgb=s->current.pixels;void* packArgs[]={&y,&uv,&pitch,&rgb,&s->w,&s->h,&s->doviData,&elY,&elUv,&elPitch};
        cuCheck(driver.launch(s->doviPack,(s->w+15)/16,(s->h+15)/16,1,16,16,1,0,nullptr,packArgs,nullptr));
        void* unpackArgs[]={&rgb,&outY,&outUv,&outPitch,&s->w,&s->h,&s->ten,&s->full,&s->kr,&s->kb};
        cuCheck(driver.launch(s->unpack,(s->w+15)/16,(s->h+15)/16,1,16,16,1,0,nullptr,unpackArgs,nullptr));
        cudaCheck(vfxRuntime.pcudaStreamSynchronize(nullptr));return 0;
    }catch(const std::exception& e){failure(error,size,e);return -1;}
}
extern "C" __declspec(dllexport) int winfuse_vfg_pair_v2(void* session,void* y0,void* uv0,int pitch0,void* y1,void* uv1,int pitch1,int reusePrevious,char* error,int size) {
    try {
        auto s=(Session*)session;ScopedContext scope(s->context);
        // The filter explicitly guarantees temporal continuity. Never infer it
        // from CUDA addresses: decoder pools reuse addresses after seeks.
        bool reuse=reusePrevious&&s->pairReady;s->pairReady=false;
        if(reuse)std::swap(s->previousInput,s->currentInput);
        else{s->previousInput=&s->previous;s->currentInput=&s->current;}
        void* pointers[2][2]={{y0,uv0},{y1,uv1}};int pitches[]={pitch0,pitch1};NvCVImage* images[]={s->previousInput,s->currentInput};
        for(int i=reuse?1:0;i<2;i++){void* rgb=images[i]->pixels;void* args[]={&pointers[i][0],&pointers[i][1],&pitches[i],&rgb,&s->w,&s->h,&s->ten,&s->full,&s->kr,&s->kb};
            cuCheck(driver.launch(s->pack,(s->w+15)/16,(s->h+15)/16,1,16,16,1,0,nullptr,args,nullptr));}
        fxCheck(vfxRuntime.pNvVFX_SetImage(s->effect,NVVFX_INPUT_IMAGE_0,s->previousInput));fxCheck(vfxRuntime.pNvVFX_SetImage(s->effect,NVVFX_INPUT_IMAGE_1,s->currentInput));
        fxCheck(vfxRuntime.pNvVFX_SetU32(s->effect,NVVFXVIDEOFRAMEGENERATION_SHOT_CHANGE,0));s->pairReady=true;return 0;
    }catch(const std::exception& e){failure(error,size,e);return -1;}
}
extern "C" __declspec(dllexport) int winfuse_vfg_pair(void* session,void* y0,void* uv0,int pitch0,void* y1,void* uv1,int pitch1,char* error,int size) {
    return winfuse_vfg_pair_v2(session,y0,uv0,pitch0,y1,uv1,pitch1,0,error,size);
}
extern "C" __declspec(dllexport) int winfuse_vfg_run(void* session,int index,void* y,void* uv,int pitch,char* error,int size) {
    try {
        auto s=(Session*)session;ScopedContext scope(s->context);
        // Inference and colour conversion use the same stream. Wait only once,
        // after unpack, before publishing the CUDA frame to another consumer.
        if(s->timestepMode){fxCheck(vfxRuntime.pNvVFX_SetU32(s->effect,NVVFXVIDEOFRAMEGENERATION_FRAME_MULTIPLIER,s->multiplier));s->timestepMode=false;}
        fxCheck(vfxRuntime.pNvVFX_SetU32(s->effect,NVVFXVIDEOFRAMEGENERATION_FRAME_INDEX,index));fxCheck(vfxRuntime.pNvVFX_Run(s->effect,1));
        void* rgb=s->generated.pixels;void* args[]={&rgb,&y,&uv,&pitch,&s->w,&s->h,&s->ten,&s->full,&s->kr,&s->kb};
        cuCheck(driver.launch(s->unpack,(s->w+15)/16,(s->h+15)/16,1,16,16,1,0,nullptr,args,nullptr));cudaCheck(vfxRuntime.pcudaStreamSynchronize(nullptr));return 0;
    }catch(const std::exception& e){failure(error,size,e);return -1;}
}
extern "C" __declspec(dllexport) int winfuse_vfg_run_at_v1(void* session,float timestep,void* y,void* uv,int pitch,char* error,int size) {
    try {
        if(!(timestep>0&&timestep<1))throw std::runtime_error("Invalid VFG timestep");
        auto s=(Session*)session;ScopedContext scope(s->context);
        if(!s->timestepMode){fxCheck(vfxRuntime.pNvVFX_SetU32(s->effect,NVVFXVIDEOFRAMEGENERATION_FRAME_MULTIPLIER,0));s->timestepMode=true;}
        fxCheck(vfxRuntime.pNvVFX_SetF32(s->effect,NVVFXVIDEOFRAMEGENERATION_TIMESTEP,timestep));fxCheck(vfxRuntime.pNvVFX_Run(s->effect,1));
        void* rgb=s->generated.pixels;void* args[]={&rgb,&y,&uv,&pitch,&s->w,&s->h,&s->ten,&s->full,&s->kr,&s->kb};
        cuCheck(driver.launch(s->unpack,(s->w+15)/16,(s->h+15)/16,1,16,16,1,0,nullptr,args,nullptr));cudaCheck(vfxRuntime.pcudaStreamSynchronize(nullptr));return 0;
    }catch(const std::exception& e){failure(error,size,e);return -1;}
}
extern "C" __declspec(dllexport) int winfuse_vfg_truehdr_v1(void* session,void* y,void* uv,int pitch,int full,int matrix,void* outY,void* outUv,int outPitch,char* error,int size) {
    try {
        auto s=(Session*)session;ScopedContext scope(s->context);
        if(!s->ten)throw std::runtime_error("TrueHDR preprocessing needs a 10-bit output session");
        if(!s->hdrEffect) {
            fxCheck(vfxRuntime.pNvCVImage_Alloc(&s->hdrInput,s->w,s->h,NVCV_RGBA,NVCV_U8,NVCV_INTERLEAVED,NVCV_CUDA,1));
            fxCheck(vfxRuntime.pNvCVImage_Alloc(&s->hdrOutput,s->w,s->h,NVCV_RGB10A2,NVCV_P32,NVCV_INTERLEAVED,NVCV_CUDA,1));
            fxCheck(vfxRuntime.pNvVFX_CreateEffect(NVVFX_FX_TRUE_HDR,&s->hdrEffect));
            fxCheck(vfxRuntime.pNvVFX_SetCudaStream(s->hdrEffect,NVVFX_CUDA_STREAM,nullptr));
            fxCheck(vfxRuntime.pNvVFX_SetImage(s->hdrEffect,NVVFX_INPUT_IMAGE,&s->hdrInput));fxCheck(vfxRuntime.pNvVFX_SetImage(s->hdrEffect,NVVFX_OUTPUT_IMAGE,&s->hdrOutput));
            fxCheck(vfxRuntime.pNvVFX_SetU32(s->hdrEffect,NVVFXTRUEHDR_LUMINANCE,1000));
            fxCheck(vfxRuntime.pNvVFX_SetU32(s->hdrEffect,NVVFXTRUEHDR_CONTRAST,100));fxCheck(vfxRuntime.pNvVFX_SetU32(s->hdrEffect,NVVFXTRUEHDR_SATURATION,100));
            fxCheck(vfxRuntime.pNvVFX_SetU32(s->hdrEffect,NVVFXTRUEHDR_MIDDLE_GRAY,50));fxCheck(vfxRuntime.pNvVFX_SetU32(s->hdrEffect,NVVFXTRUEHDR_DEBANDING_OFF,0));
            fxCheck(vfxRuntime.pNvVFX_Load(s->hdrEffect));
            fxCheck(vfxRuntime.pNvVFX_SetImage(s->hdrEffect,NVVFX_INPUT_IMAGE,&s->hdrInput));fxCheck(vfxRuntime.pNvVFX_SetImage(s->hdrEffect,NVVFX_OUTPUT_IMAGE,&s->hdrOutput));
        }
        int ten=0;float kr=matrix==2?.2627f:matrix==0?.299f:.2126f,kb=matrix==2?.0593f:matrix==0?.114f:.0722f;
        void* rgb=s->hdrInput.pixels;void* args[]={&y,&uv,&pitch,&rgb,&s->w,&s->h,&ten,&full,&kr,&kb};
        cuCheck(driver.launch(s->pack,(s->w+15)/16,(s->h+15)/16,1,16,16,1,0,nullptr,args,nullptr));
        fxCheck(vfxRuntime.pNvVFX_Run(s->hdrEffect,1));rgb=s->hdrOutput.pixels;
        void* outArgs[]={&rgb,&outY,&outUv,&outPitch,&s->w,&s->h,&s->ten,&s->full,&s->kr,&s->kb};
        cuCheck(driver.launch(s->unpack,(s->w+15)/16,(s->h+15)/16,1,16,16,1,0,nullptr,outArgs,nullptr));
        cudaCheck(vfxRuntime.pcudaStreamSynchronize(nullptr));return 0;
    }catch(const std::exception& e){failure(error,size,e);return -1;}
}
extern "C" __declspec(dllexport) void winfuse_vfg_destroy(void* session){try{delete (Session*)session;}catch(...) {}}
