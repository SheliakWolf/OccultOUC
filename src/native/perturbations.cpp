#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <vector>
extern "C" {
#include "vendor/erfa/erfa.h"
}
namespace {
#include "dop853.inc"
using State=std::array<double,6>;
using Stages=std::array<State,16>;
constexpr double rtol=2e-11,atol=2e-13,mu=.01720209895*.01720209895;
double cube_norm(const double* p) {
    double sq=p[0]*p[0]+p[1]*p[1]+p[2]*p[2];
    return sq*std::sqrt(sq);
}
State derivative(double epoch,double dt,const State& y) {
    constexpr double inverseMass[]={6023600.,408523.71,328900.56,3098708.,1047.3486,3497.898,22902.98,19412.24};
    State dy={y[3],y[4],y[5]};
    double central=cube_norm(y.data());
    for(int j=0;j<3;++j) dy[3+j]=-y[j]/central;
    for(int planet=0;planet<8;++planet) {
        double pv[2][3],delta[3];
        eraPlan94(2451545.,epoch-2451545.+dt,planet+1,pv);
        for(int j=0;j<3;++j) delta[j]=pv[0][j]-y[j];
        double a=cube_norm(delta),b=cube_norm(pv[0]);
        for(int j=0;j<3;++j) dy[3+j]+=(delta[j]/a-pv[0][j]/b)/inverseMass[planet];
    }
    for(int j=3;j<6;++j) dy[j]*=mu;
    return dy;
}
State stage(const State& y,const Stages& k,const double* coeff,int n,double step) {
    State out{};
    for(int j=0;j<6;++j) {
        double sum=0;
        for(int i=0;i<n;++i) sum+=coeff[i]*k[i][j];
        out[j]=y[j]+step*sum;
    }
    return out;
}
struct Segment {
    double t,h;
    std::array<double,3> origin;
    double f[7][3];
    double position(int j,double time) const {
        double x=(time-t)/h, value=0;
        for(int k=6;k>=0;--k) value=(value+f[k][j])*(k%2?1-x:x);
        return origin[j]+value;
    }
};
bool integrate(double epoch,const State& initial,double end,std::vector<Segment>& segments) {
    double t=0,absH=std::min(.05,std::abs(end)),dir=std::copysign(1.,end);
    State y=initial;
    Stages k{};
    k[0]=derivative(epoch,0,y);
    bool rejected=false;
    while(dir*(end-t)>0) {
        if(segments.size()>100000) return false;
        double next=absH>=std::abs(end-t)?end:t+dir*absH;
        double h=next-t;
        if(t==next) return false;
        for(int i=1;i<12;++i) k[i]=derivative(epoch,t+C[i]*h,stage(y,k,A[i],i,h));
        State yn=stage(y,k,B,12,h);
        k[12]=derivative(epoch,next,yn);
        double norm3=0,norm5=0;
        for(int j=0;j<6;++j) {
            double scale=atol+rtol*std::max(std::abs(y[j]),std::abs(yn[j]));
            double e3=0,e5=0;
            for(int i=0;i<13;++i) {e3+=E3[i]*k[i][j];e5+=E5[i]*k[i][j];}
            norm3+=std::pow(e3/scale,2); norm5+=std::pow(e5/scale,2);
        }
        double error=norm3==0 && norm5==0 ? 0 : std::abs(h)*norm5/std::sqrt(6*(norm5+.01*norm3));
        if(!std::isfinite(error)) return false;
        double factor=error==0 ? 10 : std::clamp(.9*std::pow(error,-.125),.2,10.);
        absH=std::abs(h)*(rejected?std::min(factor,1.):factor);
        if(error>=1) {rejected=true;continue;}
        rejected=false;
        for(int i=13;i<16;++i) k[i]=derivative(epoch,t+C[i]*h,stage(y,k,A[i],i,h));
        Segment s{}; s.t=t;s.h=h;
        for(int j=0;j<3;++j) {
            double delta=yn[j]-y[j]; s.origin[j]=y[j];s.f[0][j]=delta;
            s.f[1][j]=h*k[0][j]-delta;
            s.f[2][j]=2*delta-h*(k[0][j]+k[12][j]);
            for(int l=0;l<4;++l) for(int i=0;i<16;++i) s.f[l+3][j]+=h*D[l][i]*k[i][j];
        }
        segments.push_back(s);
        t=next;y=yn;k[0]=k[12];
    }
    return true;
}
}

// times are TT Julian dates; observer and output vectors are equatorial AU.
extern "C" __declspec(dllexport) int perturbed_positions(double epoch,const double* initial,const double* times,
        const double* observer,const double* initialLight,int n,double* relative,double* heliocentric) {
    if(n<1) return -1;
    try {
        State y;std::copy_n(initial,6,y.begin());
        double lo=0,hi=0;
        for(int i=0;i<n;++i) {
            if(!std::isfinite(times[i]) || !std::isfinite(initialLight[i]) || std::abs(times[i]-epoch)>3652) return 2;
            double dt=times[i]-epoch-initialLight[i];
            lo=std::min(lo,dt-.02);hi=std::max(hi,dt+.02);
        }
        std::vector<Segment> before,after;
        if(!integrate(epoch,y,lo,before) || !integrate(epoch,y,hi,after)) return 1;
        for(int i=0;i<n;++i) {
            double light=initialLight[i];
            for(int repeat=0;repeat<3;++repeat) {
                double dt=times[i]-epoch-light;
                const auto& table=dt<0?before:after;
                const Segment* s=nullptr;
                if(dt!=0) {
                    if(table.empty()) return 1;
                    auto pos=std::lower_bound(table.begin(),table.end(),std::abs(dt),
                        [](const Segment& v,double a){return std::abs(v.t+v.h)<a;});
                    s=pos==table.end()?&table.back():&*pos;
                }
                double sq=0;
                for(int j=0;j<3;++j) {
                    int k=3*i+j;
                    heliocentric[k]=s?s->position(j,dt):y[j];
                    relative[k]=heliocentric[k]-observer[k];
                    sq+=relative[k]*relative[k];
                }
                light=std::sqrt(sq)*.00577551833;
                if(!std::isfinite(light)) return 1;
            }
        }
        return 0;
    } catch (...) {return -1;}
}
