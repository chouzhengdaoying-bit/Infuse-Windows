// D3D11 RTX Video adapter. Source TrueHDR runs in winfuse-vfg.dll.
#include <windows.h>
#include <d3d11.h>
#include <libplacebo/d3d11.h>
#include <libplacebo/renderer.h>
#include <libplacebo/dispatch.h>
#include <libplacebo/shaders/sampling.h>
#include <nvsdk_ngx_helpers_vsr.h>
#include <atomic>
#include <algorithm>
#include <cmath>
#include <mutex>
#include <string>
namespace {
std::mutex sdkGate;
std::atomic<unsigned> active{0},errorCode{0},sourceFormat{0};
std::atomic<unsigned long long> vsrFrames{0},hdrFrames{0};
HMODULE moduleHandle;
#include "D3D11Vsr.h"
struct Hook {
    pl_hook hook{};pl_hook_par parameters[4]{};
    pl_var_data vsr{},hdr{},quality{},displayHdr{};
    pl_gpu gpu{};D3D11Vsr sdk;
    ID3D11Texture2D* input{};ID3D11Resource* lastOutput{};
    pl_tex inputView{},outputView{};
    bool initialized{},failed{};int iw{},ih{},owLast{},ohLast{};DXGI_FORMAT format{};
    ~Hook(){pl_gpu_finish(gpu);clear();}
    void clear(){pl_tex_destroy(gpu,&inputView);pl_tex_destroy(gpu,&outputView);if(input){input->Release();input=nullptr;}lastOutput=nullptr;}
    bool prepare(int w,int h,bool ten){
        auto fmt=ten?DXGI_FORMAT_R10G10B10A2_UNORM:DXGI_FORMAT_R8G8B8A8_UNORM;
        if(input&&iw==w&&ih==h&&format==fmt)return true;
        clear();D3D11_TEXTURE2D_DESC d{};d.Width=w;d.Height=h;d.MipLevels=d.ArraySize=1;
        d.Format=fmt;d.SampleDesc={1,0};d.Usage=D3D11_USAGE_DEFAULT;
        d.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET|D3D11_BIND_UNORDERED_ACCESS;
        if(FAILED(sdk.device->CreateTexture2D(&d,nullptr,&input)))return false;
        pl_d3d11_wrap_params wrap{};wrap.tex=input;
        inputView=pl_d3d11_wrap(gpu,&wrap);iw=w;ih=h;format=fmt;return inputView!=nullptr;
    }
    pl_hook_res evaluate(const pl_hook_params* p){
        pl_hook_res result{};bool sourceHdr=pl_color_space_is_hdr(p->orig_color);
        sourceFormat=sourceHdr?1:p->orig_color->transfer!=PL_COLOR_TRC_UNKNOWN?2:0;
        int w=std::max(1,int(std::round(std::abs(p->rect.x1-p->rect.x0))));
        int h=std::max(1,int(std::round(std::abs(p->rect.y1-p->rect.y0))));
        bool use=vsr.i==1||(vsr.i==0&&std::max(w,h)<3840&&std::min(w,h)<2160);
        if(failed||!use){active=0;return result;}
        if(!initialized){auto d=pl_d3d11_get(gpu);if(!d||!sdk.init(d->device)){failed=true;return result;}initialized=true;}
        double scale=std::clamp(std::min({2.0,3840.0/w,2160.0/h,std::abs(p->dst_rect.x1-p->dst_rect.x0)/double(w),std::abs(p->dst_rect.y1-p->dst_rect.y0)/double(h)}),1.0,2.0);
        int ow=int(std::round(w*scale)),oh=int(std::round(h*scale));
        bool ten=pl_color_space_is_hdr(&p->color)||p->orig_repr->bits.color_depth>8;
        if(!prepare(w,h,ten)){failed=true;errorCode=0xE0000043;return result;}
        // Persistent SDK textures share libplacebo's D3D11 immediate context.
        auto sh=pl_dispatch_begin(p->dispatch);pl_sample_src src{};
        src.tex=p->tex;src.rect=p->rect;src.new_w=w;src.new_h=h;src.components=4;
        if(!pl_shader_sample_nearest(sh,&src)){pl_dispatch_abort(p->dispatch,&sh);failed=true;return result;}
        pl_dispatch_params dispatch{};dispatch.shader=&sh;dispatch.target=inputView;
        if(!pl_dispatch_finish(p->dispatch,&dispatch)){failed=true;return result;}
        if(ow!=owLast||oh!=ohLast){pl_tex_destroy(gpu,&outputView);lastOutput=nullptr;owLast=ow;ohLast=oh;}
        auto output=sdk.run(input,w,h,ow,oh,quality.i);if(!output){failed=true;return result;}
        if(output!=lastOutput){pl_tex_destroy(gpu,&outputView);pl_d3d11_wrap_params wrap{};wrap.tex=output;outputView=pl_d3d11_wrap(gpu,&wrap);lastOutput=output;}
        if(!outputView){failed=true;errorCode=0xE0000044;return result;}
        result.output=PL_HOOK_SIG_TEX;result.tex=outputView;result.components=3;
        result.repr=p->repr;result.repr.bits={};result.color=p->color;result.rect={0,0,float(ow),float(oh)};return result;
    }
};
pl_hook_res evaluate(void* priv,const pl_hook_params* p) noexcept {
    std::lock_guard lock(sdkGate);try{return static_cast<Hook*>(priv)->evaluate(p);}catch(...){static_cast<Hook*>(priv)->failed=true;errorCode=0xE0000045;active=0;return {};}
}
}
extern "C" __declspec(dllexport) const pl_hook* WinfuseRtxCreate(pl_gpu gpu) noexcept {
    try{std::lock_guard lock(sdkGate);if(!pl_d3d11_get(gpu))return nullptr;
        auto h=new Hook;h->gpu=gpu;h->quality.i=1;
        h->hook.stages=PL_HOOK_RGB;h->hook.input=PL_HOOK_SIG_TEX;h->hook.priv=h;h->hook.hook=evaluate;
        h->hook.signature=reinterpret_cast<uintptr_t>(h);h->hook.parameters=h->parameters;h->hook.num_parameters=4;
        const char* names[]={"vsr","hdr","quality","display_hdr"};pl_var_data* values[]={&h->vsr,&h->hdr,&h->quality,&h->displayHdr};
        for(int i=0;i<4;++i){auto& p=h->parameters[i];p.name=names[i];p.type=PL_VAR_SINT;p.mode=PL_HOOK_PAR_VARIABLE;p.data=values[i];p.initial.i=i==2?1:0;p.minimum.i=i==2?1:0;p.maximum.i=i==2?4:i==3?1:2;}
        active=errorCode=sourceFormat=0;vsrFrames=hdrFrames=0;return &h->hook;
    }catch(...){return nullptr;}
}
extern "C" __declspec(dllexport) void WinfuseRtxDestroy(const pl_hook* hook) noexcept {if(!hook)return;std::lock_guard lock(sdkGate);delete static_cast<Hook*>(hook->priv);}
struct WinfuseRtxStatus {unsigned size,active,error,reserved;unsigned long long vsrFrames,hdrFrames;};
extern "C" __declspec(dllexport) void* WinfuseD3D11VsrCreate(ID3D11Device* device) noexcept {
    std::lock_guard lock(sdkGate);
    try {auto* state=new D3D11Vsr;active=errorCode=sourceFormat=0;vsrFrames=hdrFrames=0;
        if(state->init(device))return state;delete state;return nullptr;}catch(...){errorCode=0xE0000041;return nullptr;}
}
extern "C" __declspec(dllexport) ID3D11Resource* WinfuseD3D11VsrRun(void* state,ID3D11Resource* input,int w,int h,int ow,int oh,int quality,int sourceState) noexcept {
    std::lock_guard lock(sdkGate);
    sourceFormat=sourceState;
    try{return static_cast<D3D11Vsr*>(state)->run(input,w,h,ow,oh,quality);}catch(...){errorCode=0xE0000042;active=0;return nullptr;}
}
extern "C" __declspec(dllexport) void WinfuseD3D11VsrDestroy(void* state) noexcept {
    std::lock_guard lock(sdkGate);delete static_cast<D3D11Vsr*>(state);
}
extern "C" __declspec(dllexport) int WinfuseRtxGetStatus(WinfuseRtxStatus* status) noexcept {
    if(!status||status->size!=sizeof(*status))return 0;
    status->active=active.load();status->error=errorCode.load();status->reserved=sourceFormat.load();status->vsrFrames=vsrFrames.load();status->hdrFrames=hdrFrames.load();return 1;
}
BOOL WINAPI DllMain(HINSTANCE instance,DWORD reason,LPVOID) {
    if(reason==DLL_PROCESS_ATTACH){moduleHandle=instance;DisableThreadLibraryCalls(instance);}return TRUE;
}
