// AMD AMF VideoSR / HDR color mapping on the display's D3D11 device.
// Copyright (c) 2026 Winfuse contributors. GPL-2.0-or-later.
#include <windows.h>
#include <d3d11.h>
#include <d3d11_1.h>
#include <d3d11_4.h>
#include <dxgi.h>
#include <AMF/core/Factory.h>
#include <AMF/core/Buffer.h>
#include <AMF/components/HQScaler.h>
#include <AMF/components/VideoConverter.h>
#include <AMF/components/ColorSpace.h>
#include <libplacebo/d3d11.h>
#include <libplacebo/renderer.h>
#include <libplacebo/dispatch.h>
#include <libplacebo/shaders/sampling.h>
#include <libplacebo/shaders/colorspace.h>
#include <atomic>
#include <algorithm>
#include <chrono>
#include <cmath>
#include <mutex>
#include <stdexcept>
#include <cstdio>
namespace {
std::atomic<unsigned> active{},lastError{};std::atomic<unsigned long long> srFrames{},hdrFrames{};
std::mutex gate;
void check(AMF_RESULT result){if(result!=AMF_OK){lastError=unsigned(result);throw std::runtime_error("AMF operation failed");}}
struct Pipeline {
    HMODULE runtime{};amf::AMFFactory* factory{};amf::AMFContextPtr context;
    amf::AMFComponentPtr scaler,converter;amf::AMFSurfacePtr retained;
    int iw{},ih{},ow{},oh{},format=-1;bool configuredHdr{},configuredSr{};
    ~Pipeline(){if(scaler)scaler->Terminate();if(converter)converter->Terminate();retained=nullptr;scaler=nullptr;converter=nullptr;if(context)context->Terminate();context=nullptr;if(runtime)FreeLibrary(runtime);}
    void init(ID3D11Device* device){
        IDXGIDevice* dxgi{};IDXGIAdapter* adapter{};DXGI_ADAPTER_DESC desc{};
        if(FAILED(device->QueryInterface(__uuidof(IDXGIDevice),(void**)&dxgi)))throw std::runtime_error("DXGI device unavailable");
        auto hr=dxgi->GetAdapter(&adapter);dxgi->Release();if(FAILED(hr))throw std::runtime_error("DXGI adapter unavailable");
        hr=adapter->GetDesc(&desc);adapter->Release();if(FAILED(hr)||desc.VendorId!=0x1002)throw std::runtime_error("AMF enhancement requires the selected AMD GPU");
        runtime=LoadLibraryExW(L"amfrt64.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);if(!runtime)throw std::runtime_error("AMD AMF driver runtime unavailable");
        auto init=(AMFInit_Fn)GetProcAddress(runtime,AMF_INIT_FUNCTION_NAME);if(!init)throw std::runtime_error("AMF entrypoint unavailable");
        check(init(AMF_FULL_VERSION,&factory));check(factory->CreateContext(&context));check(context->InitDX11(device,amf::AMF_DX11_1));
        ID3D11DeviceContext* immediate{};device->GetImmediateContext(&immediate);ID3D11Multithread* protection{};
        if(SUCCEEDED(immediate->QueryInterface(__uuidof(ID3D11Multithread),(void**)&protection))){protection->SetMultithreadProtected(TRUE);protection->Release();}immediate->Release();
    }
    amf::AMFSurfacePtr process(amf::AMFComponent* component,amf::AMFSurface* source){
        check(component->SubmitInput(source));amf::AMFDataPtr data;auto deadline=std::chrono::steady_clock::now()+std::chrono::milliseconds(100);
        for(;;){auto status=component->QueryOutput(&data);if(status==AMF_OK&&data)break;if(status!=AMF_REPEAT&&status!=AMF_OK)check(status);if(std::chrono::steady_clock::now()>=deadline)throw std::runtime_error("AMF output timeout");Sleep(0);}
        amf::AMFSurfacePtr surface(data);if(!surface)throw std::runtime_error("AMF output surface missing");return surface;
    }
    ID3D11Texture2D* run(ID3D11Texture2D* texture,int w,int h,int outW,int outH,bool sr,bool hdr){
        D3D11_TEXTURE2D_DESC desc{};texture->GetDesc(&desc);
        auto input=desc.Format==DXGI_FORMAT_R16G16B16A16_FLOAT?amf::AMF_SURFACE_RGBA_F16:desc.Format==DXGI_FORMAT_R10G10B10A2_UNORM?amf::AMF_SURFACE_R10G10B10A2:amf::AMF_SURFACE_RGBA;
        if(w!=iw||h!=ih||outW!=ow||outH!=oh||int(input)!=format||sr!=configuredSr||hdr!=configuredHdr){
            if(scaler)scaler->Terminate();if(converter)converter->Terminate();scaler=nullptr;converter=nullptr;
            if(hdr){
                check(factory->CreateComponent(context,AMFVideoConverter,&converter));
                check(converter->SetProperty(AMF_VIDEO_CONVERTER_MEMORY_TYPE,amf_int64(amf::AMF_MEMORY_DX11)));
                check(converter->SetProperty(AMF_VIDEO_CONVERTER_COMPUTE_DEVICE,amf_int64(amf::AMF_MEMORY_COMPUTE_FOR_DX11)));
                check(converter->SetProperty(AMF_VIDEO_CONVERTER_OUTPUT_FORMAT,amf_int64(amf::AMF_SURFACE_R10G10B10A2)));
                check(converter->SetProperty(AMF_VIDEO_CONVERTER_INPUT_TRANSFER_CHARACTERISTIC,amf_int64(AMF_COLOR_TRANSFER_CHARACTERISTIC_SMPTE2084)));
                check(converter->SetProperty(AMF_VIDEO_CONVERTER_INPUT_COLOR_PRIMARIES,amf_int64(AMF_COLOR_PRIMARIES_BT2020)));
                check(converter->SetProperty(AMF_VIDEO_CONVERTER_INPUT_COLOR_RANGE,amf_int64(AMF_COLOR_RANGE_FULL)));
                check(converter->SetProperty(AMF_VIDEO_CONVERTER_OUTPUT_TRANSFER_CHARACTERISTIC,amf_int64(AMF_COLOR_TRANSFER_CHARACTERISTIC_SMPTE2084)));
                check(converter->SetProperty(AMF_VIDEO_CONVERTER_OUTPUT_COLOR_PRIMARIES,amf_int64(AMF_COLOR_PRIMARIES_BT2020)));
                check(converter->SetProperty(AMF_VIDEO_CONVERTER_OUTPUT_COLOR_RANGE,amf_int64(AMF_COLOR_RANGE_FULL)));
                amf::AMFBufferPtr before,after;check(context->AllocBuffer(amf::AMF_MEMORY_HOST,sizeof(AMFHDRMetadata),&before));check(context->AllocBuffer(amf::AMF_MEMORY_HOST,sizeof(AMFHDRMetadata),&after));
                AMFHDRMetadata inMeta{};inMeta.maxMasteringLuminance=203*10000;inMeta.maxContentLightLevel=203;inMeta.maxFrameAverageLightLevel=203;
                AMFHDRMetadata outMeta=inMeta;
                memcpy(before->GetNative(),&inMeta,sizeof(inMeta));memcpy(after->GetNative(),&outMeta,sizeof(outMeta));
                check(converter->SetProperty(AMF_VIDEO_CONVERTER_INPUT_HDR_METADATA,before.GetPtr()));check(converter->SetProperty(AMF_VIDEO_CONVERTER_OUTPUT_HDR_METADATA,after.GetPtr()));
                check(converter->SetProperty(AMF_VIDEO_CONVERTER_LINEAR_RGB,false));
                check(converter->Init(input,w,h));
            }
            if(sr){
                check(factory->CreateComponent(context,AMFHQScaler,&scaler));
                check(scaler->SetProperty(AMF_HQ_SCALER_ENGINE_TYPE,amf_int64(amf::AMF_MEMORY_DX11)));
                check(scaler->SetProperty(AMF_HQ_SCALER_ALGORITHM,amf_int64(AMF_HQ_SCALER_ALGORITHM_VIDEOSR1_0)));
                check(scaler->SetProperty(AMF_HQ_SCALER_OUTPUT_SIZE,AMFConstructSize(outW,outH)));
                check(scaler->SetProperty(AMF_HQ_SCALER_SHARPNESS,0.5));
                check(scaler->SetProperty(AMF_HQ_SCALER_FROM_SRGB,false));
                check(scaler->Init(hdr?amf::AMF_SURFACE_R10G10B10A2:input,w,h));
            }
            iw=w;ih=h;ow=outW;oh=outH;format=int(input);configuredSr=sr;configuredHdr=hdr;
        }
        amf::AMFSurfacePtr surface;check(context->CreateSurfaceFromDX11Native(texture,&surface,nullptr));
        if(hdr)surface=process(converter,surface);if(sr)surface=process(scaler,surface);
        retained=surface;auto plane=surface->GetPlane(amf::AMF_PLANE_PACKED);if(!plane)throw std::runtime_error("AMF packed plane missing");
        if(hdr)++hdrFrames;if(sr)++srFrames;active=(sr?1:0)|(hdr?2:0);return static_cast<ID3D11Texture2D*>(plane->GetNative());
    }
};
struct Hook {
    pl_hook hook{};pl_hook_par parameters[3]{};pl_var_data sr{},hdr{},displayHdr{};
    pl_gpu gpu{};Pipeline pipeline;ID3D11Texture2D* input{};ID3D11Texture2D* last{};pl_tex inputView{},outputView{};int iw{},ih{};DXGI_FORMAT inputFormat{};bool initialized{},failed{};
    ~Hook(){pl_gpu_finish(gpu);pl_tex_destroy(gpu,&inputView);pl_tex_destroy(gpu,&outputView);if(input)input->Release();}
    pl_hook_res evaluate(const pl_hook_params* p){
        pl_hook_res result{};if(failed)return result;
        int w=std::max(1,int(std::round(std::abs(p->rect.x1-p->rect.x0)))),h=std::max(1,int(std::round(std::abs(p->rect.y1-p->rect.y0))));
        bool useSr=sr.i==1||(sr.i==0&&std::max(w,h)<3840&&std::min(w,h)<2160);
        bool useHdr=!pl_color_space_is_hdr(p->orig_color)&&(hdr.i==1||(hdr.i==0&&displayHdr.i==1));
        if(!useSr&&!useHdr){active=0;return result;}
        auto d=pl_d3d11_get(gpu);if(!d)throw std::runtime_error("AMF hook requires D3D11");
        if(!initialized){pipeline.init(d->device);initialized=true;}
        bool packed=pl_color_space_is_hdr(&p->color)||p->orig_repr->bits.color_depth>8;
        auto desiredFormat=useHdr?DXGI_FORMAT_R16G16B16A16_FLOAT:packed?DXGI_FORMAT_R10G10B10A2_UNORM:DXGI_FORMAT_R8G8B8A8_UNORM;
        if(!input||iw!=w||ih!=h||inputFormat!=desiredFormat){
            pl_tex_destroy(gpu,&inputView);if(input){input->Release();input=nullptr;}
            D3D11_TEXTURE2D_DESC desc{};desc.Width=w;desc.Height=h;desc.MipLevels=desc.ArraySize=1;desc.Format=desiredFormat;desc.SampleDesc={1,0};desc.Usage=D3D11_USAGE_DEFAULT;desc.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET|D3D11_BIND_UNORDERED_ACCESS;
            if(FAILED(d->device->CreateTexture2D(&desc,nullptr,&input)))throw std::runtime_error("AMF input allocation failed");
            pl_d3d11_wrap_params wrap{};wrap.tex=input;inputView=pl_d3d11_wrap(gpu,&wrap);iw=w;ih=h;inputFormat=desiredFormat;
        }
        if(!inputView)throw std::runtime_error("AMF input view missing");
        auto shader=pl_dispatch_begin(p->dispatch);pl_sample_src source{};source.tex=p->tex;source.rect=p->rect;source.new_w=w;source.new_h=h;source.components=4;
        if(!pl_shader_sample_nearest(shader,&source)){pl_dispatch_abort(p->dispatch,&shader);throw std::runtime_error("AMF source sample failed");}
        if(useHdr){
            // Explicit absolute-luminance mapping is necessary: AMF's RGB/RGB
            // converter does not consistently honor transfer metadata. Prepare
            // BT.2020/PQ at 203-nit SDR white in float; AMF packs it to 10 bit.
            pl_shader_linearize(shader,&p->color);
            auto primaries=p->color.primaries==PL_COLOR_PRIM_UNKNOWN?PL_COLOR_PRIM_BT_709:p->color.primaries;
            auto matrix=pl_get_color_mapping_matrix(pl_raw_primaries_get(primaries),pl_raw_primaries_get(PL_COLOR_PRIM_BT_2020),PL_INTENT_RELATIVE_COLORIMETRIC);
            char body[1800];auto& m=matrix.m;
            std::snprintf(body,sizeof(body),"vec3 v=mat3(%.9g,%.9g,%.9g,%.9g,%.9g,%.9g,%.9g,%.9g,%.9g)*color.rgb; v=pow(clamp(v*0.0203,vec3(0.0),vec3(1.0)),vec3(0.1593017578125)); color.rgb=pow((vec3(0.8359375)+18.8515625*v)/(vec3(1.0)+18.6875*v),vec3(78.84375));",m[0][0],m[1][0],m[2][0],m[0][1],m[1][1],m[2][1],m[0][2],m[1][2],m[2][2]);
            pl_custom_shader normalize{};normalize.input=normalize.output=PL_SHADER_SIG_COLOR;normalize.body=body;
            if(!pl_shader_custom(shader,&normalize)){pl_dispatch_abort(p->dispatch,&shader);throw std::runtime_error("AMF HDR normalization failed");}
        }
        pl_dispatch_params dispatch{};dispatch.shader=&shader;dispatch.target=inputView;if(!pl_dispatch_finish(p->dispatch,&dispatch))throw std::runtime_error("AMF source dispatch failed");
        double scale=useSr?std::clamp(std::min({2.0,3840.0/w,2160.0/h,std::abs(p->dst_rect.x1-p->dst_rect.x0)/double(w),std::abs(p->dst_rect.y1-p->dst_rect.y0)/double(h)}),1.0,2.0):1;
        int ow=int(std::round(w*scale)),oh=int(std::round(h*scale));
        ID3D11DeviceContext* immediate{};d->device->GetImmediateContext(&immediate);immediate->OMSetRenderTargets(0,nullptr,nullptr);immediate->Flush();immediate->Release();
        auto output=pipeline.run(input,w,h,ow,oh,useSr,useHdr);if(!output)throw std::runtime_error("AMF output texture missing");
        if(output!=last){pl_tex_destroy(gpu,&outputView);pl_d3d11_wrap_params wrap{};wrap.tex=output;outputView=pl_d3d11_wrap(gpu,&wrap);last=output;}
        if(!outputView)throw std::runtime_error("AMF output view missing");
        result.output=PL_HOOK_SIG_TEX;result.tex=outputView;result.components=3;result.repr=p->repr;result.repr.bits={};result.color=p->color;result.rect={0,0,float(ow),float(oh)};
        if(useHdr){result.color.primaries=PL_COLOR_PRIM_BT_2020;result.color.transfer=PL_COLOR_TRC_PQ;result.color.hdr={};result.color.hdr.max_luma=203;result.repr.sys=PL_COLOR_SYSTEM_RGB;result.repr.levels=PL_COLOR_LEVELS_FULL;}
        return result;
    }
};
pl_hook_res evaluate(void* value,const pl_hook_params* p) noexcept{std::lock_guard lock(gate);auto h=static_cast<Hook*>(value);try{return h->evaluate(p);}catch(...){h->failed=true;active=0;if(!lastError)lastError=0xE1000001;return {};}}
}
extern "C" __declspec(dllexport) const pl_hook* WinfuseAmfCreate(pl_gpu gpu) noexcept{
    try{std::lock_guard lock(gate);if(!pl_d3d11_get(gpu))return nullptr;auto h=new Hook;h->gpu=gpu;h->hook.stages=PL_HOOK_RGB;h->hook.input=PL_HOOK_SIG_TEX;h->hook.priv=h;h->hook.hook=evaluate;h->hook.signature=reinterpret_cast<uintptr_t>(h);h->hook.parameters=h->parameters;h->hook.num_parameters=3;
        const char* names[]={"amf_sr","amf_hdr","amf_display_hdr"};pl_var_data* values[]={&h->sr,&h->hdr,&h->displayHdr};for(int i=0;i<3;i++){auto& p=h->parameters[i];p.name=names[i];p.type=PL_VAR_SINT;p.mode=PL_HOOK_PAR_VARIABLE;p.data=values[i];p.initial.i=0;p.minimum.i=0;p.maximum.i=i==2?1:2;}
        active=lastError=0;srFrames=hdrFrames=0;return &h->hook;
    }catch(...){return nullptr;}
}
extern "C" __declspec(dllexport) void WinfuseAmfDestroy(const pl_hook* hook) noexcept{if(!hook)return;std::lock_guard lock(gate);delete static_cast<Hook*>(hook->priv);active=0;}
struct Status{unsigned size,active,error,reserved;unsigned long long sr,hdr;};
extern "C" __declspec(dllexport) int WinfuseAmfGetStatus(Status* status) noexcept{if(!status||status->size!=sizeof(Status))return 0;*status={sizeof(Status),active.load(),lastError.load(),0,srFrames.load(),hdrFrames.load()};return 1;}
