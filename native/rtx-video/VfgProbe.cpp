#include "VfxRuntime.h"
#include <nvVFXVideoFrameGeneration.h>
#include <chrono>
#include <cstdio>
#include <vector>
#include <filesystem>
int wmain(int argc,wchar_t** argv) {
    try {
        if(argc!=2)throw std::runtime_error("Expected VFX directory");
        vfxRuntime.initialize(argv[1]);auto& a=vfxRuntime;
        a.load(L"nvVFXVideoFrameGeneration.dll");
        auto ck=[](cudaError_t e){if(e!=cudaSuccess)throw std::runtime_error(vfxRuntime.pcudaGetErrorString(e));};
        const char* step="start";auto fx=[&](NvCV_Status e){if(e)throw std::runtime_error(std::string(step)+": VFX "+std::to_string(e));};
        ck(a.pcudaSetDevice(0));cudaDeviceProp prop{};ck(a.pcudaGetDeviceProperties(&prop,0));std::printf("GPU: %s\n",prop.name);
        fx(a.pNvVFX_ConfigureLogger(3,"stderr",nullptr,nullptr));
        for(bool packed:{false,true}) {
            unsigned w=640,h=360;std::vector<unsigned> left(w*h),right(w*h),result(w*h);
            for(unsigned y=0;y<h;y++)for(unsigned x=0;x<w;x++){
                unsigned background=24+(x*7+y*11)%25;
                auto value=[&](unsigned shift){bool object=x>=180+shift&&x<280+shift&&y>=100&&y<260;unsigned g=object?200:background;
                    return packed?0xc0000000u|(g*4u)|((g*4u)<<10)|((g*4u)<<20):0xff000000u|g|(g<<8)|(g<<16);};
                left[y*w+x]=value(0);right[y*w+x]=value(40);
            }
            void *p0{},*p1{},*po{};ck(a.pcudaMalloc(&p0,w*h*4));ck(a.pcudaMalloc(&p1,w*h*4));ck(a.pcudaMalloc(&po,w*h*4));
            ck(a.pcudaMemcpy(p0,left.data(),w*h*4,cudaMemcpyHostToDevice));ck(a.pcudaMemcpy(p1,right.data(),w*h*4,cudaMemcpyHostToDevice));
            NvCVImage i0,i1,out;auto fmt=packed?NVCV_RGB10A2:NVCV_RGBA;auto type=packed?NVCV_P32:NVCV_U8;
            fx(a.pNvCVImage_Init(&i0,w,h,w*4,p0,fmt,type,NVCV_INTERLEAVED,NVCV_CUDA));
            fx(a.pNvCVImage_Init(&i1,w,h,w*4,p1,fmt,type,NVCV_INTERLEAVED,NVCV_CUDA));
            fx(a.pNvCVImage_Init(&out,w,h,w*4,po,fmt,type,NVCV_INTERLEAVED,NVCV_CUDA));
            NvVFX_Handle effect{};step="create";fx(a.pNvVFX_CreateEffect(NVVFX_FX_VIDEO_FRAME_GENERATION,&effect));
            step="setup";fx(a.pNvVFX_SetCudaStream(effect,NVVFX_CUDA_STREAM,nullptr));
            fx(a.pNvVFX_SetU32(effect,NVVFX_INPUT_WIDTH,w));fx(a.pNvVFX_SetU32(effect,NVVFX_INPUT_HEIGHT,h));
            fx(a.pNvVFX_SetU32(effect,NVVFXVIDEOFRAMEGENERATION_MODE,NVVFXVIDEOFRAMEGENERATION_MODE_LOW));
            fx(a.pNvVFX_SetU32(effect,NVVFXVIDEOFRAMEGENERATION_AUTOMATIC_SHOT_CHANGE_DETECTION_ENABLED,0));
            auto t=std::chrono::steady_clock::now();step="load";fx(a.pNvVFX_Load(effect));
            std::printf("%s Load %.1f ms\n",packed?"RGB10A2":"RGBA8",std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-t).count());
            fx(a.pNvVFX_SetImage(effect,NVVFX_OUTPUT_IMAGE,&out));fx(a.pNvVFX_SetU32(effect,NVVFXVIDEOFRAMEGENERATION_FRAME_MULTIPLIER,2));
            step="run";fx(a.pNvVFX_SetImage(effect,NVVFX_INPUT_IMAGE_0,&i0));fx(a.pNvVFX_SetImage(effect,NVVFX_INPUT_IMAGE_1,&i1));
            fx(a.pNvVFX_SetU32(effect,NVVFXVIDEOFRAMEGENERATION_FRAME_INDEX,1));fx(a.pNvVFX_Run(effect,0));ck(a.pcudaStreamSynchronize(nullptr));
            ck(a.pcudaMemcpy(result.data(),po,w*h*4,cudaMemcpyDeviceToHost));
            unsigned differentLeft{},differentRight{},lit{};double weightedX{};
            for(unsigned y=0;y<h;y++)for(unsigned x=0;x<w;x++){unsigned idx=y*w+x;differentLeft+=result[idx]!=left[idx];differentRight+=result[idx]!=right[idx];
                unsigned red=packed?(result[idx]&1023)/4:result[idx]&255;if(red>150){++lit;weightedX+=x;}}
            double center=lit?weightedX/lit:0;
            if(differentLeft<1000||differentRight<1000||center<242||center>257)throw std::runtime_error("Generated frame did not show intermediate motion");
            t=std::chrono::steady_clock::now();for(int n=0;n<12;n++)fx(a.pNvVFX_Run(effect,0));ck(a.pcudaStreamSynchronize(nullptr));
            std::printf("PASS %s midpoint x=%.2f / source centers 229.5,269.5; %.2f ms/frame\n",packed?"RGB10A2":"RGBA8",center,std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-t).count()/12);
            a.pNvVFX_DestroyEffect(effect);ck(a.pcudaFree(p0));ck(a.pcudaFree(p1));ck(a.pcudaFree(po));
        }
        for(auto& file:std::filesystem::directory_iterator(argv[1]))if(file.path().extension()==L".dll"&&GetModuleHandleW(file.path().filename().c_str()))std::printf("Loaded: %ls\n",file.path().filename().c_str());
        return 0;
    }catch(const std::exception& e){std::fprintf(stderr,"FAIL: %s\n",e.what());return 1;}
}
