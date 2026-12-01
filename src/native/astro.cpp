#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <limits>
#include <memory>
#include <mutex>
#include <vector>
extern "C" {
#include "vendor/sep/sep.h"
#include "vendor/erfa/erfa.h"
}

struct Source { double x, y, flux; };
namespace {
template<typename T>
int extract(const T* pixels, int type, int w, int h, Source** result, int* count, bool faint=false) {
    sep_image image{};
    image.data=pixels; image.dtype=type; image.w=w; image.h=h;
    sep_bkg* b=nullptr;
    int status=sep_background(&image,64,64,3,3,0,&b);
    std::unique_ptr<sep_bkg,decltype(&sep_bkg_free)> background(b,sep_bkg_free);
    if(status) return status;
    std::vector<T> sub(size_t(w)*h);
    status=sep_bkg_array(b,sub.data(),type);
    if(status) return status;
    for(size_t i=0;i<sub.size();++i) sub[i]=pixels[i]-sub[i];
    image.data=sub.data(); image.noiseval=b->globalrms; image.noise_type=SEP_NOISE_STDDEV;
    background.reset();
    const float kernel[]={1,2,1,2,4,2,1,2,1};
    const float broad[]={1,4,6,4,1,4,16,24,16,4,6,24,36,24,6,4,16,24,16,4,1,4,6,4,1};
    sep_catalog* c=nullptr;
#ifdef _MSC_VER
    // SEP's Windows rand_r compatibility macro ignores its per-call seed.
    // Reset the thread-local MSVC RNG used by the DLL before deblending.
    std::srand(1);
#endif
    const int side=faint?5:3;
    status=sep_extract(&image,faint?1.6f:3.f,SEP_THRESH_REL,5,faint?broad:kernel,side,side,SEP_FILTER_MATCHED,32,.005,1,1,&c);
    std::unique_ptr<sep_catalog,decltype(&sep_catalog_free)> catalog(c,sep_catalog_free);
    if(status) return status;
    auto rows=std::make_unique<Source[]>(c->nobj);
    int n=0;
    for(int i=0;i<c->nobj;++i) {
        if(c->a[i]>.7 && c->b[i]>.65 && c->a[i]<12 && c->a[i]<3*c->b[i] && c->flag[i]<4 &&
           c->x[i]>10 && c->y[i]>10 && c->x[i]<w-11 && c->y[i]<h-11)
            rows[n++]={c->x[i],c->y[i],c->flux[i]};
    }
    std::stable_sort(rows.get(),rows.get()+n,[](const Source& a,const Source& b){return a.flux>b.flux;});
    *result=rows.release(); *count=n;
    return 0;
}
constexpr double deg=3.14159265358979323846/180.;
}

extern "C" __declspec(dllexport) int detect_sources(const void* pixels,int bits,int w,int h,Source** rows,int* count) {
    if(!pixels || !rows || !count || w<1 || h<1) return -1;
    *rows=nullptr; *count=0;
    try {
        if(bits==32) return extract(static_cast<const float*>(pixels),SEP_TFLOAT,w,h,rows,count);
        if(bits==64) return extract(static_cast<const double*>(pixels),SEP_TDOUBLE,w,h,rows,count);
        return -1;
    } catch(...) {return -2;}
}
extern "C" __declspec(dllexport) void free_sources(Source* rows) {delete[] rows;}

extern "C" __declspec(dllexport) int detect_faint_sources(const float* pixels,int w,int h,Source** rows,int* count) {
    if(!pixels || !rows || !count || w<1 || h<1) return -1;
    *rows=nullptr; *count=0;
    try {return extract(pixels,SEP_TFLOAT,w,h,rows,count,true);}
    catch(...) {return -2;}
}

extern "C" __declspec(dllexport) void pointing_j2000(double equinox,double* ra,double* dec) {
    double a,b,m[3][3],v[3],result[3];
    eraEpj2jd(equinox,&a,&b);
    eraPmat06(a,b,m);
    const double lon=*ra*deg, lat=*dec*deg;
    v[0]=std::cos(lat)*std::cos(lon); v[1]=std::cos(lat)*std::sin(lon); v[2]=std::sin(lat);
    for(int j=0;j<3;++j) result[j]=m[0][j]*v[0]+m[1][j]*v[1]+m[2][j]*v[2];
    *ra=std::fmod(std::atan2(result[1],result[0])/deg+360.,360.);
    *dec=std::atan2(result[2],std::hypot(result[0],result[1]))/deg;
}

extern "C" __declspec(dllexport) int observer_position(double unixTime,double lat,double lon,double alt,
                                                       double* tt,double* pos) {
    // ERFA initializes its leap-second table on first use; concurrent preview and science threads can enter here.
    static std::once_flag init;
    std::call_once(init,[]{double delta; eraDat(2000,1,1,0,&delta);});
    const double jd=unixTime/86400.+2440587.5;
    double a,b,t1,t2,helio[2][3],bary[2][3];
    if(eraUtctai(2400000.5,jd-2400000.5,&a,&b)<0) return -1;
    eraTaitt(a,b,&t1,&t2); *tt=t1+t2;
    eraEpv00(2451545.,*tt-2451545.,helio,bary);
    std::copy_n(helio[0],3,pos);
    if(std::isfinite(lat) && std::isfinite(lon)) {
        double site[2][3],m[3][3];
        eraPvtob(lon*deg,lat*deg,alt,0,0,0,eraEra00(2451545.,jd-2451545.),site);
        eraC2i06a(2451545.,*tt-2451545.,m);
        for(int j=0;j<3;++j) pos[j]+=(m[0][j]*site[0][0]+m[1][j]*site[0][1]+m[2][j]*site[0][2])/149597870700.;
    }
    return 0;
}
