#include <algorithm>
#include <cmath>
#include <limits>
#include <vector>
#include <numeric>

namespace {
float median(std::vector<float>& a) {
    auto m=a.begin()+a.size()/2;
    std::nth_element(a.begin(),m,a.end());
    return a.size()%2 ? *m : (*m+*std::max_element(a.begin(),m))*.5f;
}

struct Gaussian {
    int radius;
    std::vector<double> weights;
    explicit Gaussian(double sigma) : radius(int(3*sigma+.5)), weights(2*radius+1) {
        double sum=0;
        for(int k=-radius;k<=radius;++k) {
            double g=std::exp(-.5*k*k/(sigma*sigma));
            weights[k+radius]=g; sum+=g;
        }
        for(auto& w:weights) w/=sum;
    }
};

// All requested output pixels have a full input footprint. Compute the same
// separable y/x filter as SciPy, rounding the intermediate plane to float.
void smooth(const std::vector<float>& input,int stride,int pad,int side,
            const Gaussian& kernel,std::vector<float>& tmp,std::vector<float>& out) {
    const int kr=kernel.radius;
    for(int y=0;y<side;++y) {
        for(int x=pad-kr;x<pad+side+kr;++x) {
            double v=0;
            for(int k=-kr;k<=kr;++k)
                v+=kernel.weights[k+kr]*input[(pad+y+k)*stride+x];
            tmp[y*stride+x]=static_cast<float>(v);
        }
        for(int x=0;x<side;++x) {
            double v=0;
            for(int k=-kr;k<=kr;++k)
                v+=kernel.weights[k+kr]*tmp[y*stride+pad+x+k];
            out[y*side+x]=static_cast<float>(v);
        }
    }
}
}

// Finite, untruncated image of the compensated filter's unit impulse.
extern "C" __declspec(dllexport) int guide_impulse(double sigma,int pad,float* result) {
    if(!(sigma>0 && sigma<=2.) || pad<1 || pad>32) return -1;
    try {
        Gaussian narrow(sigma),wide(2*sigma);
        if(pad<wide.radius) return -1;
        for(int y=-pad;y<=pad;++y) for(int x=-pad;x<=pad;++x) {
            auto value=[&](const Gaussian& g) {
                if(std::abs(x)>g.radius || std::abs(y)>g.radius) return 0.f;
                return float(float(g.weights[y+g.radius])*g.weights[x+g.radius]);
            };
            result[(y+pad)*(2*pad+1)+x+pad]=value(narrow)-value(wide);
        }
        return 0;
    } catch(...) {return -1;}
}

extern "C" __declspec(dllexport) int global_offset(const double* pixels,int n,const double* guides,int m,double* result) {
    if(n<4 || m<4) return 0;
    if(n>48 || m>16) return -1;
    try {
        struct Point {double x,y;};
        struct Candidate {int votes;Point offset;};
        std::vector<Point> points;
        for(int i=0;i<n;++i) for(int j=0;j<m;++j)
            points.push_back({pixels[2*i]-guides[2*j],pixels[2*i+1]-guides[2*j+1]});
        auto close=[](Point a,Point b,double squared){double x=a.x-b.x,y=a.y-b.y;return x*x+y*y<=squared;};
        std::vector<int> order(points.size()),counts(points.size());
        std::iota(order.begin(),order.end(),0);
        for(auto i:order) for(auto p:points) counts[i]+=close(points[i],p,2.25*2.25);
        std::stable_sort(order.begin(),order.end(),[&](int a,int b){return counts[a]>counts[b];});
        std::vector<Candidate> candidates;
        for(int i:order) {
            if(counts[i]<4) break;
            bool stars[48]{},refs[16]{};
            std::vector<double> x,y;
            for(int j=0;j<int(points.size());++j) if(close(points[i],points[j],2.25*2.25)) {
                stars[j/m]=true;refs[j%m]=true;x.push_back(points[j].x);y.push_back(points[j].y);
            }
            int votes=int(std::min(std::count(stars,stars+n,true),std::count(refs,refs+m,true)));
            if(votes<4) continue;
            auto mid=[](std::vector<double>& a){std::sort(a.begin(),a.end());return (a[(a.size()-1)/2]+a[a.size()/2])*.5;};
            Point pos{mid(x),mid(y)};
            bool known=false;
            for(auto& c:candidates) if(std::hypot(pos.x-c.offset.x,pos.y-c.offset.y)<4) {known=true;break;}
            if(!known) candidates.push_back({votes,pos});
        }
        std::stable_sort(candidates.begin(),candidates.end(),[](const Candidate& a,const Candidate& b){return a.votes>b.votes;});
        if(candidates.empty() || (candidates.size()>1 && candidates[0].votes<=candidates[1].votes+1)) return 0;
        result[0]=candidates[0].offset.x;result[1]=candidates[0].offset.y;return 1;
    } catch(...) {return -1;}
}

extern "C" __declspec(dllexport) int guide_maps(const float* frame,int w,int h,int min_y,
    const double* guides,const float* weights,int count,int cx,int cy,int radius,int pad,
    double sigma,float kernel_norm,int has_target,double target_x,double target_y,
    double* combined,double* maps) noexcept {
    if(w<=0 || h<=min_y || min_y<0 || count<=0 || count>16 || radius<1 || radius>64 ||
       !(sigma>0 && sigma<=2.) || !(kernel_norm>0) || pad<int(6*sigma+.5)+1 || pad>32) return -1;
    try {
        const int side=2*radius+1, cells=side*side, extent=radius+pad, stride=2*extent+1;
        const int interp=side+1;
        const Gaussian narrow(sigma), broad(2*sigma);
        std::vector<float> patch(stride*stride), clean(patch.size()), scratch;
        std::vector<float> tmp(interp*stride), fine(interp*interp), wide(fine.size());
        std::vector<unsigned char> valid(cells);
        std::vector<float> weight2(cells,0);
        std::fill_n(combined,cells,0.);
        for(int g=0;g<count;++g) {
            const double gx=std::floor(guides[2*g]), gy=std::floor(guides[2*g+1]);
            const double ax=gx+cx, ay=gy+cy;
            const double fx=guides[2*g]-gx, fy=guides[2*g+1]-gy;
            for(int y=0;y<stride;++y) {
                const int sy=int(std::clamp(ay+y-extent,double(min_y),double(h-1)));
                for(int x=0;x<stride;++x) {
                    const int sx=int(std::clamp(ax+x-extent,0.,double(w-1)));
                    patch[y*stride+x]=frame[size_t(sy)*w+sx];
                }
            }
            scratch.clear();
            for(int y=1;y<stride;++y)
                for(int x=1;x<stride;++x)
                    scratch.push_back(std::abs(patch[y*stride+x]-patch[(y-1)*stride+x-1]));
            float noise=median(scratch)/.954f;
            if (noise<=0) {
                bool integer=true;
                float high=1.e-20f;
                for(float v:patch) { integer &= v==std::nearbyint(v); high=std::max(high,std::abs(v)); }
                noise=integer ? .5f : std::numeric_limits<float>::epsilon()*high;
            }
            scratch=patch;
            const float sky=median(scratch);
            clean=patch;
            for(int y=1;y<stride-1;++y) for(int x=1;x<stride-1;++x) {
                int i=y*stride+x;
                float neighbors=(patch[i-stride]+patch[i+stride]+patch[i-1]+patch[i+1])*.25f;
                float limit=neighbors+1.5f*std::max(neighbors-sky,0.f)+4*noise;
                clean[i]=std::min(patch[i],limit);
            }
            smooth(clean,stride,pad,interp,narrow,tmp,fine);
            smooth(clean,stride,pad,interp,broad,tmp,wide);
            for(size_t i=0;i<fine.size();++i) fine[i]=(fine[i]-wide[i])/(noise*kernel_norm);
            double* gm=maps+size_t(g)*cells;
            double max_response=1.;
            for(int y=0;y<side;++y) for(int x=0;x<side;++x) {
                const int i=y*side+x, j=y*interp+x;
                const double px=ax+x-radius,py=ay+y-radius;
                const bool target_zone=has_target && std::abs(px-target_x-cx)<=extent &&
                                                      std::abs(py-target_y-cy)<=extent;
                valid[i]=px>=4 && px<w-4 && py>=min_y+4 && py<h-4 && !target_zone;
                const double upper=fine[j]*(1-fx)+fine[j+1]*fx;
                const double lower=fine[j+interp]*(1-fx)+fine[j+interp+1]*fx;
                gm[i]=valid[i] ? upper*(1-fy)+lower*fy : 0.;
                max_response=std::max(max_response,gm[i]);
            }
            const double scaled_weight=weights[g]*std::min(1.,24./max_response);
            for(int i=0;i<cells;++i) if(valid[i]) {
                combined[i]+=scaled_weight*gm[i];
                weight2[i]+=weights[g]*weights[g];
            }
        }
        for(int i=0;i<cells;++i) combined[i]/=std::max(1.e-10f,std::sqrt(weight2[i]));
        return 0;
    } catch(...) {return -2;}
}

extern "C" __declspec(dllexport) int guide_peak(const double* field,int w,int h,double* result) {
    if(w<=0 || h<=0) return -1;
    const size_t i=std::max_element(field,field+size_t(w)*h)-field;
    const int x=int(i%w), y=int(i/w);
    const double score=field[i];
    result[0]=x; result[1]=y; result[2]=score; result[3]=0;
    if(x==0 || y==0 || x==w-1 || y==h-1) return 0;
    double second=-std::numeric_limits<double>::infinity();
    for(int yy=0;yy<h;++yy) for(int xx=0;xx<w;++xx)
        if((y-yy)*(y-yy)+(x-xx)*(x-xx)>=16) second=std::max(second,field[size_t(yy)*w+xx]);
    auto refine=[score](double left,double right) {
        double curvature=2*score-left-right;
        return curvature>0 ? std::clamp((right-left)/(2*curvature),-.5,.5) : 0.;
    };
    result[0]+=refine(field[i-1],field[i+1]);
    result[1]+=refine(field[i-w],field[i+w]);
    result[3]=score-second>std::max(1.,score*.12);
    return 0;
}

namespace {
bool unique_source(const double* sources,size_t count,size_t id,double x,double y,int radius) {
    for(size_t i=0;i<count;++i)
        if(i!=id && std::abs(sources[2*i]-x)<=radius+2 && std::abs(sources[2*i+1]-y)<=radius+2)
            return false;
    return true;
}

double peer_support(const double* maps,int cells,int at,const float* weights,int count,int& brightest) {
    brightest=0;
    for(int i=1;i<count;++i)
        if(maps[i*cells+at]>maps[brightest*cells+at]) brightest=i;
    double sum=0.;
    float w2=0.f;
    for(int i=0;i<count;++i) {
        double v=maps[i*cells+at];
        if(i!=brightest && v!=0.) { sum+=weights[i]*v; w2+=weights[i]*weights[i]; }
    }
    return sum/std::max(1.e-10f,std::sqrt(w2));
}
}

// Inputs are peaks on the trial-displacement grid. Keep the pooled-evidence
// decision separate so the common single-exposure path never computes a stack.
extern "C" __declspec(dllexport) int match_guides(const double* combined,const double* maps,
    const float* weights,const double* guides,const size_t* ids,int count,const double* sources,
    size_t source_count,int radius,const double* evidence,int pooled,double* result) {
    if(radius<1 || radius>64 || count<1 || count>16) return -1;
    const int side=2*radius+1,cells=side*side;
    auto index=[side](const double* p) {
        return static_cast<int>(std::nearbyint(p[1]))*side + static_cast<int>(std::nearbyint(p[0]));
    };
    auto unambiguous=[&](int guide,const double* p) {
        return unique_source(sources,source_count,ids[guide],
            guides[2*guide]+p[0]-radius,guides[2*guide+1]+p[1]-radius,radius);
    };
    double p[4];
    guide_peak(evidence,side,side,p);
    const int at=index(p);
    int brightest;
    double peers=peer_support(maps,cells,at,weights,count,brightest);
    if(pooled) {
        if (p[3] && p[2]>=6 && combined[at]>=std::max({1.8,.16*p[2],result[2]-2.5}) &&
            (peers>=1.5 || unambiguous(brightest,p))) {
            std::copy_n(p,3,result); return 3;
        }
        return 0;
    }
    std::copy_n(p,3,result);
    if(p[3] && p[2]>=6 && peers>=2.5) return 1;
    size_t high=std::max_element(maps,maps+count*cells)-maps;
    int best=int(high/cells);
    guide_peak(maps+best*cells,side,side,p);
    if(p[3] && p[2]>=10 && combined[index(p)]>=std::max(1.,.8*result[2]) && unambiguous(best,p)) {
        std::copy_n(p,3,result); return 2;
    }
    return 0;
}
