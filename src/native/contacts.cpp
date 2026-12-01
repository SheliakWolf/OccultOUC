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
