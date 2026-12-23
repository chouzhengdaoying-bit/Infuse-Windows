/* Winfuse VFX frame interpolation, GPL-2.0-or-later, matching mpv. */
#include <windows.h>
#include <libavutil/hwcontext.h>
#include <ffnvcodec/dynlink_cuda.h>
#include <libavutil/hwcontext_cuda.h>
#include <libavutil/frame.h>
#include "filters/filter_internal.h"
#include "filters/user_filters.h"
#include "video/mp_image.h"
#include "common/tags.h"
#include "DoviTransform.h"
#include <math.h>
#include "osdep/timer.h"
struct opts { int multiplier,quality; bool truehdr,deadline,suspend_fast; };
struct bridge {
    HMODULE dll;
    void* (*create)(void*,int,int,int,int,int,int,int,char*,int);
    int (*pair)(void*,void*,void*,int,void*,void*,int,char*,int);
    int (*pair_v2)(void*,void*,void*,int,void*,void*,int,int,char*,int);
    int (*run)(void*,int,void*,void*,int,char*,int);
    int (*run_at)(void*,float,void*,void*,int,char*,int);
    int (*normalize_dovi)(void*,void*,void*,int,const struct WfDoviTransform*,void*,void*,int,void*,void*,int,char*,int);
    void (*destroy)(void*);
    int (*truehdr)(void*,void*,void*,int,int,int,void*,void*,int,char*,int);
};
struct priv {
    struct opts *opts;struct bridge api;void *session;
    struct mp_image *previous,*current;
    AVBufferRef *output_frames;
    struct mp_image_params parameters;
    void *device;
    int next,clock_status,budget_synth,delivery_multiplier;
    double inference_seconds,allocation_seconds;
    int64_t last_budget_probe_ns;
    uint64_t budget_retries;
    uint64_t late_skipped,budget_skipped;
    uint64_t generated,pairs,bypassed,dovi_frames,el_frames,hdr_frames;
    bool failed,dovi,packed_current,prehdr,speed_passthrough;
    char error[256];
};
static void reset(struct mp_filter *f) {
    struct priv *p=f->priv;mp_image_unrefp(&p->previous);mp_image_unrefp(&p->current);p->next=0;p->packed_current=false;p->speed_passthrough=false;p->delivery_multiplier=p->opts->multiplier;
    // A seek keeps the loaded model and pool, but starts a new scheduling
    // interval. An old allocation/stall estimate must not suppress every
    // subsequent phase before the filter can measure the recovered GPU.
    p->inference_seconds=0;p->allocation_seconds=0;p->budget_synth=0;p->last_budget_probe_ns=mp_time_ns();
}
static void destroy(struct mp_filter *f) {
    struct priv *p=f->priv;reset(f);
    if(p->session)p->api.destroy(p->session);
    av_buffer_unref(&p->output_frames);
    // Keep the bridge/runtime module alive while VO-held CUDA frames drain.
}
static bool initialize(struct mp_filter *f,struct mp_image *image) {
    struct priv *p=f->priv;
    if(p->session){p->api.destroy(p->session);p->session=NULL;}
    av_buffer_unref(&p->output_frames);p->failed=false;p->packed_current=false;p->speed_passthrough=false;p->error[0]=0;p->parameters=image->params;
    p->inference_seconds=0;p->budget_synth=0;p->last_budget_probe_ns=mp_time_ns();
    p->dovi=image->params.repr.sys==PL_COLOR_SYSTEM_DOLBYVISION;
    p->prehdr=p->opts->truehdr&&image->params.hw_subfmt==IMGFMT_NV12&&!p->dovi&&!pl_color_space_is_hdr(&image->params.color);
    if(p->prehdr&&!p->api.truehdr){snprintf(p->error,sizeof(p->error),"TrueHDR bridge unavailable");return false;}
    if(image->imgfmt!=IMGFMT_CUDA||!image->hwctx||
       (image->params.hw_subfmt!=IMGFMT_NV12&&image->params.hw_subfmt!=IMGFMT_P010)||
       (p->dovi&&(!image->params.repr.dovi||image->params.hw_subfmt!=IMGFMT_P010))||
       (image->dovi&&!p->dovi)) {
        snprintf(p->error,sizeof(p->error),"VFG needs CUDA NV12/P010 and reconstructable Dolby Vision metadata");return false;
    }
    AVHWFramesContext *input=(void*)image->hwctx->data;
    AVCUDADeviceContext *cuda=input->device_ctx->hwctx;
    int matrix=p->prehdr||p->dovi||image->params.repr.sys==PL_COLOR_SYSTEM_BT_2020_NC?2:
        image->params.repr.sys==PL_COLOR_SYSTEM_BT_601?0:1;
    p->session=p->api.create(cuda->cuda_ctx,image->w,image->h,p->prehdr||image->params.hw_subfmt==IMGFMT_P010,
        !p->prehdr&&!p->dovi&&image->params.repr.levels==PL_COLOR_LEVELS_FULL,matrix,p->opts->multiplier,p->opts->quality,p->error,sizeof(p->error));
    if(!p->session)return false;
    p->output_frames=av_hwframe_ctx_alloc(input->device_ref);
    if(!p->output_frames)return false;
    AVHWFramesContext *out=(void*)p->output_frames->data;
    out->format=AV_PIX_FMT_CUDA;out->sw_format=p->prehdr?AV_PIX_FMT_P010:input->sw_format;out->width=input->width;out->height=input->height;
    out->initial_pool_size=0;
    if(av_hwframe_ctx_init(p->output_frames)<0){snprintf(p->error,sizeof(p->error),"VFG output pool initialization failed");return false;}
    p->parameters=image->params;p->device=input->device_ref->data;
    MP_INFO(f,"VFG ready: %dx%d, %s, %dx, mode=%d, GPU-only\n",image->w,image->h,image->params.hw_subfmt==IMGFMT_P010?"10-bit HDR-compatible":"8-bit",p->opts->multiplier,p->opts->quality);
    return true;
}
static struct mp_image *normalize_hdr(struct mp_filter *f,struct mp_image *image) {
    struct priv *p=f->priv;AVFrame *frame=av_frame_alloc();int status=frame?av_hwframe_get_buffer(p->output_frames,frame,0):-1;
    if(status>=0){frame->width=image->w;frame->height=image->h;
        int matrix=image->params.repr.sys==PL_COLOR_SYSTEM_BT_601?0:image->params.repr.sys==PL_COLOR_SYSTEM_BT_2020_NC?2:1;
        status=p->api.truehdr(p->session,image->planes[0],image->planes[1],image->stride[0],image->params.repr.levels==PL_COLOR_LEVELS_FULL,matrix,
            frame->data[0],frame->data[1],frame->linesize[0],p->error,sizeof(p->error));}
    struct mp_image *out=status>=0?mp_image_from_av_frame(frame):NULL;av_frame_free(&frame);if(!out)return NULL;
    mp_image_copy_attributes(out,image);out->params.hw_subfmt=IMGFMT_P010;
    out->params.repr.sys=PL_COLOR_SYSTEM_BT_2020_NC;out->params.repr.levels=PL_COLOR_LEVELS_LIMITED;
    out->params.repr.bits=(struct pl_bit_encoding){.sample_depth=16,.color_depth=10,.bit_shift=6};out->params.color=pl_color_space_hdr10;out->params.color.hdr.max_luma=1000;
    out->params.sys_orig=out->params.repr.sys;out->params.primaries_orig=out->params.color.primaries;out->params.transfer_orig=out->params.color.transfer;
    out->params.no_dovi=true;out->params.no_enhancement_layer=true;p->hdr_frames++;return out;
}
static bool transform_metadata(const struct pl_dovi_metadata *source,struct WfDoviTransform *out) {
    if(!source)return false;
    memset(out,0,sizeof(*out));
    const float lms_to_rgb[3][3]={{3.06441879f,-2.16597676f,.10155818f},{-.65612108f,1.78554118f,-.12943749f},{.01736321f,-.04725154f,1.03004253f}};
    memcpy(out->offset,source->nonlinear_offset,sizeof(out->offset));
    memcpy(out->nonlinear,source->nonlinear.m,sizeof(out->nonlinear));
    for(int c=0;c<3;c++)if(!isfinite(out->offset[c]))return false;
    for(int i=0;i<9;i++)if(!isfinite(out->nonlinear[i]))return false;
    for(int row=0;row<3;row++)for(int col=0;col<3;col++)for(int k=0;k<3;k++)out->linear[row*3+col]+=lms_to_rgb[row][k]*source->linear.m[k][col];
    for(int i=0;i<9;i++)if(!isfinite(out->linear[i]))return false;
#if PL_API_VER >= 366
    out->nlq_active=source->nlq_active;
    for(int c=0;c<3;c++) {
        out->nlq_offset[c]=source->nlq[c].offset;out->nlq_slope[c]=source->nlq[c].deadzone_slope;out->nlq_threshold[c]=source->nlq[c].deadzone_threshold;
        if(out->nlq_active&&(!isfinite(out->nlq_offset[c])||!isfinite(out->nlq_slope[c])||!isfinite(out->nlq_threshold[c])))return false;
    }
#endif
    for(int c=0;c<3;c++) {
        const struct pl_reshape_data *s=&source->comp[c];struct WfDoviComponent *d=&out->comp[c];
        d->count=s->num_pivots;if(d->count!=0&&(d->count<2||d->count>9))return false;
        memcpy(d->pivots,s->pivots,sizeof(d->pivots));memcpy(d->poly,s->poly_coeffs,sizeof(d->poly));
        memcpy(d->constant,s->mmr_constant,sizeof(d->constant));memcpy(d->mmr,s->mmr_coeffs,sizeof(d->mmr));
        for(int k=0;k<d->count-1;k++) {
            d->method[k]=s->method[k];d->order[k]=s->mmr_order[k];
            if(d->method[k]>1||(d->method[k]==1&&(d->order[k]<1||d->order[k]>3))||d->pivots[k]>d->pivots[k+1])return false;
            if(!isfinite(d->pivots[k])||!isfinite(d->pivots[k+1])||d->pivots[k]<0||d->pivots[k+1]>1)return false;
            if(d->method[k]==0){for(int j=0;j<3;j++)if(!isfinite(d->poly[k][j]))return false;}
            else {if(!isfinite(d->constant[k]))return false;for(int o=0;o<d->order[k];o++)for(int j=0;j<7;j++)if(!isfinite(d->mmr[k][o][j]))return false;}
        }
    }
    return true;
}
static struct mp_image *normalize_dovi(struct mp_filter *f,struct mp_image *image) {
    struct priv *p=f->priv;struct WfDoviTransform data;
    if(!transform_metadata(image->params.repr.dovi,&data)) {
        snprintf(p->error,sizeof(p->error),"Invalid Dolby Vision reshaping metadata");return NULL;
    }
    struct mp_image *el=image->enhancement_layer;
    if(data.nlq_active) {
        if(!el||el->imgfmt!=IMGFMT_CUDA||!el->hwctx||(el->params.hw_subfmt!=IMGFMT_NV12&&el->params.hw_subfmt!=IMGFMT_P010)) {
            snprintf(p->error,sizeof(p->error),"Dolby Vision FEL enhancement frame unavailable on GPU");return NULL;
        }
        AVHWFramesContext *frames=(void*)el->hwctx->data;AVHWDeviceContext *device=frames->device_ctx;AVCUDADeviceContext *cuda=device->hwctx;
        AVHWFramesContext *base=(void*)image->hwctx->data;AVCUDADeviceContext *base_cuda=base->device_ctx->hwctx;
        if(cuda->cuda_ctx!=base_cuda->cuda_ctx){snprintf(p->error,sizeof(p->error),"Dolby Vision enhancement CUDA context mismatch");return NULL;}
        data.el_width=el->w;data.el_height=el->h;data.el_ten=el->params.hw_subfmt==IMGFMT_P010;
    }
    AVFrame *frame=av_frame_alloc();int status=frame?av_hwframe_get_buffer(p->output_frames,frame,0):-1;
    if(status>=0){frame->width=image->w;frame->height=image->h;status=p->api.normalize_dovi(p->session,image->planes[0],image->planes[1],image->stride[0],&data,data.nlq_active?el->planes[0]:NULL,data.nlq_active?el->planes[1]:NULL,data.nlq_active?el->stride[0]:0,frame->data[0],frame->data[1],frame->linesize[0],p->error,sizeof(p->error));}
    struct mp_image *out=status>=0?mp_image_from_av_frame(frame):NULL;av_frame_free(&frame);
    if(!out)return NULL;
    mp_image_copy_attributes(out,image);
    out->pts=image->pts;out->dts=image->dts;out->pkt_duration=image->pkt_duration;
    // The RPU has already been applied to these pixels. Retain per-frame HDR
    // statistics for output mapping, but remove encoded-RPU side data to avoid
    // a second reshape in gpu-next or after an AVFrame round trip.
    av_buffer_unref(&out->dovi);out->params.repr.dovi=NULL;
    out->params.repr.sys=PL_COLOR_SYSTEM_BT_2020_NC;out->params.repr.levels=PL_COLOR_LEVELS_LIMITED;
    out->params.color.primaries=PL_COLOR_PRIM_BT_2020;out->params.color.transfer=PL_COLOR_TRC_PQ;
    out->params.sys_orig=out->params.repr.sys;out->params.primaries_orig=out->params.color.primaries;out->params.transfer_orig=out->params.color.transfer;
    out->params.no_dovi=true;out->params.no_enhancement_layer=true;
    mp_image_unrefp(&out->enhancement_layer);
    for(int i=out->num_ff_side_data-1;i>=0;i--)if(out->ff_side_data[i].type==AV_FRAME_DATA_DOVI_METADATA||out->ff_side_data[i].type==AV_FRAME_DATA_DOVI_RPU_BUFFER) {
        av_buffer_unref(&out->ff_side_data[i].buf);memmove(&out->ff_side_data[i],&out->ff_side_data[i+1],(out->num_ff_side_data-i-1)*sizeof(out->ff_side_data[0]));out->num_ff_side_data--;
    }
    p->dovi_frames++;if(data.nlq_active)p->el_frames++;return out;
}
static void bypass(struct mp_filter *f) {
    struct priv *p=f->priv;
    if(!p->failed)MP_WARN(f,"VFG unavailable: %s; keeping original frames\n",p->error);
    p->failed=true;
}
// Additional lookahead is safe for normalized and detached outputs.
// Never keep extra references to the finite pool of direct decoder surfaces.
static bool vfg_lookahead(struct priv *p,int multiplier,struct mp_image *image) {
    return (p->prehdr || p->dovi || image->cuda_standalone) && multiplier==3 && p->opts->quality==2 &&
        image->w<=3840 && image->h<=2160;
}
static void emit_original(struct mp_filter *f,struct mp_image *image,bool interpolated) {
    struct priv *p=f->priv;
    // Original and generated frames must describe the same delivered cadence.
    // The requested target may be higher than the measured inference budget.
    int multiplier=p->delivery_multiplier>0?p->delivery_multiplier:p->opts->multiplier;
    image->vfg_lookahead=interpolated && vfg_lookahead(p,multiplier,image);
    if(interpolated) {
        image->nominal_fps*=multiplier;
        if(image->pkt_duration>0)
            image->pkt_duration/=multiplier;
        else if(image->vfg_lookahead && image->nominal_fps>=60)
            image->pkt_duration=1.0/image->nominal_fps;
    }
    mp_pin_in_write(f->ppins[1],(struct mp_frame){MP_FRAME_VIDEO,image});
}
static void process(struct mp_filter *f) {
    struct priv *p=f->priv;if(!mp_pin_in_needs_data(f->ppins[1]))return;
    if(p->current) {
        if(!p->failed&&p->next<p->opts->multiplier) {
            double phase=(double)p->next/p->opts->multiplier;
            int delivery_multiplier=p->opts->multiplier;
            if(p->opts->deadline) {
                struct mp_stream_info *info=mp_filter_find_stream_info(f);
                double clock=info&&info->get_playback_pts?info->get_playback_pts(info):MP_NOPTS_VALUE;
                p->clock_status=info&&info->get_playback_pts?info->playback_clock_status:256;
                double rate=info&&info->playback_clock_speed>0?info->playback_clock_speed:1;
                // Warm paused/starting playback with its sustainable cadence.
                // Explicit frame stepping, untimed output and disabled frame
                // dropping still preserve every requested intermediate frame.
                double duration=(p->current->pts-p->previous->pts)/delivery_multiplier;
                double pts=p->previous->pts+(p->current->pts-p->previous->pts)*phase;
                double estimate=p->inference_seconds*.9;
                if(vfg_lookahead(p,delivery_multiplier,p->current) &&
                   p->current->nominal_fps*delivery_multiplier>=60 &&
                   rate>=.99 && rate<=1.01 && p->inference_seconds>0) {
                    // Synthesis time excludes presentation and preparation of
                    // the next original. Allow one output interval plus bounded
                    // jitter as the queue runs empty. Keep every original,
                    // phase index, timestamp and VO deadline unchanged.
                    estimate=p->inference_seconds+fmin(duration*1.2, .020);
                }
                if(clock!=MP_NOPTS_VALUE&&isfinite(clock)&&clock+estimate*rate>pts+duration) {
                    p->next++;p->late_skipped++;mp_filter_internal_mark_progress(f);return;
                }
            }
            int64_t allocation_started=mp_time_ns();
            AVFrame *frame=av_frame_alloc();int status=frame?av_hwframe_get_buffer(p->output_frames,frame,0):-1;
            if(status>=0){frame->width=p->current->w;frame->height=p->current->h;}
            p->allocation_seconds=(mp_time_ns()-allocation_started)*1e-9;
            // The pool can lazily allocate a CUDA surface once at startup or
            // after a seek. Charging that one-off driver allocation to every
            // future synthesis can produce a zero budget forever: no run is
            // then allowed to replace the poisoned inference estimate.
            int64_t started=mp_time_ns();
            if(status>=0)status=p->api.run(p->session,p->next,frame->data[0],frame->data[1],frame->linesize[0],p->error,sizeof(p->error));
            if(status>=0){int64_t finished=mp_time_ns();double measured=(finished-started)*1e-9;p->inference_seconds=p->inference_seconds>0?p->inference_seconds*.8+measured*.2:measured;p->last_budget_probe_ns=finished;}
            struct mp_image *output=status>=0?mp_image_from_av_frame(frame):NULL;av_frame_free(&frame);
            if(output) {
                mp_image_copy_attributes(output,p->current);output->pts=p->previous->pts+(p->current->pts-p->previous->pts)*phase;
                if(p->dovi) {
                    struct pl_hdr_metadata *hdr=&output->params.color.hdr;
                    const struct pl_hdr_metadata *before=&p->previous->params.color.hdr;
                    float t=(float)phase;
                    hdr->max_luma=fmaxf(hdr->max_luma,before->max_luma);hdr->max_pq_y=fmaxf(hdr->max_pq_y,before->max_pq_y);
                    hdr->avg_pq_y=before->avg_pq_y+(hdr->avg_pq_y-before->avg_pq_y)*t;
                    hdr->scene_avg=before->scene_avg+(hdr->scene_avg-before->scene_avg)*t;
                    for(int c=0;c<3;c++)hdr->scene_max[c]=fmaxf(hdr->scene_max[c],before->scene_max[c]);
                }
                output->nominal_fps*=delivery_multiplier;output->pkt_duration=(p->current->pts-p->previous->pts)/delivery_multiplier;
                output->vfg_lookahead=vfg_lookahead(p,delivery_multiplier,p->current);
                p->next++;p->generated++;mp_pin_in_write(f->ppins[1],(struct mp_frame){MP_FRAME_VIDEO,output});return;
            }
            if(!p->error[0])snprintf(p->error,sizeof(p->error),"VFG generated frame allocation failed");
            bypass(f);
        }
        mp_image_unrefp(&p->previous);p->previous=mp_image_new_ref(p->current);
        struct mp_image *out=p->current;p->current=NULL;emit_original(f,out,!p->failed);return;
    }
    struct mp_frame frame=mp_pin_out_read(f->ppins[0]);if(frame.type==MP_FRAME_NONE)return;
    if(frame.type!=MP_FRAME_VIDEO){reset(f);mp_pin_in_write(f->ppins[1],frame);return;}
    struct mp_image *image=frame.data;
    bool changed=!p->previous||!mp_image_params_static_equal(&p->parameters,&image->params);
    if(changed) {
        p->packed_current=false;
        bool needs_init=!p->previous||!mp_image_params_static_equal(&p->parameters,&image->params);
        // Seeking reset reuses matching model dimensions through the existing pool.
        if(!p->previous&&p->output_frames&&image->hwctx){AVHWFramesContext *input=(void*)image->hwctx->data;needs_init=!mp_image_params_static_equal(&p->parameters,&image->params)||p->device!=input->device_ref->data;}
        mp_image_unrefp(&p->previous);
        if(needs_init&&!initialize(f,image))bypass(f);
        if(p->prehdr&&!p->failed){struct mp_image *normalized=normalize_hdr(f,image);if(normalized){talloc_free(image);image=normalized;}else bypass(f);}
        if(p->dovi&&!p->failed){struct mp_image *normalized=normalize_dovi(f,image);if(normalized){talloc_free(image);image=normalized;}else bypass(f);}
        p->previous=mp_image_new_ref(image);emit_original(f,image,!p->failed&&p->session);return;
    }
    if(p->prehdr&&!p->failed){struct mp_image *normalized=normalize_hdr(f,image);if(normalized){talloc_free(image);image=normalized;}else bypass(f);}
    if(p->dovi&&!p->failed){struct mp_image *normalized=normalize_dovi(f,image);if(normalized){talloc_free(image);image=normalized;}else bypass(f);}
    // A speed gesture must not unload the CUDA model, its surface pool or
    // the HDR conversion. Finish the current pair, then send just its original
    // successors at fast rates. Keep the latest normalized source as history.
    struct mp_stream_info *info=mp_filter_find_stream_info(f);
    if(info&&info->get_playback_pts)info->get_playback_pts(info);
    double rate=info&&info->playback_clock_speed>0?info->playback_clock_speed:1;
    p->speed_passthrough=p->opts->suspend_fast && rate>1.01;
    if(p->opts->multiplier==1 || p->speed_passthrough){
        p->packed_current=false;p->delivery_multiplier=1;
        mp_image_unrefp(&p->previous);p->previous=mp_image_new_ref(image);emit_original(f,image,false);return;
    }
    double delta=image->pts-p->previous->pts;
    double nominal=image->nominal_fps>0?1/image->nominal_fps:0;
    if(p->failed||!isfinite(delta)||delta<=0||delta>.5||(nominal>0&&delta<nominal*.1)||image->pts==MP_NOPTS_VALUE||p->previous->pts==MP_NOPTS_VALUE) {
        p->packed_current=false;
        p->bypassed++;mp_image_unrefp(&p->previous);p->previous=mp_image_new_ref(image);emit_original(f,image,false);return;
    }
    p->current=image;p->next=1;p->pairs++;p->delivery_multiplier=p->opts->multiplier;
    double cost=p->inference_seconds>0?p->inference_seconds:(p->opts->quality==2?.015:.003);
    int desired=(int)floor(delta/rate*.95/cost);
    // A transient GPU/driver stall can poison the inference EMA as well as an
    // allocation. A zero budget then runs no inference, so it cannot learn that
    // contention has ended. Relearn at most once per second using the same
    // startup estimate and unchanged per-frame deadline; retain High and all
    // requested enhancement stages. Persistent overload still trips the normal
    // watchdog rather than disabling synchronization or emitting stale frames.
    int64_t now=mp_time_ns();
    if(p->opts->deadline&&desired==0&&
       now-p->last_budget_probe_ns>=1000000000LL) {
        p->inference_seconds=cost=p->opts->quality==2?.015:.003;
        p->last_budget_probe_ns=now;p->budget_retries++;
        desired=(int)floor(delta/rate*.95/cost);
    }
    // GPU contention can move a measured cost across an integer boundary on
    // every pair. At normal speed, keep cadence within a narrow Schmitt band;
    // the per-frame deadline still prevents publishing a stale synthesis.
    // Slow motion has many more output renders per pair: keep its conservative
    // budget rather than retaining an extra synthesis near full GPU load.
    if(rate>=.99&&rate<=1.01&&p->budget_synth>0&&desired<p->budget_synth&&
       p->budget_synth*cost<=delta/rate*1.05)
        desired=p->budget_synth;
    p->budget_synth=desired;
    if(p->budget_synth<0)p->budget_synth=0;
    if(p->budget_synth>p->opts->multiplier-1)p->budget_synth=p->opts->multiplier-1;
    int status=p->api.pair_v2?
        p->api.pair_v2(p->session,p->previous->planes[0],p->previous->planes[1],p->previous->stride[0],image->planes[0],image->planes[1],image->stride[0],!p->dovi&&p->packed_current,p->error,sizeof(p->error)):
        p->api.pair(p->session,p->previous->planes[0],p->previous->planes[1],p->previous->stride[0],image->planes[0],image->planes[1],image->stride[0],p->error,sizeof(p->error));
    p->packed_current=status>=0;
    if(status<0)bypass(f);
    mp_filter_internal_mark_progress(f);
}
static bool command(struct mp_filter *f,struct mp_filter_command *cmd) {
    struct priv *p=f->priv;
    if(cmd->type!=MP_FILTER_COMMAND_GET_META)return false;
    struct mp_tags *tags=talloc_zero(NULL,struct mp_tags);
    char text[64];snprintf(text,sizeof(text),"%llu",(unsigned long long)p->generated);mp_tags_set_str(tags,"generated",text);
    snprintf(text,sizeof(text),"%llu",(unsigned long long)p->pairs);mp_tags_set_str(tags,"pairs",text);
    snprintf(text,sizeof(text),"%d",p->opts->multiplier);mp_tags_set_str(tags,"multiplier",text);
    snprintf(text,sizeof(text),"%llu",(unsigned long long)p->dovi_frames);mp_tags_set_str(tags,"dovi-reconstructed",text);
    snprintf(text,sizeof(text),"%llu",(unsigned long long)p->el_frames);mp_tags_set_str(tags,"dovi-el-reconstructed",text);
    snprintf(text,sizeof(text),"%llu",(unsigned long long)p->hdr_frames);mp_tags_set_str(tags,"truehdr-preprocessed",text);
    snprintf(text,sizeof(text),"%llu",(unsigned long long)p->late_skipped);mp_tags_set_str(tags,"late-skipped",text);
    snprintf(text,sizeof(text),"%.6f",p->inference_seconds);mp_tags_set_str(tags,"inference-seconds",text);
    snprintf(text,sizeof(text),"%.6f",p->allocation_seconds);mp_tags_set_str(tags,"allocation-seconds",text);
    snprintf(text,sizeof(text),"%d",p->budget_synth);mp_tags_set_str(tags,"budget-synth",text);
    mp_tags_set_str(tags,"speed-passthrough",p->speed_passthrough?"yes":"no");
    snprintf(text,sizeof(text),"%d",p->delivery_multiplier);mp_tags_set_str(tags,"delivery-multiplier",text);
    mp_tags_set_str(tags,"quality",p->opts->quality==2?"high":p->opts->quality==1?"medium":"low");
    snprintf(text,sizeof(text),"%d",p->clock_status);mp_tags_set_str(tags,"clock-status",text);
    snprintf(text,sizeof(text),"%llu",(unsigned long long)p->budget_skipped);mp_tags_set_str(tags,"budget-skipped",text);
    snprintf(text,sizeof(text),"%llu",(unsigned long long)p->budget_retries);mp_tags_set_str(tags,"budget-retries",text);
    mp_tags_set_str(tags,"color-path",p->prehdr?"TrueHDR source -> BT.2020 PQ -> VFG":p->dovi?"Dolby Vision RPU -> BT.2020 PQ -> VFG":"native");
    mp_tags_set_str(tags,"active",p->session&&!p->failed?"yes":"no");mp_tags_set_str(tags,"error",p->error);
    *(struct mp_tags**)cmd->res=tags;return true;
}
static const struct mp_filter_info info={.name="vfg",.priv_size=sizeof(struct priv),.process=process,.reset=reset,.destroy=destroy,.command=command};
static struct mp_filter* create(struct mp_filter *parent,void *options) {
    struct mp_filter *f=mp_filter_create(parent,&info);if(!f){talloc_free(options);return NULL;}
    struct priv *p=f->priv;p->opts=talloc_steal(p,options);
    HMODULE self=NULL;wchar_t path[32768]={0};
    if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,(LPCWSTR)&create,&self)||!GetModuleFileNameW(self,path,32768))goto fail;
    wchar_t *last=wcsrchr(path,L'\\');if(!last||last-path>32700)goto fail;wcscpy(last+1,L"winfuse-vfg.dll");
    p->api.dll=GetModuleHandleW(path);if(!p->api.dll)p->api.dll=LoadLibraryExW(path,NULL,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);if(!p->api.dll)goto fail;
    p->api.create=(void*)GetProcAddress(p->api.dll,"winfuse_vfg_create");p->api.pair=(void*)GetProcAddress(p->api.dll,"winfuse_vfg_pair");
    p->api.pair_v2=(void*)GetProcAddress(p->api.dll,"winfuse_vfg_pair_v2");
    p->api.run=(void*)GetProcAddress(p->api.dll,"winfuse_vfg_run");p->api.destroy=(void*)GetProcAddress(p->api.dll,"winfuse_vfg_destroy");
    p->api.run_at=(void*)GetProcAddress(p->api.dll,"winfuse_vfg_run_at_v1");
    p->api.normalize_dovi=(void*)GetProcAddress(p->api.dll,"winfuse_vfg_normalize_dovi_v2");
    p->api.truehdr=(void*)GetProcAddress(p->api.dll,"winfuse_vfg_truehdr_v1");
    if(!p->api.create||!p->api.pair||!p->api.run||!p->api.destroy||!p->api.normalize_dovi)goto fail;
    mp_filter_add_pin(f,MP_PIN_IN,"in");mp_filter_add_pin(f,MP_PIN_OUT,"out");return f;
fail:MP_ERR(f,"VFG runtime unavailable\n");talloc_free(f);return NULL;
}
#define OPT_BASE_STRUCT struct opts
static const m_option_t fields[]={ {"multiplier",OPT_INT(multiplier),M_RANGE(1,3)}, {"quality",OPT_CHOICE(quality,{"low",0},{"medium",1},{"high",2})}, {"truehdr",OPT_BOOL(truehdr)}, {"deadline",OPT_BOOL(deadline)}, {"suspend-fast",OPT_BOOL(suspend_fast)}, {0} };
const struct mp_user_filter_entry vf_vfg={.desc={.name="vfg",.description="NVIDIA VFX Video Frame Generation",.priv_size=sizeof(struct opts),.priv_defaults=&(const struct opts){.multiplier=2,.quality=0,.deadline=true},.options=fields},.create=create};
