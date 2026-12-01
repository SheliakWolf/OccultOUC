#include <algorithm>
#include <cmath>
#include <cstdint>
#include <limits>

namespace {
// On-disk little-endian catalog.ORB record, shared by offline and live solving.
#pragma pack(push, 1)
struct Orbit {
    char code[7];
    int32_t epoch, anomaly, perihelion, node, inclination, eccentricity;
    double axis, motion;
};
#pragma pack(pop)
static_assert(sizeof(Orbit)==47);
constexpr double pi=3.14159265358979323846, deg=pi/180., K=.01720209895;
struct Vector {double x,y,z;};
double length(Vector v) {return std::sqrt(v.x*v.x+v.y*v.y+v.z*v.z);}

void propagate(const Orbit& a,double tt,Vector& position,Vector& velocity) {
    double phase=a.anomaly*1.e-5*deg+(tt-(a.epoch+2451544.5))*a.motion*deg;
    double m=phase-2*pi*std::floor((phase+pi)/(2*pi));
    double e=a.eccentricity*1.e-7;
    double E=(e>.8 && m!=0.) ? m+std::copysign(.85*e,m) : m;
    for(int j=0;j<12;++j) {
        double next=E-(E-e*std::sin(E)-m)/(1-e*std::cos(E));
        if(next==E) break;
        E=next;
    }
    const double w=a.perihelion*1.e-5*deg, o=a.node*1.e-5*deg, inc=a.inclination*1.e-5*deg;
    const double cw=std::cos(w),sw=std::sin(w),co=std::cos(o),so=std::sin(o),ci=std::cos(inc),si=std::sin(inc);
    const Vector P={co*cw-so*sw*ci,so*cw+co*sw*ci,sw*si};
    const Vector Q={-co*sw-so*cw*ci,-so*sw+co*cw*ci,cw*si};
    const double ce=std::cos(23.439291111*deg),se=std::sin(23.439291111*deg);
    auto equator=[&](double x,double y) {
        Vector u={P.x*x+Q.x*y,P.y*x+Q.y*y,P.z*x+Q.z*y};
        return Vector{u.x,u.y*ce-u.z*se,u.y*se+u.z*ce};
    };
    const double b=std::sqrt(1-e*e), c=std::cos(E), s=std::sin(E);
    position=equator(a.axis*(c-e),a.axis*b*s);
    const double rate=K/std::sqrt(a.axis)/(1-e*c);
    velocity=equator(-s,b*c);
    velocity.x*=rate; velocity.y*=rate; velocity.z*=rate;
}
}

extern "C" __declspec(dllexport) int orbit_states(const Orbit* orbits,size_t n,const double* times,
    size_t nt,Vector* position,Vector* velocity) {
    if(!n || !nt) return 0;
    if(n!=1 && nt!=1 && n!=nt) return -1;
    for(size_t i=0;i<std::max(n,nt);++i)
        propagate(orbits[n==1?0:i], times[nt==1?0:i],position[i],velocity[i]);
    return 0;
}

// Offline single-frame search uses the same tangent distance and light-time
// refinement as ephemeris.field_objects. Return indices relative to this batch.
extern "C" __declspec(dllexport) int field_candidates(const Orbit* rows,int n,double tt,const Vector* observer,
                                                       double ra,double dec,double radius,int* indices) {
    int count=0;
    for(int i=0;i<n;++i) {
        if(std::abs(tt-(rows[i].epoch+2451544.5))>=3652.) continue;
        Vector p,v;
        propagate(rows[i],tt,p,v);
        const double light=length({p.x-observer->x,p.y-observer->y,p.z-observer->z})*.00577551833;
        propagate(rows[i],tt-light,p,v);
        p.x-=observer->x;p.y-=observer->y;p.z-=observer->z;
        double delta=std::remainder(std::atan2(p.y,p.x)/deg-ra,360.)*std::cos(dec*deg);
        if(std::hypot(delta,std::atan2(p.z,std::hypot(p.x,p.y))/deg-dec)<radius) indices[count++]=i;
    }
    return count;
}

// Coarse candidate selection only. The caller still integrates surviving
// orbits with planetary perturbations, light time and the actual observing site.
extern "C" __declspec(dllexport) int screen_orbits(const Orbit* rows,size_t n,double tt,
    const double* observer,const double* center,double radius,double interval,unsigned char* status) {
    for(size_t i=0;i<n;++i) {
        const auto& a=rows[i];
        const double age=std::abs(tt-(a.epoch+2451544.5));
        if(age>3652 || !(a.axis>0) || !std::isfinite(a.axis) || !std::isfinite(a.motion) ||
           a.eccentricity<0 || a.eccentricity>=10000000) {status[i]=0; continue;}
        Vector pos,vel;
        propagate(a,tt,pos,vel);
        const Vector delta={pos.x-observer[0],pos.y-observer[1],pos.z-observer[2]};
        const double distance=length(delta);
        const double travel=(length(vel)+.04)*(interval/2/86400+distance*.00577552);
        const double motion=travel>=distance ? pi : std::asin(std::clamp(travel/std::max(distance,1.e-12),0.,1.));
        const double years=1+age/365.;
        const double padding=(.2+std::min(15.,.1*years*years/std::max(distance,.02)))*deg;
        const double cosine=(delta.x*center[0]+delta.y*center[1]+delta.z*center[2])/std::max(distance,1.e-12);
        status[i]=cosine>=std::cos(std::min(pi,radius+padding+motion)) ? 2 : 1;
    }
    return 0;
}
