#pragma once
#include <windows.h>
#include <cuda_runtime_api.h>
#include <nvVideoEffects.h>
#include <nvVFXTrueHDR.h>
#include <stdexcept>
#include <string>
#include <cstring>

// Bind the app-local SDK explicitly. Do not alter the process DLL search path.
struct VfxRuntime {
    HMODULE cuda{}, images{}, effects{}, trueHdr{};
    bool ready{};
    std::wstring folder;
#define VFX_BINDING(name) decltype(&name) p##name{};
    VFX_BINDING(cudaGetDeviceCount) VFX_BINDING(cudaGetDeviceProperties)
    VFX_BINDING(cudaSetDevice) VFX_BINDING(cudaStreamCreateWithFlags)
    VFX_BINDING(cudaStreamSynchronize) VFX_BINDING(cudaStreamDestroy)
    VFX_BINDING(cudaImportExternalMemory) VFX_BINDING(cudaExternalMemoryGetMappedBuffer)
    VFX_BINDING(cudaDestroyExternalMemory) VFX_BINDING(cudaFree)
    VFX_BINDING(cudaImportExternalSemaphore) VFX_BINDING(cudaDestroyExternalSemaphore)
    VFX_BINDING(cudaWaitExternalSemaphoresAsync) VFX_BINDING(cudaSignalExternalSemaphoresAsync)
    VFX_BINDING(cudaMalloc) VFX_BINDING(cudaMemcpy) VFX_BINDING(cudaGetErrorString)
    VFX_BINDING(NvVFX_GetVersion) VFX_BINDING(NvVFX_CreateEffect)
    VFX_BINDING(NvVFX_ConfigureLogger)
    VFX_BINDING(NvVFX_DestroyEffect) VFX_BINDING(NvVFX_SetU32) VFX_BINDING(NvVFX_SetF32)
    VFX_BINDING(NvVFX_SetCudaStream) VFX_BINDING(NvVFX_SetImage)
    VFX_BINDING(NvVFX_Load) VFX_BINDING(NvVFX_Run)
    VFX_BINDING(NvCVImage_Alloc) VFX_BINDING(NvCVImage_Dealloc) VFX_BINDING(NvCVImage_Init)
    VFX_BINDING(NvCVImage_InitView) VFX_BINDING(NvCVImage_Transfer) VFX_BINDING(NvCVImage_TransferRect)
#undef VFX_BINDING
    template<class T> static void bind(HMODULE module, T& function, const char* name) {
        function=reinterpret_cast<T>(GetProcAddress(module,name));
        if(!function)throw std::runtime_error(std::string("VFX missing export: ")+name);
    }
    HMODULE load(const wchar_t* name) {
        auto module=LoadLibraryExW((folder+L"\\"+name).c_str(),nullptr,
            LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
        if(!module)throw std::runtime_error("VFX library load failed: "+std::to_string(GetLastError()));
        return module;
    }
    void initialize(const std::wstring& directory) {
        if(ready)return;
        folder=directory;cuda=load(L"cudart64_12.dll");images=load(L"NVCVImage.dll");
        effects=load(L"NVVideoEffects.dll");trueHdr=load(L"nvVFXTrueHDR.dll");
#define CUDA_SYMBOL(name) bind(cuda,p##name,#name);
        CUDA_SYMBOL(cudaGetDeviceCount)
        // CUDA 12 changed the symbol behind cudaGetDeviceProperties.
        bind(cuda,pcudaGetDeviceProperties,"cudaGetDeviceProperties_v2");
        CUDA_SYMBOL(cudaSetDevice) CUDA_SYMBOL(cudaStreamCreateWithFlags)
        CUDA_SYMBOL(cudaStreamSynchronize) CUDA_SYMBOL(cudaStreamDestroy)
        CUDA_SYMBOL(cudaImportExternalMemory) CUDA_SYMBOL(cudaExternalMemoryGetMappedBuffer)
        CUDA_SYMBOL(cudaDestroyExternalMemory) CUDA_SYMBOL(cudaFree)
        CUDA_SYMBOL(cudaImportExternalSemaphore) CUDA_SYMBOL(cudaDestroyExternalSemaphore)
        CUDA_SYMBOL(cudaWaitExternalSemaphoresAsync) CUDA_SYMBOL(cudaSignalExternalSemaphoresAsync)
        CUDA_SYMBOL(cudaMalloc) CUDA_SYMBOL(cudaMemcpy) CUDA_SYMBOL(cudaGetErrorString)
#undef CUDA_SYMBOL
#define EFFECT_SYMBOL(name) bind(effects,p##name,#name);
        EFFECT_SYMBOL(NvVFX_GetVersion) EFFECT_SYMBOL(NvVFX_CreateEffect)
        EFFECT_SYMBOL(NvVFX_ConfigureLogger)
        EFFECT_SYMBOL(NvVFX_DestroyEffect) EFFECT_SYMBOL(NvVFX_SetU32) EFFECT_SYMBOL(NvVFX_SetF32)
        EFFECT_SYMBOL(NvVFX_SetCudaStream) EFFECT_SYMBOL(NvVFX_SetImage)
        EFFECT_SYMBOL(NvVFX_Load) EFFECT_SYMBOL(NvVFX_Run)
#undef EFFECT_SYMBOL
        bind(images,pNvCVImage_Alloc,"NvCVImage_Alloc");
        bind(images,pNvCVImage_Dealloc,"NvCVImage_Dealloc");
        bind(images,pNvCVImage_Init,"NvCVImage_Init");
        bind(images,pNvCVImage_InitView,"NvCVImage_InitView");
        bind(images,pNvCVImage_Transfer,"NvCVImage_Transfer");
        bind(images,pNvCVImage_TransferRect,"NvCVImage_TransferRect");
        ready=true;
    }
};
inline VfxRuntime vfxRuntime;

// The SDK's inline NvCVImage constructors use these C entry points.
inline NvCV_Status NvCV_API NvCVImage_Alloc(NvCVImage* image,unsigned w,unsigned h,
    NvCVImage_PixelFormat format,NvCVImage_ComponentType type,unsigned layout,unsigned memory,unsigned alignment) {
    if(vfxRuntime.pNvCVImage_Alloc)return vfxRuntime.pNvCVImage_Alloc(image,w,h,format,type,layout,memory,alignment);
    std::memset(image,0,sizeof(NvCVImage));
    return NVCV_ERR_LIBRARY;
}
inline void NvCV_API NvCVImage_Dealloc(NvCVImage* image) {
    if(vfxRuntime.pNvCVImage_Dealloc)vfxRuntime.pNvCVImage_Dealloc(image);
}
inline void NvCV_API NvCVImage_InitView(NvCVImage* image,NvCVImage* full,int x,int y,unsigned w,unsigned h) {
    if(vfxRuntime.pNvCVImage_InitView)vfxRuntime.pNvCVImage_InitView(image,full,x,y,w,h);
}
inline NvCV_Status NvCV_API NvCVImage_Transfer(const NvCVImage* src,NvCVImage* dst,float scale,CUstream stream,NvCVImage* tmp) {
    return vfxRuntime.pNvCVImage_Transfer?vfxRuntime.pNvCVImage_Transfer(src,dst,scale,stream,tmp):NVCV_ERR_LIBRARY;
}
inline NvCV_Status NvCV_API NvCVImage_TransferRect(const NvCVImage* src,const NvCVRect2i* rect,NvCVImage* dst,
    const NvCVPoint2i* point,float scale,CUstream stream,NvCVImage* tmp) {
    return vfxRuntime.pNvCVImage_TransferRect?vfxRuntime.pNvCVImage_TransferRect(src,rect,dst,point,scale,stream,tmp):NVCV_ERR_LIBRARY;
}
