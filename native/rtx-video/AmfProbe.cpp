// Local numerical validation of the AMD AMF texture pipeline.
#include "WinfuseAmfHook.cpp"
#include <cstdio>
#include <vector>
#include <bit>
unsigned short half(float f){if(f<.00006103515625f)return 0;auto u=std::bit_cast<unsigned>(f);return (unsigned short)(((u>>16)&0x8000)|((((u>>23)&255)-127+15)<<10)|((u>>13)&1023));}
double nits(double pq){double m1=2610.0/16384,m2=2523.0/32,c1=3424.0/4096,c2=2413.0/128,c3=2392.0/128;double v=std::pow(pq,1/m2);return 10000*std::pow(std::max(v-c1,0.0)/(c2-c3*v),1/m1);}
int main(){try{
    IDXGIFactory1* factory{};if(FAILED(CreateDXGIFactory1(__uuidof(IDXGIFactory1),(void**)&factory)))return 1;IDXGIAdapter1* chosen{};
    for(UINT i=0;;i++){IDXGIAdapter1* adapter{};if(FAILED(factory->EnumAdapters1(i,&adapter)))break;DXGI_ADAPTER_DESC1 desc{};adapter->GetDesc1(&desc);if(desc.VendorId==0x1002){chosen=adapter;break;}adapter->Release();}factory->Release();if(!chosen)throw std::runtime_error("AMD adapter missing");
    ID3D11Device* device{};ID3D11DeviceContext* immediate{};if(FAILED(D3D11CreateDevice(chosen,D3D_DRIVER_TYPE_UNKNOWN,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,nullptr,0,D3D11_SDK_VERSION,&device,nullptr,&immediate)))throw std::runtime_error("AMD D3D11 creation failed");chosen->Release();
    Pipeline pipeline;pipeline.init(device);std::vector<unsigned> pixels(128*64);unsigned levels[]={0,64,128,255};for(int y=0;y<64;y++)for(int x=0;x<128;x++){auto v=levels[x/32];pixels[y*128+x]=0xff000000|v|(v<<8)|(v<<16);}
    D3D11_TEXTURE2D_DESC desc{};desc.Width=128;desc.Height=64;desc.MipLevels=desc.ArraySize=1;desc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;desc.SampleDesc={1,0};desc.Usage=D3D11_USAGE_DEFAULT;desc.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET|D3D11_BIND_UNORDERED_ACCESS;
    D3D11_SUBRESOURCE_DATA init{pixels.data(),128*4,0};ID3D11Texture2D* input{};if(FAILED(device->CreateTexture2D(&desc,&init,&input)))throw std::runtime_error("Probe input failed");
    for(bool hdr:{false,true})for(bool sr:{false,true}){
        ID3D11Texture2D* linear{};if(hdr){std::vector<unsigned short> values(128*64*4);for(int y=0;y<64;y++)for(int x=0;x<128;x++){float l=.0203f*std::pow(levels[x/32]/255.f,2.2f);float power=std::pow(l,.1593017578125f);float v=std::pow((.8359375f+18.8515625f*power)/(1+18.6875f*power),78.84375f);for(int c=0;c<3;c++)values[(y*128+x)*4+c]=half(v);values[(y*128+x)*4+3]=half(1);}
            auto d=desc;d.Width=128;d.Height=64;d.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;d.Usage=D3D11_USAGE_DEFAULT;d.CPUAccessFlags=d.MiscFlags=0;d.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET|D3D11_BIND_UNORDERED_ACCESS;D3D11_SUBRESOURCE_DATA data{values.data(),128*8,0};if(FAILED(device->CreateTexture2D(&d,&data,&linear)))throw std::runtime_error("Linear input failed");}
        auto output=pipeline.run(hdr?linear:input,128,64,sr?256:128,sr?128:64,sr,hdr);if(linear)linear->Release();output->GetDesc(&desc);desc.Usage=D3D11_USAGE_STAGING;desc.BindFlags=desc.MiscFlags=0;desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;ID3D11Texture2D* staging{};if(FAILED(device->CreateTexture2D(&desc,nullptr,&staging)))throw std::runtime_error("Probe staging failed");immediate->CopyResource(staging,output);D3D11_MAPPED_SUBRESOURCE read{};if(FAILED(immediate->Map(staging,0,D3D11_MAP_READ,0,&read)))throw std::runtime_error("Probe map failed");
        std::printf("hdr=%d sr=%d format=%u size=%ux%u values:",hdr,sr,unsigned(desc.Format),desc.Width,desc.Height);double previous=-1;
        for(int k=0;k<4;k++){unsigned x=(k*32+16)*(sr?2:1),y=32*(sr?2:1);auto pixel=((unsigned*)((char*)read.pData+y*read.RowPitch))[x];double value=hdr?(pixel&1023)/1023.0:(pixel&255)/255.0;auto luminance=hdr?nits(value):value;std::printf(" %.6f/%.3f",value,luminance);if(luminance<=previous)throw std::runtime_error("Non-monotonic AMD output");previous=luminance;if(hdr&&k==3&&(luminance<50||luminance>400))throw std::runtime_error("SDR white mapped outside a safe HDR paper-white range");}
        std::printf("\n");immediate->Unmap(staging,0);staging->Release();
    }
    input->Release();immediate->Release();device->Release();std::printf("PASS AMF VideoSR/HDR formats and monotonic grayscale with bounded HDR white\n");return 0;
}catch(const std::exception& error){std::printf("FAIL %s; AMF=%u\n",error.what(),lastError.load());return 1;}}
