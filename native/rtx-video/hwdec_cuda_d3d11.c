/* Winfuse CUDA -> D3D11 plane interop, LGPL-2.1-or-later. */
#include "hwdec_cuda.h"
#include "video/out/d3d11/ra_d3d11.h"

#define CHECK_M(x) check_cu(mapper->owner, (x), #x)
#define CHECK_H(x) check_cu(hw, (x), #x)

struct ext_d3d11 {
    CUgraphicsResource resource;
    bool mapped;
};

static bool ext_init(struct ra_hwdec_mapper *mapper,
                     const struct ra_format *format, int n)
{
    struct cuda_hw_priv *owner=mapper->owner->priv;
    struct cuda_mapper_priv *p=mapper->priv;
    struct ext_d3d11 *e=talloc_zero(p,struct ext_d3d11);
    p->ext[n]=e;
    struct ra_tex_params params={
        .dimensions=2,.w=mp_image_plane_w(&p->layout,n),
        .h=mp_image_plane_h(&p->layout,n),.d=1,
        .format=format,.render_src=true,.src_linear=format->linear_filter,
    };
    mapper->tex[n]=ra_tex_create(mapper->ra,&params);
    if(!mapper->tex[n])return false;
    ID3D11Resource *raw=ra_d3d11_get_raw_tex(mapper->ra,mapper->tex[n],NULL);
    if(!raw)return false;
    int result=CHECK_M(owner->cu->cuGraphicsD3D11RegisterResource(&e->resource,raw,0));
    ID3D11Resource_Release(raw);
    return result>=0;
}

static bool ext_wait_all(const struct ra_hwdec_mapper *mapper)
{
    struct cuda_hw_priv *owner=mapper->owner->priv;
    struct cuda_mapper_priv *p=mapper->priv;
    CUgraphicsResource resources[4];
    int count=p->layout.num_planes;
    for(int n=0;n<count;n++)resources[n]=((struct ext_d3d11*)p->ext[n])->resource;
    if(CHECK_M(owner->cu->cuGraphicsMapResources(count,resources,0))<0)return false;
    for(int n=0;n<count;n++)((struct ext_d3d11*)p->ext[n])->mapped=true;
    for(int n=0;n<count;n++)
        if(CHECK_M(owner->cu->cuGraphicsSubResourceGetMappedArray(&p->cu_array[n],resources[n],0,0))<0)return false;
    return true;
}
static bool ext_signal_all(const struct ra_hwdec_mapper *mapper)
{
    struct cuda_hw_priv *owner=mapper->owner->priv;
    struct cuda_mapper_priv *p=mapper->priv;
    CUgraphicsResource resources[4];int count=0;
    for(int n=0;n<p->layout.num_planes;n++){
        struct ext_d3d11 *e=p->ext[n];if(e&&e->mapped)resources[count++]=e->resource;
    }
    if(count&&CHECK_M(owner->cu->cuGraphicsUnmapResources(count,resources,0))<0)return false;
    for(int n=0;n<p->layout.num_planes;n++){
        struct ext_d3d11 *e=p->ext[n];if(e)e->mapped=false;p->cu_array[n]=NULL;
    }
    return true;
}

static void ext_uninit(const struct ra_hwdec_mapper *mapper,int n)
{
    struct cuda_hw_priv *owner=mapper->owner->priv;
    struct cuda_mapper_priv *p=mapper->priv;
    struct ext_d3d11 *e=p->ext[n];
    if(!e)return;
    if(e->mapped)CHECK_M(owner->cu->cuGraphicsUnmapResources(1,&e->resource,0));
    if(e->resource)CHECK_M(owner->cu->cuGraphicsUnregisterResource(e->resource));
    talloc_free(e);p->ext[n]=NULL;
}

static void ext_abort(const struct ra_hwdec_mapper *mapper)
{
    ext_signal_all(mapper);
}

static bool d3d11_check(const struct ra_hwdec *hw)
{
    return ra_is_d3d11(hw->ra_ctx->ra);
}

static bool d3d11_init(const struct ra_hwdec *hw)
{
    struct cuda_hw_priv *p=hw->priv;
    ID3D11Device *device=ra_d3d11_get_device(hw->ra_ctx->ra);
    if(!device)return false;
    CUdevice cuda_device;
    unsigned count=0;
    int result=CHECK_H(p->cu->cuD3D11GetDevices(&count,&cuda_device,1,device,CU_D3D11_DEVICE_LIST_ALL));
    ID3D11Device_Release(device);
    if(result<0||count!=1)return false;
    if(CHECK_H(p->cu->cuCtxCreate(&p->display_ctx,CU_CTX_SCHED_BLOCKING_SYNC,cuda_device))<0)return false;
    p->decode_ctx=p->display_ctx;
    // Map/unmap provides the graphics/CUDA ownership synchronization.
    p->do_full_sync=false;
    p->ext_init=ext_init;p->ext_uninit=ext_uninit;
    p->ext_wait_all=ext_wait_all;p->ext_signal_all=ext_signal_all;
    p->ext_abort=ext_abort;
    MP_INFO(hw,"Winfuse CUDA/D3D11 GPU plane interop connected\n");
    return true;
}

struct cuda_interop_fn cuda_d3d11_fn={.check=d3d11_check,.init=d3d11_init};
