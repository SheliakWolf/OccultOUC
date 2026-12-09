// Batch fractional-aperture photometry on contiguous FITS pixels.
#include <algorithm>
#include <cmath>
#include <array>
#include <cstdint>
#include <cstddef>
#include <limits>
#include <vector>

namespace {
enum Quality : unsigned char { ok, no_sky, saturated, timestamp_mask, edge };

float median(std::vector<float>& v) {
    if (v.empty()) return std::numeric_limits<float>::quiet_NaN();
    auto middle = v.begin() + v.size() / 2;
    std::nth_element(v.begin(), middle, v.end());
    if (v.size() % 2) return *middle;
    return 0.5f * (*middle + *std::max_element(v.begin(), middle));
}

float sky_scatter(const std::vector<float>& sky, float background, std::vector<float>& scratch) {
    scratch.resize(sky.size());
    std::transform(sky.begin(), sky.end(), scratch.begin(),
                   [background](float pixel) { return std::abs(pixel - background); });
    return 1.4826f * median(scratch);
}
}

namespace {
constexpr int diagnostics_stride = 12;
struct RoiOptions {
    const long long* bad;
    int count;
    const double* stars;
    int star_count;
    double dx, dy;
    double* diagnostics;
};

bool isolated(const float* img,int w,int h,int x,int y,double sigma,double sat,double& m) {
    if(x<=0 || y<=0 || x>=w-1 || y>=h-1) return false;
    std::array<double,8> neighbors;
    int n=0;
    for(int j=-1;j<=1;++j) for(int i=-1;i<=1;++i) if(i || j) {
        const double v=img[(y+j)*w+x+i];
        if(!std::isfinite(v) || v>=sat) return false;
        neighbors[n++]=v;
    }
    std::sort(neighbors.begin(),neighbors.end());
    m=.5*(neighbors[3]+neighbors[4]);
    const double top=neighbors.back()-m;
    for(auto& v:neighbors) v=std::abs(v-m);
    std::sort(neighbors.begin(),neighbors.end());
    const double s=std::max({.5,sigma,1.4826*.5*(neighbors[3]+neighbors[4])});
    return img[y*w+x]-m>8*s && img[y*w+x]<sat && top<3*s;
}
}
// Returns zero on success. All output buffers are owned by the caller.
static int measure_roi(
    const float* image, int width, int height, const double* xy, std::size_t count,
    double r, double gain, double sat, int overlay, double* flux, double* error,
    unsigned char* flags, std::vector<float>& sky, std::vector<float>& scratch, const RoiOptions* opt=nullptr) noexcept {
    try {
        const int k = static_cast<int>(std::ceil(3 * r));
        const double outer2 = (3 * r) * (3 * r);
        const double inner2 = (2 * r) * (2 * r);
        const double aperture2 = (r + 0.5) * (r + 0.5);
        const double nan = std::numeric_limits<double>::quiet_NaN();
        sky.reserve((2 * k + 1) * (2 * k + 1));
        scratch.reserve(sky.capacity());

        for (std::size_t i = 0; i < count; ++i) {
            double* d=opt ? opt->diagnostics+i*diagnostics_stride : nullptr;
            if(d) {std::fill_n(d,diagnostics_stride,nan); d[8]=d[9]=d[10]=d[11]=0;}
            const double x = xy[2 * i], y = xy[2 * i + 1];
            if (!std::isfinite(x) || !std::isfinite(y) ||
                x < -k || y < -k || x > width + double(k) || y > height + double(k)) {
                flux[i] = error[i] = nan;
                flags[i] = edge;
                continue;
            }
            const int ix = static_cast<int>(std::nearbyint(x));
            const int iy = static_cast<int>(std::nearbyint(y));
            bool near_edge = ix - k < 0 || iy - k < 0 || ix + k >= width || iy + k >= height;
            double sum = 0, area = 0, weight2 = 0;
            double peak = -std::numeric_limits<double>::infinity();
            sky.clear();
            for (int row = iy - k; row <= iy + k; ++row) {
                const float* pixels = image +
                    static_cast<std::size_t>(std::clamp(row, 0, height - 1)) * width;
                const double dy2 = (row - y) * (row - y);
                for (int col = ix - k; col <= ix + k; ++col) {
                    const double rad2 = (col - x) * (col - x) + dy2;
                    const float pixel = pixels[near_edge ? std::clamp(col, 0, width - 1) : col];
                    if (rad2 >= inner2 && rad2 <= outer2 && std::isfinite(pixel))
                        sky.push_back(pixel);
                    if (rad2 < aperture2) {
                        const double w = std::min(1.0, r + 0.5 - std::sqrt(rad2));
                        sum += w * pixel;
                        area += w;
                        weight2 += w * w;
                        peak = std::max(peak, double(pixel));
                    }
                }
            }
            float bg = median(sky);
            float sigma = sky_scatter(sky, bg, scratch);
            const float limit = 3 * std::max(sigma, 0.5f);
            auto end = std::remove_if(sky.begin(), sky.end(),
                [bg, limit](float pixel) { return std::abs(pixel - bg) > limit; });
            if (end != sky.end()) {
                sky.erase(end, sky.end());
                bg = median(sky);
                sigma = sky_scatter(sky, bg, scratch);
            }
            if(d && !near_edge && !(overlay && iy-k<20) && std::isfinite(bg)) {
                double mass=0,mx=0,my=0,mrr=0;
                const int rad=static_cast<int>(std::ceil(r));
                int suspects=0, fixes=0;
                double delta=0;
                for(int yy=iy-rad;yy<=iy+rad;++yy) for(int xx=ix-rad;xx<=ix+rad;++xx) {
                    const double dx=xx-x,dy=yy-y,rr=dx*dx+dy*dy;
                    if(rr>r*r) continue;
                    const double v=std::max(0.,double(image[yy*width+xx])-bg);
                    mass+=v;mx+=v*dx;my+=v*dy;mrr+=v*rr;
                }
                double cx=0,cy=0,widthStar=nan;
                if(mass>0 && peak<sat && sum-area*bg>5*std::max(.5f,sigma)*std::sqrt(area)) {
                    cx=mx/mass;cy=my/mass;
                    widthStar=2.35482*std::sqrt(std::max(0.,.5*(mrr/mass-cx*cx-cy*cy)));
                    if(widthStar<.6 || widthStar>1.5*r) widthStar=nan;
                }
                if(opt->count>0 && peak<sat) {
                    // Visit certified detector coordinates within the ROI, including protected cores.
                    const long long lo=(static_cast<long long>(iy-k)<<32);
                    const long long hi=(static_cast<long long>(iy+k+1)<<32);
                    auto first=std::lower_bound(opt->bad,opt->bad+opt->count,lo);
                    std::vector<float> removed;
                    const double original_bg=bg;
                    // An uncertified second spike vetoes a correction even when the
                    // certified point would otherwise pass the stellar-core tests.
                    const int reach=static_cast<int>(std::ceil(r+.5));
                    for(int yy=iy-reach;yy<=iy+reach;yy++) for(int xx=ix-reach;xx<=ix+reach;xx++) {
                        if((xx-x)*(xx-x)+(yy-y)*(yy-y)>=aperture2)continue;
                        const long long key=(static_cast<long long>(yy)<<32)|static_cast<unsigned>(xx);
                        double local;
                        if(!std::binary_search(opt->bad,opt->bad+opt->count,key) &&
                            image[yy*width+xx]>bg+8*std::max(.5f,sigma) &&
                            isolated(image,width,height,xx,yy,sigma,sat,local))++suspects;
                    }
                    for(auto p=first;p!=opt->bad+opt->count && *p<hi;++p) {
                        int xx=static_cast<int>(*p & 0xffffffff),yy=static_cast<int>(*p>>32);
                        double dx=xx-x,dy=yy-y,rr=dx*dx+dy*dy,m;
                        bool ring=rr>=inner2 && rr<=outer2;
                        if((!ring && rr>=aperture2) || !isolated(image,width,height,xx,yy,sigma,sat,m)) continue;
                        ++suspects;
                        double core=std::max(2.,1.5*widthStar);
                        if(!std::isfinite(widthStar) || rr<=core*core || std::hypot(dx-cx,dy-cy)<=core ||
                            std::hypot(cx,cy)>1.0) continue;
                        bool neighbor=false;
                        for(int j=0;j<opt->star_count;++j) {
                            double sx=opt->stars[2*j]+opt->dx,sy=opt->stars[2*j+1]+opt->dy;
                            if(std::hypot(sx-x,sy-y)<.01) continue;
                            if(std::hypot(sx-xx,sy-yy)<=std::max(core,2*r)) {neighbor=true;break;}
                        }
                        if(neighbor) continue;
                        if(ring) removed.push_back(image[yy*width+xx]);
                        else {
                            ++fixes;
                            delta+=std::min(1.,r+.5-std::sqrt(rr))*(m-image[yy*width+xx]);
                        }
                    }
                    if(fixes+int(removed.size())==1 && suspects==1) {
                        sum+=delta;bool excluded=false;
                        if(!removed.empty()) {
                            auto it=std::find(sky.begin(),sky.end(),removed[0]);
                            if(it!=sky.end() && sky.size()>1) {sky.erase(it);excluded=true;bg=median(sky);sigma=sky_scatter(sky,bg,scratch);}
                        }
                        d[9]=removed.empty() || excluded ? 1 : 0; d[10]=delta-area*(bg-original_bg);
                    }
                    d[8]=suspects; d[11]=suspects>1 ? 2 : suspects>d[9] ? 1 : 0;
                }
                d[0]=x; d[1]=y; d[4]=bg; d[5]=sigma; d[6]=widthStar;
                d[7]=std::isfinite(widthStar) ? std::hypot(cx,cy) : nan;
            }
            const double f = sum - area * bg;
            const double variance = (sigma * sigma) * (weight2 + 1.5707963267948966 *
                area * area / std::max<std::size_t>(1, sky.size())) +
                (gain > 0 ? std::max(f, 0.0) / gain : 0);
            flux[i] = f;
            error[i] = std::sqrt(variance);
            Quality flag = ok;
            if (!std::isfinite(f) || !std::isfinite(error[i]) || error[i] <= 0) flag = no_sky;
            if (peak >= sat) flag = saturated;
            if (overlay && iy - k < 20) flag = timestamp_mask;
            flags[i] = near_edge ? edge : flag;
            if(d && flags[i]==ok) {d[2]=f;d[3]=error[i];}
        }
        return 0;
    } catch (...) {
        return 1;
    }
}

extern "C" __declspec(dllexport) int measure_apertures(
    const float* image, int width, int height, const double* xy, std::size_t count,
    double r, double gain, double sat, int overlay, double* flux, double* error,
    unsigned char* flags) noexcept {
    std::vector<float> sky, scratch;
    return measure_roi(image,width,height,xy,count,r,gain,sat,overlay,flux,error,flags,sky,scratch);
}

extern "C" __declspec(dllexport) int measure_apertures_v2(const float* img,int w,int h,const double* xy,
    size_t count,double r,double gain,double sat,int overlay,double* flux,double* err,unsigned char* flags,
    const long long* bad,int nbad,const double* stars,int nstars,double dx,double dy,double* diag) noexcept {
    std::vector<float> sky,scratch;
    RoiOptions opt{bad,nbad,stars,nstars,dx,dy,diag};
    return measure_roi(img,w,h,xy,count,r,gain,sat,overlay,flux,err,flags,sky,scratch,&opt);
}

// Evaluate the same fractional aperture and sky estimator used for science flux.
// Invalid radii have a NaN score. All buffers belong to the caller.
extern "C" __declspec(dllexport) int recommend_aperture(
    const float* image, int width, int height, double x, double y,
    const double* radii, int count, double gain, double saturation, int overlay,
    double* snr, double* net) noexcept {
    if (!image || !radii || !snr || !net || width <= 0 || height <= 0 || count < 1 || count > 5)
        return -1;
    std::vector<float> sky, scratch;
    const double xy[] = {x, y};
    // The caller supplies ascending radii. Start with the largest sky ring
    // so smaller trials reuse its allocation.
    for (int i = count - 1; i >= 0; --i) {
        snr[i] = net[i] = std::numeric_limits<double>::quiet_NaN();
        if (!(radii[i] >= 1 && radii[i] <= 32)) continue;
        double flux, error;
        unsigned char flag;
        if (measure_roi(image, width, height, xy, 1, radii[i], gain,
                              saturation, overlay, &flux, &error, &flag, sky, scratch)) return -1;
        if (flag == ok) {
            net[i] = flux;
            snr[i] = flux / error;
        }
    }
    return 0;
}

// Bilinearly sample one translated footprint and accumulate directly into the
// double-precision sum. Source and destination grids have the same dimensions.
template<int Sign> static int shift_accumulate(
    const float* __restrict image, double* __restrict total, int width, int height,
    int x0, int x1, int y0, int y1, int ix, int iy, double fx, double fy) noexcept {
    const int right = fx > 0;
    const int lower = fy > 0;
    if (width <= 0 || height <= 0 || x0 < 0 || y0 < 0 || x0 >= x1 ||
        y0 >= y1 || x1 > width || y1 > height || !(fx >= 0 && fx < 1) ||
        !(fy >= 0 && fy < 1) || ix < -x0 || iy < -y0 ||
        ix > width - x1 - right || iy > height - y1 - lower)
        return 1;
    const float w00 = static_cast<float>((1-fx)*(1-fy));
    const float w01 = static_cast<float>(fx*(1-fy));
    const float w10 = static_cast<float>((1-fx)*fy);
    const float w11 = static_cast<float>(fx*fy);
    const int count = x1-x0;
    for (int y=y0; y<y1; ++y) {
        const float* a = image + static_cast<std::size_t>(y+iy)*width + x0+ix;
        const float* b = a + static_cast<std::size_t>(lower)*width;
        double* dst = total + static_cast<std::size_t>(y)*width + x0;
        if (!right && !lower) {
            for (int x=0; x<count; ++x) dst[x] += Sign*a[x];
        } else {
            for (int x=0; x<count; ++x) {
                dst[x] += Sign*(double(a[x]*w00) + double(a[x+right]*w01)
                              + double(b[x]*w10) + double(b[x+right]*w11));
            }
        }
    }
    return 0;
}

// The first site is the target, followed by its selected comparison stars.
// Return the existing CSV quality code and three scalars without allocating
// full-catalog flux/error/string arrays for every incoming exposure.
static int measure_target_impl(const float* image,int w,int h,
    const double* sites,const double* baseline,int count,double dx,double dy,double radius,double gain,
    double sat,int overlay,double* values,double* common,const RoiOptions* opt=nullptr) noexcept {
    if(count<1 || count>9) return -1;
    std::fill_n(values,3,std::numeric_limits<double>::quiet_NaN());
    if(common) { common[0]=common[1]=std::numeric_limits<double>::quiet_NaN(); common[2]=0; }
    double xy[18],flux[9],error[9],ratios[8];
    unsigned char flags[9];
    for(int i=0;i<count;++i) {xy[2*i]=sites[2*i]+dx;xy[2*i+1]=sites[2*i+1]+dy;}
    std::vector<float> sky,scratch;
    if(measure_roi(image,w,h,xy,count,radius,gain,sat,overlay,flux,error,flags,sky,scratch,opt)) return -1;
    if(flags[0]!=ok) return flags[0];
    values[0]=flux[0];values[1]=error[0];
    int refs=0;
    for(int i=1;i<count;++i) if(flags[i]==ok && flux[i]>0) ratios[refs++]=flux[i]/baseline[i];
    if(refs==0 || refs*2<count-1) return 5;
    std::sort(ratios,ratios+refs);
    const double transparency=.5*(ratios[(refs-1)/2]+ratios[refs/2]);
    if(common) { common[0]=transparency; common[2]=refs; }
    if(!std::isfinite(baseline[0]) || baseline[0]<=0) return 6;
    const double level=transparency*baseline[0];
    if(common) common[1]=error[0]/level;
    values[2]=values[0]/level;
    return refs==1 ? 7 : 0;
}

extern "C" __declspec(dllexport) int measure_target_frame(const float* image,int w,int h,
    const double* sites,const double* baseline,int count,double dx,double dy,double radius,double gain,
    double sat,int overlay,double* values) noexcept {
    return measure_target_impl(image,w,h,sites,baseline,count,dx,dy,radius,gain,sat,overlay,values,nullptr);
}
extern "C" __declspec(dllexport) int measure_target_frame_ex(const float* image,int w,int h,
    const double* sites,const double* baseline,int count,double dx,double dy,double radius,double gain,
    double sat,int overlay,double* values,double* common) noexcept {
    return measure_target_impl(image,w,h,sites,baseline,count,dx,dy,radius,gain,sat,overlay,values,common);
}

extern "C" __declspec(dllexport) int measure_target_frame_v2(const float* img,int w,int h,const double* xy,
    const double* base,int n,double dx,double dy,double r,double gain,double sat,int overlay,double* values,
    double* common,const long long* bad,int nbad,const double* stars,int nstars,double* diag) noexcept {
    RoiOptions opt{bad,nbad,stars,nstars,dx,dy,diag};
    return measure_target_impl(img,w,h,xy,base,n,dx,dy,r,gain,sat,overlay,values,common,&opt);
}

extern "C" __declspec(dllexport) int shift_add(
    const float* image, double* total, int width, int height, int x0, int x1, int y0,
    int y1, int ix, int iy, double fx, double fy) noexcept {
    return shift_accumulate<1>(image, total, width, height, x0, x1, y0, y1, ix, iy, fx, fy);
}

extern "C" __declspec(dllexport) int shift_subtract(
    const float* image, double* total, int width, int height, int x0, int x1, int y0,
    int y1, int ix, int iy, double fx, double fy) noexcept {
    return shift_accumulate<-1>(image, total, width, height, x0, x1, y0, y1, ix, iy, fx, fy);
}
