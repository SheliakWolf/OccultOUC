#include <random>

#include <numeric>
#include <algorithm>
#include <cmath>
#include <limits>
#include <vector>

// Penalised constant-mean segmentation (PELT, Killick et al. 2012).
// The caller bounds blocks to 8192 samples: memory and worst-case work remain
// bounded even on an entirely flat light curve, where few candidates prune.
extern "C" __declspec(dllexport) int segment_flux(const double* y,int n,double sigma,
    double penalty,int* ends) noexcept {
    if(n<1 || n>8192 || !(sigma>0)) return -1;
    try {
        std::vector<double> sum(n+1),sq(n+1),cost(n+1);
        std::vector<int> prev(n+1),active; active.reserve(n+1); active.push_back(0);
        for(int i=0;i<n;++i) {
            if(!std::isfinite(y[i])) return -1;
            const double v=(y[i]-y[0])/sigma;
            sum[i+1]=sum[i]+v; sq[i+1]=sq[i]+v*v;
        }
        auto loss=[&](int a,int b) { const double s=sum[b]-sum[a];
            return std::max(0.,sq[b]-sq[a]-s*s/(b-a)); };
        cost[0]=-penalty;
        for(int t=1;t<=n;++t) {
            double best=std::numeric_limits<double>::infinity(); int from=0;
            for(int a:active) { const double c=cost[a]+loss(a,t)+penalty;
                if(c<best) {best=c;from=a;} }
            cost[t]=best;prev[t]=from;
            size_t kept=0;
            for(int a:active) if(cost[a]+loss(a,t)<=best+1.e-9) active[kept++]=a;
            active.resize(kept);active.push_back(t);
        }
        int count=0;
        for(int t=n;t>0;t=prev[t]) ends[count++]=t;
        std::reverse(ends,ends+count);
        return count;
    } catch(...) { return -1; }
}

// Fit a finite-exposure box model while profiling out the two flux levels.
// Reuse one exposure-fraction vector for the whole search grid.
extern "C" __declspec(dllexport) int fit_contacts(const double* time,const double* exposure,
    const double* observed,size_t n,double duration,double cadence,double* result) noexcept {
    if(!n || !(duration>0 && cadence>0)) return 0;
    try {
        std::vector<double> fractions(n);
        double mean=0;
        for(size_t i=0;i<n;++i) mean+=observed[i];
        mean/=n;
        double start=0.,end=duration,step=1.5*cadence,depth=0.;
        bool edges=false;
        for(int pass=0;pass<4;++pass) {
            double best=std::numeric_limits<double>::infinity();
            double best_start=start,best_end=end;
            for(int j=-8;j<=8;++j) for(int k=-8;k<=8;++k) {
                const double a=start+step*(k/8.), b=end+step*(j/8.);
                if(b<=a) continue;
                double sum=0.;
                for(size_t i=0;i<n;++i) {
                    const double half=.5*exposure[i];
                    double overlap=std::min(time[i]+half,b)-std::max(time[i]-half,a);
                    fractions[i]=std::clamp(overlap/exposure[i],0.,1.);
                    sum+=fractions[i];
                }
                const double level=sum/n;
                double covariance=0., variance=0.;
                for(size_t i=0;i<n;++i) {
                    const double centered=fractions[i]-level;
                    covariance+=centered*(observed[i]-mean);
                    variance+=centered*centered;
                }
                const double drop=-covariance/std::max(variance,1.e-12);
                const double base=mean+drop*level;
                if(base<=0. || drop<=0.) continue;
                double loss=0.;
                for(size_t i=0;i<n;++i) {
                    double residual=base-drop*fractions[i]-observed[i];
                    loss+=residual*residual;
                }
                if(loss<best) {
                    best=loss; best_start=a; best_end=b; depth=drop/base;
                    bool left=false,right=false;
                    for(size_t i=0;i<n;++i) if(fractions[i]>.001 && fractions[i]<.999) {
                        left |= time[i] < .5*(a+b);
                        right |= time[i] > .5*(a+b);
                    }
                    edges=left && right;
                }
            }
            if(!std::isfinite(best)) return 0;
            start=best_start; end=best_end; step/=6.;
        }
        result[0]=start; result[1]=end; result[2]=depth;
        return edges ? 1 : 0;
    } catch(...) { return -1; }
}

namespace {
// Acklam's inverse standard-normal approximation (absolute tail CDF
// error below 1e-8). Used to randomize an empirical rank within its bin.
double normal_quantile(double u) {
    if(u<.02425||u>1-.02425){
        double t=std::sqrt(-2*std::log(u<.5?u:1-u));
        double q=(((((-.007784894002430293*t-.3223964580411365)*t-2.400758277161838)*t-2.549732539343734)*t+4.374664141464968)*t+2.938163982698783)/
            ((((.007784695709041462*t+.3224671290700398)*t+2.445134137142996)*t+3.754408661907416)*t+1);
        return u<.5?q:-q;
    }
    double t=u-.5,v=t*t;
    return (((((-39.69683028665376*v+220.9460984245205)*v-275.9285104469687)*v+138.3577518672690)*v-30.66479806614716)*v+2.506628277459239)*t/
        (((((-54.47609879822406*v+161.5858368580409)*v-155.6989798598866)*v+66.80131188771972)*v-13.28068155288572)*v+1);
}
class ResidualSampler {
    const std::vector<double>& values;
    std::vector<int> rank;
    double count,bandwidth,normalization,sd;
    bool normal;
    std::uniform_real_distribution<double> uniform{1e-10,1-1e-10};
public:
    ResidualSampler(const std::vector<double>& z,const unsigned char* use):values(z),rank(z.size()){
        std::vector<double> sorted;
        for(size_t i=0;i<z.size();i++)if(use[i])sorted.push_back(z[i]);
        std::sort(sorted.begin(),sorted.end());count=double(sorted.size());
        bandwidth=1.06*std::pow(count,-.2);normalization=std::sqrt(1+bandwidth*bandwidth);
        double center=std::accumulate(sorted.begin(),sorted.end(),0.)/count,var=0;
        for(double v:sorted)var+=(v-center)*(v-center)/count;
        double iqr=sorted[size_t(.75*count)]-sorted[size_t(.25*count)];
        double width=sorted[size_t(.95*count)]-sorted[size_t(.05*count)];
        normal=iqr>0 && std::abs(width/iqr-2.439)<8/std::sqrt(count);
        sd=std::abs(iqr/1.349-1)<3/std::sqrt(count)?1:std::sqrt(var);
        if(normal)for(size_t i=0;i<z.size();i++)rank[i]=int(std::lower_bound(sorted.begin(),sorted.end(),z[i])-sorted.begin());
    }
    double draw(int src,int innovation,std::mt19937& rng) {
        // Sample inside the observed rank bin when the residuals' central
        // quantiles agree with Gaussian measurement noise. Otherwise smooth
        // using a second independent empirical block.
        return normal?sd*normal_quantile((rank[src]+uniform(rng))/count):
            (values[src]+bandwidth*values[innovation])/normalization;
    }
};
int correlation_block(const std::vector<double>& z,const unsigned char* use) {
    double sum=0; int count=0;
    for(size_t i=0;i<z.size();++i) if(!use||use[i]) {sum+=z[i];++count;}
    if(count<24) return 0;
    const double mean=sum/count;
    for(int lag=1;lag<=16;++lag) {
        double cov=0,var=0;int pairs=0,run=0;
        for(int i=0;i<(int)z.size();++i) {
            run=(!use||use[i])?run+1:0;
            if(run<=lag)continue;
            cov+=(z[i]-mean)*(z[i-lag]-mean);var+=(z[i-lag]-mean)*(z[i-lag]-mean);++pairs;
        }
        if(pairs<8 || cov<=.2*var) return lag;
    }
    return 16;
}
}
// One continuous, homogeneous segment per call. The caller combines draw maxima
// across segments before testing any individual candidate in the observation.
extern "C" __declspec(dllexport) int ste_search(const double* y,const double* err,const unsigned char* use,
    int n,int seed,int simulations,double* maxima,double* scores) noexcept {
    try {
        std::vector<double> z(n),weights(n),prefix(n+1),weighted(n+1);
        double sum=0,total=0;
        for(int i=0;i<n;i++) {weights[i]=1/(err[i]*err[i]);if(use[i]){sum+=weights[i]*y[i];total+=weights[i];}prefix[i+1]=prefix[i]+weights[i];}
        if(total<=0)return 0;
        for(int i=0;i<n;i++)z[i]=(y[i]-sum/total)/err[i];
        int block=correlation_block(z,use);if(!block)return 0;
        std::vector<int> starts;
        for(int i=0,run=0;i<n;i++){run=use[i]?run+1:0;if(run>=block)starts.push_back(i-block+1);}
        if(starts.size()<8)return 0;
        std::mt19937 rng(seed);std::uniform_int_distribution<int> pick(0,(int)starts.size()-1);
        ResidualSampler sampler(z,use);
        for(int draw=-1;draw<simulations;++draw) {
            int src=0,innovation=0;
            for(int i=0;i<n;i++) {
                if(draw>=0 && i%block==0){src=starts[pick(rng)];innovation=starts[pick(rng)];}
                double sample=0;
                if(draw>=0)sample=sampler.draw(src++,innovation++,rng);
                weighted[i+1]=weighted[i]+(draw<0?y[i]*weights[i]:sample/err[i]);
            }
            double best=0,mean=weighted[n]/prefix[n];
            for(int i=0;i<n;i++)for(int k=1;k<=5 && i+k<=n;k++){
                const double w=prefix[i+k]-prefix[i],loss=std::max(0.,mean*w-weighted[i+k]+weighted[i]);
                const double score=loss*loss/(w*(1-w/prefix[n]));
                if(draw<0)scores[i*5+k-1]=score;else best=std::max(best,score);
            }
            if(draw>=0)maxima[draw]=std::max(maxima[draw],best);
        }
        return block;
    }catch(...){return -1;}
}

namespace {
double fraction(double t,double ex,double d,double r) {
    return std::clamp((std::min(t+ex/2,r)-std::max(t-ex/2,d))/ex,0.,1.);
}
// Alternate weighted linear level fitting with bounded edge profiling. Only
// exposures intersecting a contact bracket vary during its coordinate search.
bool profile(const double* t,const double* ex,const double* y,const double* err,int n,
             const double* bounds,double& d,double& r,double& base,double& depth) {
    for(int pass=0;pass<4;pass++) {
        double w=0,h=0,hh=0,v=0,hv=0;
        for(int i=0;i<n;i++){double f=fraction(t[i],ex[i],d,r),a=1/(err[i]*err[i]);
            w+=a;h+=a*f;hh+=a*f*f;v+=a*y[i];hv+=a*f*y[i];}
        if(w*hh<=h*h)return false;
        depth=(h*v-w*hv)/(w*hh-h*h);base=(v+depth*h)/w;if(depth<=0||base<=0)return false;
        for(int side=0;side<2;side++) {
            double lo=bounds[side*2],hi=bounds[side*2+1],best=1e300,first=lo,last=lo;
            int begin=int(std::lower_bound(t,t+n,lo-ex[0])-t),end=int(std::upper_bound(t,t+n,hi+ex[0])-t);
            // The profile is quadratic between successive shutter edges.
            // Evaluate its analytic minimum on each interval.
            double lower=lo;
            while(lower<hi) {
                double upper=hi;
                for(int i=begin;i<end;i++)for(double boundary:{t[i]-ex[i]/2,t[i]+ex[i]/2})
                    if(boundary>lower)upper=std::min(upper,boundary);
                double mid=(lower+upper)/2,num=0,den=0;
                for(int i=begin;i<end;i++) {
                    if(std::abs(mid-t[i])>=ex[i]/2)continue;
                    double f=fraction(t[i],ex[i],side?d:mid,side?mid:r);
                    double slope=(side?-depth:depth)/ex[i],w=1/(err[i]*err[i]);
                    num+=w*slope*(base-depth*f-y[i]);den+=w*slope*slope;
                }
                double edge=den>0?std::clamp(mid-num/den,lower,upper):mid,loss=0;
                for(int i=begin;i<end;i++) {
                    double f=fraction(t[i],ex[i],side?d:edge,side?edge:r);
                    double residual=(base-depth*f-y[i])/err[i];loss+=residual*residual;
                }
                if(loss<best-1e-10){first=den?edge:lower;last=den?edge:upper;best=loss;}
                else if(std::abs(loss-best)<1e-10)last=den?edge:upper;
                lower=upper;
            }
            (side?r:d)=(first+last)/2;
        }
    }
    return d<r;
}
}
extern "C" __declspec(dllexport) int contact_interval(const double* t,const double* ex,const double* y,
    const double* err,int n,const double* bounds,int seed,double* out) noexcept {
    try {
        double d=(bounds[0]+bounds[1])/2,r=(bounds[2]+bounds[3])/2,base=0,depth=0;
        if(!profile(t,ex,y,err,n,bounds,d,r,base,depth))return 0;
        std::vector<double> residual(n),model(n),sample(n),ds,rs;
        bool left=false,right=false;
        for(int i=0;i<n;i++) {
            double h=fraction(t[i],ex[i],d,r);
            if(h>.001&&h<.999){left|=t[i]<(d+r)/2;right|=t[i]>(d+r)/2;}
            model[i]=base-depth*h;residual[i]=(y[i]-model[i])/err[i];
        }
        // Partial exposures determine individual contacts and have near-unit
        // leverage. Their fitted residuals cannot estimate the noise distribution.
        std::vector<unsigned char> usable(n,1);
        for(int i=0;i<n;i++){double h=fraction(t[i],ex[i],d,r);if(h>0&&h<1)usable[i]=0;}
        int block=correlation_block(residual,usable.data());if(!block||!left||!right)return 0;
        std::vector<int> origins;
        for(int i=0,run=0;i<n;i++){run=usable[i]?run+1:0;if(run>=block)origins.push_back(i-block+1);}
        if(origins.size()<8)return 0;
        std::mt19937 rng(seed);std::uniform_int_distribution<int> pick(0,(int)origins.size()-1);
        ResidualSampler sampler(residual,usable.data());
        for(int j=0;j<999;j++){
            for(int i=0,src=0,second=0;i<n;i++){
                if(i%block==0){src=origins[pick(rng)];second=origins[pick(rng)];}
                sample[i]=model[i]+err[i]*sampler.draw(src++,second++,rng);
            }
            double a=d,b=r,B=base,A=depth;
            if(profile(t,ex,sample.data(),err,n,bounds,a,b,B,A)){ds.push_back(a);rs.push_back(b);}
        }
        if(ds.size()<950)return 0;
        std::sort(ds.begin(),ds.end());std::sort(rs.begin(),rs.end());
        int lo=int(.025*(ds.size()-1)),hi=int(std::ceil(.975*(ds.size()-1)));
        out[0]=d;out[1]=r;out[2]=depth/base;out[3]=std::max(bounds[0],ds[lo]);out[4]=std::min(bounds[1],ds[hi]);out[5]=std::max(bounds[2],rs[lo]);out[6]=std::min(bounds[3],rs[hi]);
        return 1;
    }catch(...){return -1;}
}
namespace {
bool profile_steps(const double* t,const double* ex,const double* y,const double* err,int n,const double* bounds,
    bool nested,double* edges,double* depths,double& level,std::vector<double>& adjusted) {
    for(int pass=0;pass<4;pass++)for(int s=0;s<2;s++){
        int other=1-s,r=nested?3-s:2+s,other_r=nested?3-other:2+other;
        for(int i=0;i<n;i++)adjusted[i]=y[i]+depths[other]*fraction(t[i],ex[i],edges[other],edges[other_r]);
        double pair[]={bounds[2*s],bounds[2*s+1],bounds[2*r],bounds[2*r+1]};
        if(!profile(t,ex,adjusted.data(),err,n,pair,edges[s],edges[r],level,depths[s]))return false;
    }
    return edges[0]<edges[1]&&edges[1]<edges[2]&&edges[2]<edges[3];
}
}
extern "C" __declspec(dllexport) int step_intervals(const double* t,const double* ex,const double* y,const double* err,
    int n,const double* bounds,int nested,int seed,double* result) noexcept {
    try {
        if(n<24)return 0;
        double edges[4],level=*std::max_element(y,y+n),depths[2]={level*result[4],level*result[5]};
        for(int j=0;j<4;j++)edges[j]=result[j];
        std::vector<double> adjusted(n),model(n),z(n),sample(n),draws[4];
        if(!profile_steps(t,ex,y,err,n,bounds,nested!=0,edges,depths,level,adjusted))return 0;
        std::vector<unsigned char> usable(n,1);bool identified[4]{};
        for(int i=0;i<n;i++){
            model[i]=level;
            for(int j=0;j<2;j++)model[i]-=depths[j]*fraction(t[i],ex[i],edges[j],edges[nested?3-j:2+j]);
            z[i]=(y[i]-model[i])/err[i];
            for(int j=0;j<4;j++)if(std::abs(t[i]-edges[j])<.499*ex[i]){identified[j]=true;usable[i]=0;}
        }
        std::copy_n(edges,4,result);result[4]=depths[0]/level;result[5]=depths[1]/level;
        int block=correlation_block(z,usable.data());
        if(!block||!std::all_of(identified,identified+4,[](bool v){return v;}))return 1;
        std::vector<int> origins;
        for(int i=0,run=0;i<n;i++){run=usable[i]?run+1:0;if(run>=block)origins.push_back(i-block+1);}
        if(origins.size()<8)return 1;
        ResidualSampler sampler(z,usable.data());std::mt19937 rng(seed);std::uniform_int_distribution<int> pick(0,(int)origins.size()-1);
        for(int j=0;j<999;j++){
            for(int i=0,src=0,aux=0;i<n;i++){
                if(i%block==0){src=origins[pick(rng)];aux=origins[pick(rng)];}
                sample[i]=model[i]+err[i]*sampler.draw(src++,aux++,rng);
            }
            double e[4],d[]={depths[0],depths[1]},base=level;std::copy_n(edges,4,e);
            if(profile_steps(t,ex,sample.data(),err,n,bounds,nested!=0,e,d,base,adjusted))
                for(int k=0;k<4;k++)draws[k].push_back(e[k]);
        }
        if(draws[0].size()<950)return 1;
        for(int j=0;j<4;j++){auto& a=draws[j];std::sort(a.begin(),a.end());result[6+2*j]=a[size_t(.025*(a.size()-1))];
            result[7+2*j]=a[size_t(std::ceil(.975*(a.size()-1)))];}
        return 2;
    }catch(...){return -1;}
}


// Monochromatic point-source straight-edge intensity. Tabulate C,S on a bounded
// grid by Gauss-Legendre quadrature. Local Floater-Hormann rational interpolation
// (degree 5, eight nodes) avoids a large oscillatory table or per-frame quadrature.
namespace {
constexpr double fpi=3.1415926535897932384626433832795;
struct CS {double c,s;};
struct FresnelGrid {
    static constexpr int resolution=512, last=12*resolution;
    CS v[last+1]{};
    FresnelGrid(){
        constexpr double nodes[]={.1834346424956498,.5255324099163290,.7966664774136267,.9602898564975363};
        constexpr double weights[]={.3626837833783620,.3137066458778873,.2223810344533745,.1012285362903763};
        for(int i=1;i<=last;i++){
            CS step{};
            for(int k=0;k<4;k++)for(int sign:{-1,1}){
                double x=(i-.5+sign*.5*nodes[k])/resolution, phase=fpi*x*x/2;
                step.c+=weights[k]*std::cos(phase)/(2*resolution);
                step.s+=weights[k]*std::sin(phase)/(2*resolution);
            }
            v[i]={v[i-1].c+step.c,v[i-1].s+step.s};
        }
    }
};
CS fresnel(double w){
    static const FresnelGrid grid;
    double x=std::abs(w); CS out{};
    if(x<=12){
        double u=x*FresnelGrid::resolution;int first=std::clamp(int(u)-3,0,FresnelGrid::last-7);
        // Alternating sums of binomial(5,k) on the three overlapping stencils.
        constexpr double weights[]={1,-6,16,-25,25,-16,6,-1};
        double den=0;
        for(int k=0;k<8;k++){
            double d=u-(first+k);
            if(std::abs(d)<1e-13){out=grid.v[first+k];den=1;break;}
            double a=weights[k]/d;den+=a;out.c+=a*grid.v[first+k].c;out.s+=a*grid.v[first+k].s;
        }
        out.c/=den;out.s/=den;
    }else{
        double z=1/(fpi*x*x),z2=z*z;
        double f=(1+z2*(-3+z2*(105-10395*z2)))/(fpi*x);
        double g=z*(1+z2*(-15+z2*(945-135135*z2)))/(fpi*x);
        double phase=fpi*x*x/2;
        out={.5+f*std::sin(phase)-g*std::cos(phase),.5-f*std::cos(phase)-g*std::sin(phase)};
    }
    return w<0?CS{-out.c,-out.s}:out;
}
// Antiderivative of I(w) = ((1/2+C)^2+(1/2+S)^2)/2.
double primitive(double w){
    auto cs=fresnel(w);
    double a=.5+cs.c,b=.5+cs.s,phase=fpi*w*w/2;
    return w*(a*a+b*b)/2-(a*std::sin(phase)-b*std::cos(phase))/fpi;
}
double blade(double u,double exposure,bool wave){
    if(!wave)return std::clamp(.5+u/exposure,0.,1.);
    return (primitive(u+exposure/2)-primitive(u-exposure/2))/exposure;
}
struct EdgeFit {double chi=std::numeric_limits<double>::infinity(),offset=0,base=0,amp=0;};
EdgeFit fit_edge(const double* t,const double* ex,const double* flux,const double* noise,int n,
                 double direction,double scale,double search,bool wave,double* model){
    EdgeFit best;double center=0,step=search/12;
    for(int pass=0;pass<3;pass++){
        int extent=pass==0?12:4;
        for(int j=-extent;j<=extent;j++){
            double off=center+j*step,sw=0,sx=0,sy=0,sxx=0,sxy=0;
            for(int i=0;i<n;i++){
                double x=blade(direction*(t[i]-off)/scale,ex[i]/scale,wave);
                model[i]=x;double wt=1/(noise[i]*noise[i]);
                sw+=wt;sx+=wt*x;sy+=wt*flux[i];sxx+=wt*x*x;sxy+=wt*x*flux[i];
            }
            double det=sw*sxx-sx*sx;if(!(det>0))continue;
            double amp=(sw*sxy-sx*sy)/det,base=(sy-amp*sx)/sw,chi=0;
            if(!(amp>0))continue;
            for(int i=0;i<n;i++){double r=(flux[i]-base-amp*model[i])/noise[i];chi+=r*r;}
            if(chi<best.chi)best={chi,off,base,amp};
        }
        center=best.offset;step/=4;
    }
    return best;
}
}
extern "C" __declspec(dllexport) void fresnel_cs(double w,double* out) noexcept {
    auto cs=fresnel(w);out[0]=cs.c;out[1]=cs.s;
}
// t is relative to one contact; fits share identical samples, weights and
// three free parameters (contact, bright and dark levels), so delta BIC = delta chi2.
extern "C" __declspec(dllexport) int fit_diffraction_edge(const double* t,const double* ex,const double* flux,
    const double* noise,int n,int sign,double scale,double search,double* out,double* wave,double* box) noexcept{
    if(n<8||n>512||(sign!=1&&sign!=-1)||!(scale>0&&search>0))return -1;
    int before=0,after=0;
    for(int i=0;i<n;i++){
        if(!std::isfinite(t[i])||!std::isfinite(flux[i])||!(ex[i]>0&&noise[i]>0))return -1;
        before+=t[i]<0;after+=t[i]>0;
    }
    if(before<3||after<3)return -1;
    auto a=fit_edge(t,ex,flux,noise,n,sign,scale,search,true,wave);
    auto b=fit_edge(t,ex,flux,noise,n,sign,scale,search,false,box);
    if(!std::isfinite(a.chi)||!std::isfinite(b.chi))return -1;
    out[0]=a.offset;out[1]=b.offset;out[2]=a.chi;out[3]=b.chi;
    for(int i=0;i<n;i++){
        wave[i]=a.base+a.amp*blade(sign*(t[i]-a.offset)/scale,ex[i]/scale,true);
        box[i]=b.base+b.amp*blade(sign*(t[i]-b.offset)/scale,ex[i]/scale,false);
    }
    out[4]=sizeof(FresnelGrid)+3*sizeof(EdgeFit);return 0;
}
