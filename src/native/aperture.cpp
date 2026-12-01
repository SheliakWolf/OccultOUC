// Batch fractional-aperture photometry on contiguous FITS pixels.
#include <algorithm>
#include <cmath>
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

// Returns zero on success. All output buffers are owned by the caller.
extern "C" __declspec(dllexport) int measure_apertures(
    const float* image, int width, int height, const double* xy, std::size_t count,
    double r, double gain, double sat, int overlay, double* flux, double* error,
    unsigned char* flags) noexcept {
    try {
        const int k = static_cast<int>(std::ceil(3 * r));
        const double outer2 = (3 * r) * (3 * r);
        const double inner2 = (2 * r) * (2 * r);
        const double aperture2 = (r + 0.5) * (r + 0.5);
        const double nan = std::numeric_limits<double>::quiet_NaN();
        std::vector<float> sky, scratch;
        sky.reserve((2 * k + 1) * (2 * k + 1));
        scratch.reserve(sky.capacity());

        for (std::size_t i = 0; i < count; ++i) {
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
        }
        return 0;
    } catch (...) {
        return 1;
    }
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
    double sat,int overlay,double* values,double* common) noexcept {
    if(count<1 || count>9) return -1;
    std::fill_n(values,3,std::numeric_limits<double>::quiet_NaN());
    if(common) { common[0]=common[1]=std::numeric_limits<double>::quiet_NaN(); common[2]=0; }
    double xy[18],flux[9],error[9],ratios[8];
    unsigned char flags[9];
    for(int i=0;i<count;++i) {xy[2*i]=sites[2*i]+dx;xy[2*i+1]=sites[2*i+1]+dy;}
    if(measure_apertures(image,w,h,xy,count,radius,gain,sat,overlay,flux,error,flags)) return -1;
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
