#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <vector>
#include <type_traits>
#define NOMINMAX
#include <windows.h>
#include <intrin.h>
#include <limits>

// Input is a tile from at most 32 aligned reference exposures, in frame-major order.
extern "C" __declspec(dllexport) int reference_median(const float* tiles,int frames,int pixels,float* out) {
    if(!tiles || !out || frames<1 || frames>32 || pixels<1) return -1;
    float v[32];
    for(int i=0;i<pixels;++i) {
        for(int j=0;j<frames;++j) v[j]=tiles[size_t(j)*pixels+i];
        float* mid=v+frames/2;
        std::nth_element(v,mid,v+frames);
        out[i]=frames%2?*mid:.5f*(*mid+*std::max_element(v,mid));
    }
    return 0;
}

// Match a first-order scipy.ndimage.shift with nearest-edge extension used
// only when preparing the offline median detection reference.
extern "C" __declspec(dllexport) int reference_translate(const float* src,int w,int h,
                                                         double dx,double dy,float* dst) {
    if(w<1 || h<1 || !std::isfinite(dx) || !std::isfinite(dy)) return -1;
    for(int y=0;y<h;++y) {
        double sy=std::clamp(y+dy,0.,double(h-1));
        int y0=int(sy),y1=std::min(y0+1,h-1);double fy=sy-y0;
        for(int x=0;x<w;++x) {
            double sx=std::clamp(x+dx,0.,double(w-1));
            int x0=int(sx),x1=std::min(x0+1,w-1);double fx=sx-x0;
            dst[size_t(y)*w+x]=float((1-fy)*((1-fx)*src[size_t(y0)*w+x0]+fx*src[size_t(y0)*w+x1])+
                                          fy*((1-fx)*src[size_t(y1)*w+x0]+fx*src[size_t(y1)*w+x1]));
        }
    }
    return 0;
}

// Read the primary image from the already-open Python file handle. Bound the
// big-endian input buffer even for a multi-megapixel frame. No second open or
// pathname lookup can switch us to a different file during acquisition.
template<class T> static T big_endian(const unsigned char* p) {
    T value;
    if constexpr (sizeof(T) == 1) return static_cast<T>(*p);
    else if constexpr (sizeof(T) == 2) {
        uint16_t b; std::memcpy(&b,p,2); b=_byteswap_ushort(b); std::memcpy(&value,&b,2);
    } else if constexpr (sizeof(T) == 4) {
        uint32_t b; std::memcpy(&b,p,4); b=_byteswap_ulong(b); std::memcpy(&value,&b,4);
    } else {
        uint64_t b; std::memcpy(&b,p,8); b=_byteswap_uint64(b); std::memcpy(&value,&b,8);
    }
    return value;
}

template<class T, size_t BufferBytes=64*1024> static int decode(HANDLE file, size_t count, float scale, float zero, float* image) {
    // Preserve the reference implementation's two separate float32 rounding steps.
    alignas(16) unsigned char buffer[BufferBytes];
    bool nonfinite = false;
    while (count) {
        const size_t batch = std::min(count,sizeof(buffer)/sizeof(T));
        const DWORD bytes = static_cast<DWORD>(batch*sizeof(T));
        DWORD done=0;
        while (done < bytes) {
            DWORD got=0;
            if (!ReadFile(file,buffer+done,bytes-done,&got,nullptr)) return -1;
            if (!got) return -2;
            done+=got;
        }
        for (size_t j=0;j<batch;++j) {
            float v=static_cast<float>(big_endian<T>(buffer+j*sizeof(T)));
            if (scale!=1.0f) v*=scale;
            if (zero!=0.0f) v+=zero;
            image[j]=v;
            if constexpr (std::is_floating_point_v<T>) nonfinite |= !std::isfinite(v);
        }
        image+=batch;
        count-=batch;
    }
    return nonfinite ? 1 : 0;
}

extern "C" __declspec(dllexport) int read_fits_pixels(HANDLE file, int64_t offset, int bitpix,
    size_t count, float scale, float zero, float* image) {
    LARGE_INTEGER pos; pos.QuadPart=offset;
    if (offset<0 || !SetFilePointerEx(file,pos,nullptr,FILE_BEGIN)) return -1;
    switch(bitpix) {
        case 8: return decode<uint8_t>(file,count,scale,zero,image);
        case 16: return decode<int16_t>(file,count,scale,zero,image);
        case 32: return decode<int32_t>(file,count,scale,zero,image);
        case 64: return decode<int64_t>(file,count,scale,zero,image);
        case -32: return decode<float>(file,count,scale,zero,image);
        case -64: return decode<double>(file,count,scale,zero,image);
        default: return -3;
    }
}

template<class T> static int crop(HANDLE file,int64_t offset,int width,int height,int x,int y,
    float scale,float zero,float* out) {
    LARGE_INTEGER size;
    if(!GetFileSizeEx(file,&size) || size.QuadPart<offset ||
       int64_t(width)*height>(size.QuadPart-offset)/int(sizeof(T)))return -2;
    std::fill_n(out,2500,std::numeric_limits<float>::quiet_NaN());
    int64_t left=std::max<int64_t>(0,x),right=std::min<int64_t>(width,int64_t(x)+50);
    if(left>=right)return 0;
    for(int row=0;row<50;row++) {
        int64_t yy=int64_t(y)+row;
        if(yy<0||yy>=height)continue;
        LARGE_INTEGER pos;pos.QuadPart=offset+(yy*width+left)*sizeof(T);
        if(!SetFilePointerEx(file,pos,nullptr,FILE_BEGIN))return -1;
        if(decode<T,400>(file,size_t(right-left),scale,zero,out+50*row+(left-x))<0)return -2;
    }
    return 0;
}
extern "C" __declspec(dllexport) int read_fits_roi(HANDLE file,int64_t offset,int bits,int w,int h,
    int x,int y,float scale,float zero,float* out) {
    if(!out||w<=0||h<=0||offset<0||!std::isfinite(scale)||!std::isfinite(zero))return -1;
    switch(bits) {
        case 8:return crop<uint8_t>(file,offset,w,h,x,y,scale,zero,out);
        case 16:return crop<int16_t>(file,offset,w,h,x,y,scale,zero,out);
        case 32:return crop<int32_t>(file,offset,w,h,x,y,scale,zero,out);
        case 64:return crop<int64_t>(file,offset,w,h,x,y,scale,zero,out);
        case -32:return crop<float>(file,offset,w,h,x,y,scale,zero,out);
        case -64:return crop<double>(file,offset,w,h,x,y,scale,zero,out);
        default:return -3;
    }
}

// Integrate the rectangle difference array and normalize the sum in one
// row-major traversal. The caller receives independent, writable snapshots.
template<class T> static int finish(const double* total,const T* corners,int w,int h,T* coverage,float* mean) {
    if (w<=0 || h<=0) return -1;
    bool holes=false;
    for(int y=0;y<h;++y) {
        const size_t row=size_t(y)*w, src=size_t(y)*(size_t(w)+1);
        T prefix=0;
        for(int x=0;x<w;++x) {
            const size_t i=row+x;
            prefix+=corners[src+x];
            T n=prefix+(y ? coverage[i-w] : 0);
            coverage[i]=n;
            mean[i]=n ? static_cast<float>(total[i]/n) : 0;
            holes |= n==0;
        }
    }
    if (!holes) return 0;
    try {
        const int stride=std::max(1,(std::max(w,h)+255)/256);
        std::vector<float> sample;
        for(int y=0;y<h;y+=stride)
            for(int x=0;x<w;x+=stride)
                if(coverage[size_t(y)*w+x]>0) sample.push_back(mean[size_t(y)*w+x]);
        float bg=0;
        if (!sample.empty()) {
            auto mid=sample.begin()+sample.size()/2;
            std::nth_element(sample.begin(),mid,sample.end());
            bg=sample.size()%2 ? *mid : .5f*(*mid+*std::max_element(sample.begin(),mid));
        } else {
            for(size_t i=0;i<size_t(w)*h;++i) if(coverage[i]) { bg=mean[i]; break; }
        }
        for(size_t i=0;i<size_t(w)*h;++i) if(!coverage[i]) mean[i]=bg;
        return 0;
    } catch(...) {return -2;}
}
extern "C" __declspec(dllexport) int finish_stack32(const double* a,const int32_t* c,int w,int h,int32_t* n,float* m) {
    return finish(a,c,w,h,n,m);
}
extern "C" __declspec(dllexport) int finish_stack64(const double* a,const int64_t* c,int w,int h,int64_t* n,float* m) {
    return finish(a,c,w,h,n,m);
}

