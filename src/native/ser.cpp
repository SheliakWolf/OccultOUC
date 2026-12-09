#define NOMINMAX
#include <windows.h>
#include <algorithm>
#include <cstdint>
#include <cstring>
#include <limits>

namespace {
struct Layout { int32_t width,height,depth,flag,frames,trailer; int64_t utc; };
int at(HANDLE file,int64_t pos,void* data,DWORD size) {
    LARGE_INTEGER seek;seek.QuadPart=pos;
    DWORD got=0;
    return SetFilePointerEx(file,seek,nullptr,FILE_BEGIN)&&ReadFile(file,data,size,&got,nullptr)&&got==size?0:-1;
}
int64_t stride(const Layout& h){return int64_t(h.width)*h.height*(h.depth/8);}
template<typename T>T field(const uint8_t* p){T v;std::memcpy(&v,p,sizeof(v));return v;}
void unpack(const uint8_t* bytes,int n,int depth,bool little,float* out){
    if(depth==8){for(int i=0;i<n;i++)out[i]=bytes[i];}
    else if(little){for(int i=0;i<n;i++)out[i]=bytes[2*i]+256*bytes[2*i+1];}
    else {for(int i=0;i<n;i++)out[i]=256*bytes[2*i]+bytes[2*i+1];}
}
}
extern "C" __declspec(dllexport) int ser_header(HANDLE file,Layout* h,uint8_t* names){
    uint8_t data[178];LARGE_INTEGER length;
    if(at(file,0,data,sizeof(data))||!GetFileSizeEx(file,&length)||std::memcmp(data,"LUCAM-RECORDER",14))return -1;
    if(field<int32_t>(data+18)!=0)return -2;
    *h={field<int32_t>(data+26),field<int32_t>(data+30),field<int32_t>(data+34),field<int32_t>(data+22),
        field<int32_t>(data+38),0,field<int64_t>(data+170)};
    if(h->width<=0||h->height<=0||int64_t(h->width)*h->height>INT32_MAX||h->frames<1||
        (h->depth!=8&&h->depth!=16)||(h->flag!=0&&h->flag!=1))return -3;
    if(stride(*h)>(length.QuadPart-178)/h->frames)return -4;
    int64_t extra=length.QuadPart-178-stride(*h)*h->frames;
    if(extra!=0&&extra!=int64_t(h->frames)*8)return -4;
    h->trailer=extra!=0;std::memcpy(names,data+42,120);return 0;
}
extern "C" __declspec(dllexport) int ser_ticks(HANDLE file,const Layout* h,int frame,int64_t* ticks){
    if(!h->trailer||frame<0||frame>=h->frames)return -1;
    return at(file,178+stride(*h)*h->frames+8LL*frame,ticks,8);
}
extern "C" __declspec(dllexport) int ser_tick_block(HANDLE file,const Layout* h,int first,int count,int64_t* ticks){
    if(!h->trailer||count<1||count>256||first<0||first>h->frames-count)return -1;
    return at(file,178+stride(*h)*h->frames+8LL*first,ticks,DWORD(count)*8);
}
extern "C" __declspec(dllexport) int read_ser_frame(HANDLE file,const Layout* h,int frame,int little,float* out,int count){
    if(frame<0||frame>=h->frames||count!=int64_t(h->width)*h->height)return -1;
    uint8_t buf[65536];int bytes=h->depth/8;
    LARGE_INTEGER start;start.QuadPart=178+stride(*h)*frame;
    if(!SetFilePointerEx(file,start,nullptr,FILE_BEGIN))return -1;
    while(count>0){
        int n=std::min(count,int(sizeof(buf))/bytes);DWORD got=0,size=DWORD(n*bytes);
        if(!ReadFile(file,buf,size,&got,nullptr)||got!=size)return -1;
        unpack(buf,n,h->depth,little!=0,out);out+=n;count-=n;
    }
    return 0;
}
extern "C" __declspec(dllexport) int read_ser_roi(HANDLE file,const Layout* h,int frame,int little,int x,int y,float* out){
    if(frame<0||frame>=h->frames)return -1;
    uint8_t buf[100];std::fill_n(out,2500,std::numeric_limits<float>::quiet_NaN());
    int64_t left=std::max<int64_t>(0,x),right=std::min<int64_t>(h->width,int64_t(x)+50);
    if(right<=left)return 0;
    int n=int(right-left),bytes=h->depth/8;
    for(int j=0;j<50;j++){
        int64_t row=int64_t(y)+j;if(row<0||row>=h->height)continue;
        if(at(file,178+stride(*h)*frame+(row*h->width+left)*bytes,buf,n*bytes))return -1;
        unpack(buf,n,h->depth,little!=0,out+j*50+(left-x));
    }
    return 0;
}
