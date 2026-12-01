#include <algorithm>
#include <array>
#include <cmath>
#include <complex>
#include <cstdlib>
#include <cstdint>
#include <limits>
#include <numeric>
#include <unordered_map>
#include <vector>

namespace {
using Point=std::complex<double>;
constexpr double rad=3.14159265358979323846/180., arc=3600./rad;
struct Star {double ra,dec,mag;};
Point tangent(const Star& s,double ra,double dec) {
    double r=(s.ra-ra)*rad,d=s.dec*rad,b=dec*rad;
    double den=std::sin(d)*std::sin(b)+std::cos(d)*std::cos(b)*std::cos(r);
    return Point(std::cos(d)*std::sin(r),std::sin(d)*std::cos(b)-std::cos(d)*std::sin(b)*std::cos(r))*(arc/den);
}
uint64_t key(int x,int y) {return (uint64_t(uint32_t(x))<<32)|uint32_t(y);}
class Grid {
    const std::vector<Point>& sky;
    double cell;
    std::unordered_map<uint64_t,std::vector<int>> bins;
public:
    Grid(const std::vector<Point>& points,double edge):sky(points),cell(edge) {
        for(int i=0;i<int(sky.size());++i)
            bins[key(int(std::floor(sky[i].real()/cell)),int(std::floor(sky[i].imag()/cell)))].push_back(i);
    }
    int nearest(Point p,double radius,double& squared) const {
        squared=radius*radius;
        if(!std::isfinite(p.real()) || !std::isfinite(p.imag()) ||
           std::abs(p.real()/cell)>2.e9 || std::abs(p.imag()/cell)>2.e9) return -1;
        int x=int(std::floor(p.real()/cell)), y=int(std::floor(p.imag()/cell)), best=-1;
        for(int j=y-1;j<=y+1;++j) for(int i=x-1;i<=x+1;++i) {
            auto found=bins.find(key(i,j));
            if(found==bins.end()) continue;
            for(int index:found->second) {
                double d=std::norm(p-sky[index]);
                if(d<squared || (d==squared && (best<0 || index<best))) {best=index;squared=d;}
            }
        }
        return best;
    }
};
struct Pair {int first,second; Point delta; double length;};
struct Match {int row,cat; double d;};
bool refine(const std::vector<Point>& pixels,const std::vector<Point>& sky,const std::vector<Match>& matches,
            std::array<Point,3>& fit) {
    Point center{},mean{};
    for(auto m:matches) {center+=pixels[m.row];mean+=sky[m.cat];}
    center/=double(matches.size());mean/=double(matches.size());
    double xx=0,xy=0,yy=0;
    Point u{},v{};
    for(auto m:matches) {
        Point p=pixels[m.row]-center, s=sky[m.cat]-mean;
        xx+=p.real()*p.real();xy+=p.real()*p.imag();yy+=p.imag()*p.imag();
        u+=p.real()*s; v+=p.imag()*s;
    }
    double det=xx*yy-xy*xy;
    if(!(det>std::numeric_limits<double>::epsilon()*xx*yy*16)) return false;
    fit[0]=(yy*u-xy*v)/det;fit[1]=(xx*v-xy*u)/det;
    fit[2]=mean-center.real()*fit[0]-center.imag()*fit[1];
    return true;
}
}

// Match independently at each update. seed is optional and contains tangent-plane arcseconds.
extern "C" __declspec(dllexport) int solve_plate(const double* xy,int n,const Star* catalog,int m,
        int w,int h,double ra,double dec,double scale,const double* seed,double* matrix,int* ids,double* rms) {
    if(n<5 || m<5 || w<1 || h<1 || !(scale>0)) return 1;
    try {
        std::vector<Point> sky(m),pixels(n),im(n),pred(n);
        for(int i=0;i<m;++i) sky[i]=tangent(catalog[i],ra,dec);
        for(int i=0;i<n;++i) {
            pixels[i]=Point(xy[2*i]-(w-1)*.5,xy[2*i+1]-(h-1)*.5);
            im[i]=pixels[i]*scale;
        }
        double tol=std::max(1.65,scale*2.2), span=std::hypot(double(w),double(h))*scale;
        double maxOffset=std::max(span*1.5,.18*3600)*.88;
        Grid grid(sky,tol*1.5);
        std::vector<bool> used(m);
        int distinct=0;
        if(seed) for(int i=0;i<n;++i) {
            pred[i]={seed[2*i],seed[2*i+1]}; double d;
            int idx=grid.nearest(pred[i],tol*1.5,d);
            if(idx>=0 && !used[idx]) {used[idx]=true;++distinct;}
        }
        if(distinct<5) {
            std::vector<int> bright(m);
            std::iota(bright.begin(),bright.end(),0);
            auto magnitude=[&](int i){return std::isfinite(catalog[i].mag)?catalog[i].mag:99.;};
            std::stable_sort(bright.begin(),bright.end(),[&](int i,int j){return magnitude(i)<magnitude(j);});
            bright.resize(std::min(300,m));
            std::vector<Pair> pairs;
            for(size_t i=0;i<bright.size();++i) for(size_t j=i+1;j<bright.size();++j) {
                Point delta=sky[bright[j]]-sky[bright[i]];
                pairs.push_back({bright[i],bright[j],delta,std::abs(delta)});
            }
            std::stable_sort(pairs.begin(),pairs.end(),[](const Pair& a,const Pair& b){return a.length<b.length;});
            int best=0,samples=std::min(24,n);
            double bestError=std::numeric_limits<double>::infinity();
            std::vector<size_t> seen(m);
            size_t hypothesis=0;
            Point offset{},rotation{}; bool mirrored=false;
            for(int j=1;j<std::min(11,n);++j) {
                for(int i=0;i<j;++i) {
                    double length=std::abs(im[j]-im[i]);
                    if(length<span*.1) continue;
                    auto first=std::lower_bound(pairs.begin(),pairs.end(),length*.91,[](const Pair& p,double v){return p.length<v;});
                    for(bool mirror:{false,true}) for(bool reverse:{false,true}) {
                        Point a=mirror?std::conj(im[i]):im[i],b=mirror?std::conj(im[j]):im[j];
                        for(auto it=first;it!=pairs.end() && it->length<1.09*length;++it) {
                            const Pair& pair=*it;
                            Point rot=(reverse?-pair.delta:pair.delta)/(b-a);
                            Point off=sky[reverse?pair.second:pair.first]-rot*a;
                            if(std::abs(off)>=maxOffset) continue;
                            ++hypothesis;
                            int votes=0;
                            double error=0;
                            for(int k=0;k<samples;++k) {
                                double d;
                                int id=grid.nearest(off+rot*(mirror?std::conj(im[k]):im[k]),tol,d);
                                if(id>=0 && seen[id]!=hypothesis) {seen[id]=hypothesis;++votes;error+=d;}
                                if(votes+samples-k-1<best) break;
                            }
                            if(votes>best || (votes==best && error<bestError)) {
                                best=votes;bestError=error;rotation=rot;offset=off;mirrored=mirror;
                            }
                        }
                    }
                }
                if(best>=std::max(8.,samples*.55)) break;
            }
            if(best<5) return 1;
            for(int i=0;i<n;++i) pred[i]=offset+rotation*(mirrored?std::conj(im[i]):im[i]);
        }
        std::array<Point,3> fit;
        std::vector<Match> matches;
        for(double threshold:{tol*1.5,tol,tol,std::max(.85,scale*1.7)}) {
            matches.clear();
            for(int i=0;i<n;++i) {
                double d;
                int idx=grid.nearest(pred[i],threshold,d);
                if(idx>=0) matches.push_back({i,idx,d});
            }
            std::stable_sort(matches.begin(),matches.end(),[](Match a,Match b){return a.d<b.d;});
            std::fill(used.begin(),used.end(),false);
            matches.erase(std::remove_if(matches.begin(),matches.end(),[&](const Match& v){
                if(used[v.cat]) return true;
                used[v.cat]=true; return false;
            }),matches.end());
            if(matches.size()<5 || !refine(pixels,sky,matches,fit)) return 2;
            for(int i=0;i<n;++i) pred[i]=pixels[i].real()*fit[0]+pixels[i].imag()*fit[1]+fit[2];
        }
        std::fill_n(ids,n,-1);
        double sum=0;
        for(auto m:matches) {sum+=std::norm(pred[m.row]-sky[m.cat]);ids[m.row]=m.cat;}
        *rms=std::sqrt(sum/matches.size());
        double det=fit[0].real()*fit[1].imag()-fit[0].imag()*fit[1].real();
        double tr=std::norm(fit[0])+std::norm(fit[1]);
        double largest=std::sqrt(.5*(tr+std::sqrt(std::max(0.,tr*tr-4*det*det))));
        if(!std::isfinite(*rms) || *rms>std::max(1.3,scale*1.3) || std::abs(det)<1.e-8 || std::abs(det)/largest<scale*.75) return 3;
        for(int j=0;j<3;++j) {matrix[2*j]=fit[j].real();matrix[2*j+1]=fit[j].imag();}
        return 0;
    } catch (...) {return -1;}
}

#include "regional.inc"

// Only considers catalog stars close to an existing frame WCS. The proposal
// radius tolerates small registration and SIP errors; acceptance is evaluated
// independently in the original reference pixels at subpixel precision.
extern "C" __declspec(dllexport) int refine_frame_wcs(const double* xy,int n,const Star* catalog,int m,
        int w,int h,double ra,double dec,double scale,const double* seed,double* matrix,int* ids,double* rms) {
    if(!seed || n<5 || m<5 || !(scale>0)) return 1;
    try {
        std::vector<Point> sky(m),pixels(n);
        for(int j=0;j<m;j++) sky[j]=tangent(catalog[j],ra,dec);
        const double radius=6*scale;
        Grid grid(sky,radius);
        std::vector<Match> pairs;
        for(int i=0;i<n;i++) {
            pixels[i]={xy[2*i]-(w-1)*.5,xy[2*i+1]-(h-1)*.5};
            double d;
            int j=grid.nearest({seed[2*i],seed[2*i+1]},radius,d);
            if(j>=0) pairs.push_back({i,j,d});
        }
        if(pairs.size()<5) return 1;
        std::stable_sort(pairs.begin(),pairs.end(),[](Match a,Match b){return a.d<b.d;});
        std::vector<bool> used(m,false);
        pairs.erase(std::remove_if(pairs.begin(),pairs.end(),[&](Match p){
            if(used[p.cat]) return true;
            used[p.cat]=true; return false;
        }),pairs.end());
        if(pairs.size()<5) return 1;
        std::array<Point,3> best{};
        std::vector<Match> winners,sample(3),inliers;
        double bestRms=std::numeric_limits<double>::infinity();
        bool ambiguous=false;
        auto project=[&](const std::array<Point,3>& fit,int row){
            return pixels[row].real()*fit[0]+pixels[row].imag()*fit[1]+fit[2];
        };
        const int anchors=std::min(20,int(pairs.size()));
        for(int a=0;a<anchors;a++) for(int b=a+1;b<anchors;b++) for(int c=b+1;c<anchors;c++) {
            sample[0]=pairs[a];sample[1]=pairs[b];sample[2]=pairs[c];
            std::array<Point,3> fit;
            if(!refine(pixels,sky,sample,fit)) continue;
            inliers.clear();
            for(auto p:pairs) if(std::abs(project(fit,p.row)-sky[p.cat])<=1.5*scale) inliers.push_back(p);
            if(inliers.size()<5 || inliers.size()<winners.size() || !refine(pixels,sky,inliers,fit)) continue;
            double xx=std::norm(fit[0]), yy=std::norm(fit[1]);
            if(std::min(xx,yy)<.80*scale*scale || std::max(xx,yy)>1.22*scale*scale ||
               std::abs((fit[0]*std::conj(fit[1])).real())>.09*std::sqrt(xx*yy)) continue;
            Point mean{};
            double err=0,largest=0;
            for(auto p:inliers) {
                double d=std::norm(project(fit,p.row)-sky[p.cat]);
                err+=d;largest=std::max(largest,d);mean+=pixels[p.row];
            }
            double sigma=std::sqrt(err/inliers.size());
            if(sigma>.70*scale || largest>2.25*scale*scale) continue;
            mean/=double(inliers.size());
            double vx=0,vy=0,cov=0;
            for(auto p:inliers) {
                Point delta=pixels[p.row]-mean;
                vx+=delta.real()*delta.real();vy+=delta.imag()*delta.imag();
                cov+=delta.real()*delta.imag();
            }
            if(vx+vy<.005*inliers.size()*(double(w)*w+double(h)*h) || vx*vy-cov*cov<.014*(vx+vy)*(vx+vy)) continue;
            bool valid=true;
            if(inliers.size()<=6) for(size_t k=0;k<inliers.size() && valid;k++) {
                auto held=inliers;held.erase(held.begin()+k);
                std::array<Point,3> f;
                valid=refine(pixels,sky,held,f) && std::abs(project(f,inliers[k].row)-sky[inliers[k].cat])<=1.8*scale;
            }
            if(!valid) continue;
            // A compact group should not extrapolate to a remote WCS elsewhere on the detector.
            for(int i=0;i<n && valid;i++) valid=std::abs(project(fit,i)-Point(seed[2*i],seed[2*i+1]))<=12*scale;
            if(!valid) continue;
            if(inliers.size()>winners.size()) ambiguous=false;
            else if(std::abs(fit[2]-best[2])>2*scale || std::abs(fit[0]-best[0])*w>4*scale ||
                    std::abs(fit[1]-best[1])*h>4*scale) ambiguous=true;
            if(inliers.size()>winners.size() || sigma<bestRms) {best=fit;winners=inliers;bestRms=sigma;}
        }
        if(winners.size()<5 || ambiguous) return 1;
        std::fill_n(ids,n,-1);
        for(auto p:winners) ids[p.row]=p.cat;
        for(int j=0;j<3;j++){matrix[2*j]=best[j].real();matrix[2*j+1]=best[j].imag();}
        *rms=bestRms;
        return 0;
    } catch(...) {return -1;}
}
