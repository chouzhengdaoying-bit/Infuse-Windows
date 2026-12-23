// Winfuse's RTX Video SDK D3D11 VSR adapter. GPU textures stay on the selected device.

struct D3D11Vsr {
    ID3D11Device* device{};
    ID3D11DeviceContext* context{};
    ID3D11Texture2D* output{};
    NVSDK_NGX_Parameter* parameters{};
    NVSDK_NGX_Handle* feature{};
    bool initialized{};
    bool ngx(NVSDK_NGX_Result result){if(NVSDK_NGX_FAILED(result)){errorCode=result;active=0;return false;}return true;}
    ~D3D11Vsr(){
        if(output)output->Release();
        if(feature)NVSDK_NGX_D3D11_ReleaseFeature(feature);
        if(parameters)NVSDK_NGX_D3D11_DestroyParameters(parameters);
        if(initialized)NVSDK_NGX_D3D11_Shutdown1(device);
        if(context)context->Release();if(device)device->Release();
        active=0;
    }
    bool init(ID3D11Device* d){
        device=d;device->AddRef();device->GetImmediateContext(&context);
        wchar_t path[MAX_PATH],temp[MAX_PATH];GetModuleFileNameW(moduleHandle,path,MAX_PATH);
        std::wstring folder=path;folder.resize(folder.find_last_of(L"\\/"));
        const wchar_t* paths[]={folder.c_str()};NVSDK_NGX_FeatureCommonInfo info{};
        info.PathListInfo.Path=paths;info.PathListInfo.Length=1;GetTempPathW(MAX_PATH,temp);
        if(!ngx(NVSDK_NGX_D3D11_Init(0,temp,device,&info)))return false;
        initialized=true;
        if(!ngx(NVSDK_NGX_D3D11_GetCapabilityParameters(&parameters)))return false;
        int supported=0;if(!ngx(parameters->Get(NVSDK_NGX_Parameter_VSR_Available,&supported))||!supported)return false;
        NVSDK_NGX_Feature_Create_Params create{};
        return ngx(NGX_D3D11_CREATE_VSR_EXT(context,&feature,parameters,&create));
    }
    ID3D11Resource* run(ID3D11Resource* input,int w,int h,int ow,int oh,int quality){
        ID3D11Texture2D* texture{};
        if(FAILED(input->QueryInterface(__uuidof(ID3D11Texture2D),reinterpret_cast<void**>(&texture))))return nullptr;
        D3D11_TEXTURE2D_DESC description{};texture->GetDesc(&description);texture->Release();
        D3D11_TEXTURE2D_DESC current{};if(output)output->GetDesc(&current);
        if(!output||current.Width!=unsigned(ow)||current.Height!=unsigned(oh)||current.Format!=description.Format){
            if(output){output->Release();output=nullptr;}
            description.Width=ow;description.Height=oh;description.MipLevels=description.ArraySize=1;
            description.SampleDesc={1,0};description.Usage=D3D11_USAGE_DEFAULT;
            description.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS|D3D11_BIND_RENDER_TARGET;
            description.CPUAccessFlags=description.MiscFlags=0;
            if(FAILED(device->CreateTexture2D(&description,nullptr,&output))){errorCode=0xE0000040;active=0;return nullptr;}
        }
        // The renderer binds a complete pipeline for its next pass. Detach the
        // input render target before SDK execution to avoid SRV/RTV conflicts.
        context->OMSetRenderTargets(0,nullptr,nullptr);
        NVSDK_NGX_D3D11_VSR_Eval_Params eval{};eval.pInput=input;eval.pOutput=output;
        eval.InputSubrectSize={unsigned(w),unsigned(h)};eval.OutputSubrectSize={unsigned(ow),unsigned(oh)};
        eval.QualityLevel=NVSDK_NGX_VSR_QualityLevel(std::clamp(quality,1,4));
        if(!ngx(NGX_D3D11_EVALUATE_VSR_EXT(context,feature,parameters,&eval)))return nullptr;
        active=1;++vsrFrames;return output;
    }
};
