#include "VfxRuntime.h"
#include <chrono>
#include <cstdio>
#include <vector>
#include <filesystem>

int wmain(int argc,wchar_t** argv) {
    try {
        if(argc!=2)throw std::runtime_error("Expected VFX directory");
        vfxRuntime.initialize(argv[1]);auto& api=vfxRuntime;
        auto cuda=[](cudaError_t error){if(error!=cudaSuccess)throw std::runtime_error(vfxRuntime.pcudaGetErrorString(error));};
        const char* step="version";
        auto vfx=[&](NvCV_Status error){if(error!=NVCV_SUCCESS)throw std::runtime_error(std::string(step)+": VFX status "+std::to_string(error));};
        vfx(api.pNvVFX_ConfigureLogger(3,"stderr",nullptr,nullptr));
        unsigned version{};vfx(api.pNvVFX_GetVersion(&version));std::printf("VFX version: %08X\n",version);
        int device{};cudaDeviceProp props{};cuda(api.pcudaGetDeviceProperties(&props,device));
        std::printf("GPU: %s\n",props.name);cuda(api.pcudaSetDevice(device));
        cudaStream_t stream{};cuda(api.pcudaStreamCreateWithFlags(&stream,cudaStreamDefault));
        constexpr unsigned w=1280,h=720;void *input{},*output{};
        cuda(api.pcudaMalloc(&input,w*h*4));cuda(api.pcudaMalloc(&output,w*h*4));
        std::vector<unsigned> source(w*h);
        for(unsigned y=0;y<h;++y)for(unsigned x=0;x<w;++x){unsigned gray=x*255/(w-1);source[y*w+x]=0xff000000u|gray|(gray<<8)|(gray<<16);}
        cuda(api.pcudaMemcpy(input,source.data(),w*h*4,cudaMemcpyHostToDevice));
        NvCVImage in,out;
        step="input image";vfx(api.pNvCVImage_Init(&in,w,h,w*4,input,NVCV_RGBA,NVCV_U8,NVCV_INTERLEAVED,NVCV_CUDA));
        step="output image";vfx(api.pNvCVImage_Init(&out,w,h,w*4,output,NVCV_RGB10A2,NVCV_P32,NVCV_INTERLEAVED,NVCV_CUDA));
        NvVFX_Handle effect{};step="create effect";vfx(api.pNvVFX_CreateEffect(NVVFX_FX_TRUE_HDR,&effect));
        step="stream";vfx(api.pNvVFX_SetCudaStream(effect,NVVFX_CUDA_STREAM,stream));
        vfx(api.pNvVFX_SetImage(effect,NVVFX_INPUT_IMAGE,&in));vfx(api.pNvVFX_SetImage(effect,NVVFX_OUTPUT_IMAGE,&out));
        step="luminance";vfx(api.pNvVFX_SetU32(effect,NVVFXTRUEHDR_LUMINANCE,1000));
        vfx(api.pNvVFX_SetU32(effect,NVVFXTRUEHDR_CONTRAST,100));
        vfx(api.pNvVFX_SetU32(effect,NVVFXTRUEHDR_SATURATION,100));
        vfx(api.pNvVFX_SetU32(effect,NVVFXTRUEHDR_MIDDLE_GRAY,50));
        vfx(api.pNvVFX_SetU32(effect,NVVFXTRUEHDR_DEBANDING_OFF,0));
        auto start=std::chrono::steady_clock::now();step="model load";vfx(api.pNvVFX_Load(effect));
        std::printf("Model load: %.2f ms\n",std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-start).count());
        std::printf("Image layouts: input %u,%u,%u,%u output %u,%u,%u,%u\n",in.width,in.height,in.pixelBytes,in.numComponents,out.width,out.height,out.pixelBytes,out.numComponents);
        step="rebind images";vfx(api.pNvVFX_SetImage(effect,NVVFX_INPUT_IMAGE,&in));vfx(api.pNvVFX_SetImage(effect,NVVFX_OUTPUT_IMAGE,&out));
        step="run";vfx(api.pNvVFX_Run(effect,1));cuda(api.pcudaStreamSynchronize(stream));
        std::vector<unsigned> result(w*h);cuda(api.pcudaMemcpy(result.data(),output,w*h*4,cudaMemcpyDeviceToHost));
        std::printf("Samples: %08X %08X %08X / middle row %08X %08X %08X\n",result[0],result[w/2],result[w-1],result[(h/2)*w],result[(h/2)*w+w/2],result[(h/2)*w+w-1]);
        if(result[w/2]==0||result[w/2]==source[w/2]||result[0]==result[w-1])throw std::runtime_error("HDR ramp was not transformed");
        start=std::chrono::steady_clock::now();
        for(int i=0;i<30;i++)vfx(api.pNvVFX_Run(effect,1));cuda(api.pcudaStreamSynchronize(stream));
        std::printf("PASS TrueHDR RGBA8 to RGB10A2: %.3f ms/frame, black=%08X mid=%08X white=%08X\n",
            std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-start).count()/30,result[0],result[w/2],result[w-1]);
        for(auto& file:std::filesystem::directory_iterator(argv[1]))if(file.path().extension()==L".dll"&&GetModuleHandleW(file.path().filename().c_str()))
            std::printf("Runtime dependency: %ls\n",file.path().filename().c_str());
        api.pNvVFX_DestroyEffect(effect);cuda(api.pcudaFree(input));cuda(api.pcudaFree(output));cuda(api.pcudaStreamDestroy(stream));
        return 0;
    }catch(const std::exception& error){std::fprintf(stderr,"FAIL: %s\n",error.what());return 1;}
}
