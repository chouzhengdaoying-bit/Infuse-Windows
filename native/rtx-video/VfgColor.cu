// Convert decoder NV12/P010 signal values without tone mapping or CPU readback.
#include "DoviTransform.h"

// Apply the source frame's own RPU before interpolation. Never attach an
// unmodified RPU to synthetic pixels or interpolate in IPTPQc2 signal space.
__device__ float wf_pq_decode(float x) {
    x=powf(fmaxf(x,0.f),1.f/78.84375f);
    return powf(fmaxf(x-.8359375f,0.f)/fmaxf(18.8515625f-18.6875f*x,1e-8f),1.f/.1593017578125f);
}
__device__ float wf_pq_encode(float x) {
    x=powf(fmaxf(x,0.f),.1593017578125f);
    return powf((.8359375f+18.8515625f*x)/(1.f+18.6875f*x),78.84375f);
}
__device__ float wf_sample(const unsigned char* plane,int pitch,int w,int h,int ten,float x,float y,int channels,int channel) {
    x=fminf(w-1.f,fmaxf(0.f,x));y=fminf(h-1.f,fmaxf(0.f,y));
    int x0=(int)x,y0=(int)y,x1=min(x0+1,w-1),y1=min(y0+1,h-1);float ax=x-x0,ay=y-y0;
    float v[4];int xs[4]={x0,x1,x0,x1},ys[4]={y0,y0,y1,y1};
    for(int i=0;i<4;i++){int offset=xs[i]*channels+channel;v[i]=ten?((const unsigned short*)(plane+ys[i]*pitch))[offset]/(64.f*1023.f):plane[ys[i]*pitch+offset]/255.f;}
    return (v[0]*(1-ax)+v[1]*ax)*(1-ay)+(v[2]*(1-ax)+v[3]*ax)*ay;
}
extern "C" __global__ void vfg_dovi_pack(const unsigned char* y,const unsigned char* uv,int pitch,unsigned* rgb,int w,int h,const WfDoviTransform* data,const unsigned char* elY,const unsigned char* elUv,int elPitch) {
    int x=blockIdx.x*blockDim.x+threadIdx.x,row=blockIdx.y*blockDim.y+threadIdx.y;
    if(x>=w||row>=h)return;
    float sig[3]={((const unsigned short*)(y+row*pitch))[x]/65535.f*(65535.f/(64.f*1023.f)),
        ((const unsigned short*)(uv+(row/2)*pitch))[2*(x/2)]/(64.f*1023.f),
        ((const unsigned short*)(uv+(row/2)*pitch))[2*(x/2)+1]/(64.f*1023.f)};
    for(int i=0;i<3;i++)sig[i]=fminf(1.f,fmaxf(0.f,sig[i]));
    float reshaped[3];
    for(int c=0;c<3;c++) {
        const WfDoviComponent& comp=data->comp[c];float s=sig[c];
        if(comp.count) {
            int k=0;while(k<comp.count-2&&s>=comp.pivots[k+1])k++;
            if(comp.method[k]==0)s=(comp.poly[k][2]*s+comp.poly[k][1])*s+comp.poly[k][0];
            else {
                float basis[7]={sig[0],sig[1],sig[2],sig[0]*sig[1],sig[0]*sig[2],sig[1]*sig[2],sig[0]*sig[1]*sig[2]};
                s=comp.constant[k];
                for(int n=0;n<7;n++){float power=basis[n];for(int order=0;order<comp.order[k];order++){s+=comp.mmr[k][order][n]*power;power*=basis[n];}}
            }
            s=fminf(comp.pivots[comp.count-1],fmaxf(comp.pivots[0],s));
        }
        if(data->nlq_active) {
            float ex=(x+.5f)*data->el_width/w-.5f,ey=(row+.5f)*data->el_height/h-.5f;
            float sample=c==0?wf_sample(elY,elPitch,data->el_width,data->el_height,data->el_ten,ex,ey,1,0):
                wf_sample(elUv,elPitch,data->el_width/2,data->el_height/2,data->el_ten,ex*.5f,(ey-.5f)*.5f,2,c-1);
            float centered=sample-data->nlq_offset[c];
            s+=(centered>0?1.f:centered<0?-1.f:0.f)*(fabsf(centered)*data->nlq_slope[c]+data->nlq_threshold[c]);
        }
        reshaped[c]=s-data->offset[c];
    }
    float lms[3];
    for(int c=0;c<3;c++)lms[c]=wf_pq_decode(data->nonlinear[c*3]*reshaped[0]+data->nonlinear[c*3+1]*reshaped[1]+data->nonlinear[c*3+2]*reshaped[2]);
    unsigned channels[3];
    for(int c=0;c<3;c++) {
        float value=wf_pq_encode(data->linear[c*3]*lms[0]+data->linear[c*3+1]*lms[1]+data->linear[c*3+2]*lms[2]);
        channels[c]=(unsigned)(fminf(1.f,fmaxf(0.f,value))*1023.f+.5f);
    }
    rgb[row*w+x]=0xc0000000u|channels[0]|(channels[1]<<10)|(channels[2]<<20);
}
extern "C" __global__ void vfg_pack(const unsigned char* y,const unsigned char* uv,int pitch,unsigned* rgb,int w,int h,int ten,int full,float kr,float kb) {
    int x=blockIdx.x*blockDim.x+threadIdx.x, row=blockIdx.y*blockDim.y+threadIdx.y;
    if(x>=w||row>=h)return;
    float yy,uu,vv,max=ten?1023.f:255.f;
    if(ten){yy=((const unsigned short*)(y+row*pitch))[x]>>6;uu=((const unsigned short*)(uv+(row/2)*pitch))[2*(x/2)]>>6;vv=((const unsigned short*)(uv+(row/2)*pitch))[2*(x/2)+1]>>6;}
    else {yy=y[row*pitch+x];uu=uv[(row/2)*pitch+2*(x/2)];vv=uv[(row/2)*pitch+2*(x/2)+1];}
    yy=(yy-(full?0.f:ten?64.f:16.f))/(full?max:ten?876.f:219.f);
    uu=(uu-(ten?512.f:128.f))/(full?max:ten?896.f:224.f);vv=(vv-(ten?512.f:128.f))/(full?max:ten?896.f:224.f);
    float r=yy+2*(1-kr)*vv,b=yy+2*(1-kb)*uu,g=(yy-kr*r-kb*b)/(1-kr-kb);
    unsigned ri=(unsigned)(fminf(1,fmaxf(0,r))*max+.5f),gi=(unsigned)(fminf(1,fmaxf(0,g))*max+.5f),bi=(unsigned)(fminf(1,fmaxf(0,b))*max+.5f);
    rgb[row*w+x]=ten?0xc0000000u|ri|(gi<<10)|(bi<<20):0xff000000u|ri|(gi<<8)|(bi<<16);
}
extern "C" __global__ void vfg_unpack(const unsigned* rgb,unsigned char* y,unsigned char* uv,int pitch,int w,int h,int ten,int full,float kr,float kb) {
    int x=blockIdx.x*blockDim.x+threadIdx.x,row=blockIdx.y*blockDim.y+threadIdx.y;
    if(x>=w||row>=h)return;
    unsigned val=rgb[row*w+x];float max=ten?1023.f:255.f;
    float r=(val&(ten?1023:255))/max,g=((val>>(ten?10:8))&(ten?1023:255))/max,b=((val>>(ten?20:16))&(ten?1023:255))/max;
    float l=kr*r+(1-kr-kb)*g+kb*b;
    unsigned yy=(unsigned)(fminf(max,fmaxf(0,l*(full?max:ten?876.f:219.f)+(full?0.f:ten?64.f:16.f)))+.5f);
    if(ten)((unsigned short*)(y+row*pitch))[x]=(unsigned short)(yy<<6);else y[row*pitch+x]=(unsigned char)yy;
    if((x&1)||(row&1))return;
    float u=0,v=0;
    for(int j=0;j<2;j++)for(int i=0;i<2;i++){
        val=rgb[min(row+j,h-1)*w+min(x+i,w-1)];r=(val&(ten?1023:255))/max;g=((val>>(ten?10:8))&(ten?1023:255))/max;b=((val>>(ten?20:16))&(ten?1023:255))/max;
        l=kr*r+(1-kr-kb)*g+kb*b;u+=(b-l)/(2*(1-kb));v+=(r-l)/(2*(1-kr));
    }
    unsigned uu=(unsigned)(fminf(max,fmaxf(0,u*.25f*(full?max:ten?896.f:224.f)+(ten?512.f:128.f)))+.5f);
    unsigned vv=(unsigned)(fminf(max,fmaxf(0,v*.25f*(full?max:ten?896.f:224.f)+(ten?512.f:128.f)))+.5f);
    if(ten){((unsigned short*)(uv+(row/2)*pitch))[x]=(unsigned short)(uu<<6);((unsigned short*)(uv+(row/2)*pitch))[x+1]=(unsigned short)(vv<<6);}
    else {uv[(row/2)*pitch+x]=(unsigned char)uu;uv[(row/2)*pitch+x+1]=(unsigned char)vv;}
}
