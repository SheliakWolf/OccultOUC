// Search an angular cone for a small field. Stereographic coordinates preserve
// local shapes even at the rim; the reported WCS is refit in its own TAN plane.
namespace {
struct Stereo {
    double ra,dec,sd,cd;
    Stereo(double r,double d):ra(r),dec(d),sd(std::sin(d*rad)),cd(std::cos(d*rad)) {}
    Point project(const Star& star) const {
        double r=(star.ra-ra)*rad, d=star.dec*rad,c=std::cos(d),s=std::sin(d);
        double k=2*arc/(1+s*sd+c*cd*std::cos(r));
        return {k*c*std::sin(r),k*(s*cd-c*sd*std::cos(r))};
    }
    Star inverse(Point p) const {
        double x=p.real()/arc,y=p.imag()/arc,q=(x*x+y*y)/4;
        return {std::fmod(ra+std::atan2(x,cd*(1-q)-y*sd)/rad+360.,360.),
            std::asin(std::clamp((sd*(1-q)+y*cd)/(1+q),-1.,1.))/rad,0};
    }
};
struct Pattern { int a,b,c; double length,u,v,tolerance; };
constexpr int bins=160;
struct Patterns {
    std::vector<std::vector<Pattern>> table;
    explicit Patterns(const std::vector<Point>& p):table(bins*bins) {
        int n=std::min(9,int(p.size()));
        for(int c=0;c<n;c++) for(int a=0;a<n;a++) for(int b=a+1;b<n;b++) {
            if(a==c || b==c) continue;
            int i=a,j=b;
            double ab=std::abs(p[j]-p[i]),ac=std::abs(p[c]-p[i]),bc=std::abs(p[c]-p[j]);
            if(ab<12 || ab+2<std::max(ac,bc)) continue;
            if(ac>bc) {std::swap(i,j);std::swap(ac,bc);}
            Point shape=(p[c]-p[i])/(p[j]-p[i]);
            double u=shape.real(),v=std::abs(shape.imag()),tol=std::min(.055,2.1/ab+.001);
            if(u<0 || u>.501 || v<.055 || v>=1) continue;
            Pattern t{i,j,c,ab,u,v,tol};
            for(int x=std::max(0,int((u-tol)*bins));x<=std::min(bins-1,int((u+tol)*bins));x++)
                for(int y=std::max(0,int((v-tol)*bins));y<=std::min(bins-1,int((v+tol)*bins));y++)
                    table[x*bins+y].push_back(t);
        }
    }
};
struct Candidate {
    int votes=0;
    double rms=0,scale=0;
    Star center{};
    std::array<Point,3> fit{};
    std::vector<Match> matches;
};

struct RegionMatcher {
    const std::vector<Point>& pixels;
    const std::vector<Point>& sky;
    const Star* cat;
    const Stereo& proj;
    Grid grid;
    Patterns patterns;
    int w,h;
    double limit,low,high;
    Candidate best,other;
    RegionMatcher(const std::vector<Point>& p,const std::vector<Point>& s,const Star* c,const Stereo& st,
                  int width,int height,double radius,double lo,double hi):
        pixels(p),sky(s),cat(c),proj(st),grid(s,std::max(1.2,2.5*hi)),patterns(p),w(width),h(height),
        limit(2*arc*std::tan(radius*rad/2)),low(lo),high(hi) {}
    static bool better(const Candidate& a,const Candidate& b) {
        return a.votes>b.votes || (a.votes && a.votes==b.votes && a.rms/a.scale<b.rms/b.scale);
    }
    bool same(const Candidate& a,const Candidate& b) const {
        if(!a.votes || !b.votes) return false;
        double tol=4*std::max(a.scale,b.scale);
        return std::abs(proj.project(a.center)-proj.project(b.center))<tol &&
            std::abs(a.fit[0]-b.fit[0])*w<2*tol && std::abs(a.fit[1]-b.fit[1])*h<2*tol;
    }
    void rank(Candidate c) {
        if(same(c,best)) {if(better(c,best)) best=std::move(c);return;}
        if(same(c,other)) {
            if(better(c,other)) other=std::move(c);
            if(better(other,best)) std::swap(best,other);
            return;
        }
        if(better(c,best)) {other=std::move(best);best=std::move(c);}
        else if(better(c,other)) other=std::move(c);
    }
    void verify(const Pattern& t,int a,int b,int c,bool mirror) {
        auto orient=[mirror](Point p){return mirror?std::conj(p):p;};
        Point rot=(sky[b]-sky[a])/orient(pixels[t.b]-pixels[t.a]);
        double scale=std::abs(rot),tol=std::max(.65,1.7*scale);
        Point off=sky[a]-rot*orient(pixels[t.a]);
        if(std::norm(off)>limit*limit || std::abs(off+rot*orient(pixels[t.c])-sky[c])>tol) return;
        // Two stars not used to generate the triangle must independently agree.
        std::array<int,32> used{}; used[0]=a; used[1]=b; used[2]=c; int count=3;
        int n=std::min(32,int(pixels.size()));
        for(int i=0;i<n && count<5;i++) {
            if(i==t.a || i==t.b || i==t.c) continue;
            double d;
            int id=grid.nearest(off+rot*orient(pixels[i]),tol,d);
            if(id>=0 && std::find(used.begin(),used.begin()+count,id)==used.begin()+count) used[count++]=id;
        }
        if(count<5) return;
        Candidate f;
        // Recenter at the estimated field, then express the local catalog in TAN.
        f.center=proj.inverse(off);
        std::vector<Point> targets;
        for(int i=0;i<n;i++) {
            double d;
            int id=grid.nearest(off+rot*orient(pixels[i]),tol,d);
            if(id>=0) f.matches.push_back({i,id,d});
        }
        std::sort(f.matches.begin(),f.matches.end(),[](const Match& a,const Match& b){return a.d<b.d;});
        std::vector<Match> pairs;
        std::vector<int> ids;
        for(auto m:f.matches) {
            if(std::find(ids.begin(),ids.end(),m.cat)!=ids.end()) continue;
            ids.push_back(m.cat);
            pairs.push_back({m.row,int(targets.size()),m.d});
            targets.push_back(tangent(cat[m.cat],f.center.ra,f.center.dec));
        }
        if(pairs.size()<5 || !refine(pixels,targets,pairs,f.fit)) return;
        auto& mat=f.fit;
        double xx=std::norm(mat[0]), yy=std::norm(mat[1]);
        if(std::abs((mat[0]*std::conj(mat[1])).real())>.065*std::sqrt(xx*yy) || xx<.88*yy || yy<.88*xx) return;
        f.scale=std::sqrt(std::abs((mat[0]*std::conj(mat[1])).imag()));
        if(!(f.scale>=low && f.scale<=high)) return;
        double sum=0;
        for(auto m:pairs) {
            Point p=pixels[m.row];
            sum+=std::norm(p.real()*mat[0]+p.imag()*mat[1]+mat[2]-targets[m.cat]);
        }
        f.rms=std::sqrt(sum/pairs.size());
        if(f.rms>(pairs.size()==5?.58:.80)*f.scale) return;
        // The triangle only proposed a center. Enforce the cone boundary again
        // at the fitted reference pixel (inverse TAN about the proposal).
        double d=f.center.dec*rad,x=mat[2].real()/arc,y=mat[2].imag()/arc;
        double den=std::cos(d)-y*std::sin(d);
        Star atCenter{f.center.ra+std::atan2(x,den)/rad,std::atan2(std::sin(d)+y*std::cos(d),std::hypot(x,den))/rad,0};
        if(std::abs(proj.project(atCenter))>limit) return;
        if(pairs.size()<=6) {
            if(std::count_if(pairs.begin(),pairs.end(),[](Match m){return m.row<9;})<5) return;
            Point mean{};
            for(auto m:pairs) mean+=pixels[m.row];
            mean/=double(pairs.size());
            double xx=0,yy=0,xy=0;
            for(auto m:pairs) {auto p=pixels[m.row]-mean;xx+=p.real()*p.real();yy+=p.imag()*p.imag();xy+=p.real()*p.imag();}
            if(xx+yy<.005*pairs.size()*(double(w)*w+double(h)*h) || xx*yy-xy*xy<.014*(xx+yy)*(xx+yy)) return;
            // Predict each star from the others. Nearly collinear or weakly
            // constrained patterns can have a small in-sample affine residual.
            for(size_t k=0;k<pairs.size();k++) {
                auto omit=pairs; omit.erase(omit.begin()+k);
                std::array<Point,3> m;
                if(!refine(pixels,targets,omit,m)) return;
                Point p=pixels[pairs[k].row];
                if(std::abs(p.real()*m[0]+p.imag()*m[1]+m[2]-targets[pairs[k].cat])>1.65*f.scale) return;
            }
        }
        f.matches.clear();
        for(size_t k=0;k<pairs.size();k++) f.matches.push_back({pairs[k].row,ids[k],0});
        f.votes=int(pairs.size());rank(std::move(f));
    }
    void triangle(int a,int b,int c,double lo,double hi) {
        Point base=sky[b]-sky[a];
        double ab=std::norm(base),ac=std::norm(sky[c]-sky[a]),bc=std::norm(sky[c]-sky[b]);
        if(ab<ac || ab<bc || ab<1) return; // enumerate at the apex opposite the longest side
        if(ac>bc) {std::swap(a,b);base=-base;}
        Point shape=(sky[c]-sky[a])*std::conj(base)/ab;
        double u=shape.real(),v=std::abs(shape.imag());
        if(u<0 || u>.501 || v<.045 || v>=1) return;
        const auto& list=patterns.table[int(u*bins)*bins+int(v*bins)];
        if(list.empty()) return;
        double len=std::sqrt(ab);
        for(const auto& t:list) {
            double scl=len/t.length;
            if(scl<lo || scl>hi || std::abs(u-t.u)>t.tolerance || std::abs(v-t.v)>t.tolerance) continue;
            bool mirror=(shape.imag()<0)!=(((pixels[t.c]-pixels[t.a])/(pixels[t.b]-pixels[t.a])).imag()<0);
            verify(t,a,b,c,mirror);
            if(.5-u<t.tolerance) verify(t,b,a,c,!mirror);
        }
    }
    void layer(double lo,double hi) {
        // Bright anchors are selected locally, so a remote patch isn't eclipsed
        // by the brightest stars elsewhere in the ten-degree cone.
        double cell=std::max(8.,std::hypot(double(w),double(h))*std::sqrt(lo*hi)*.27);
        struct Cell {std::array<int,3> id{};int n=0;};
        std::unordered_map<uint64_t,Cell> cells;
        auto mag=[this](int i){return std::isfinite(cat[i].mag)?cat[i].mag:99.;};
        for(int i=0;i<int(sky.size());i++) {
            auto& c=cells[key(int(std::floor(sky[i].real()/cell)),int(std::floor(sky[i].imag()/cell)))];
            if(c.n<3) c.id[c.n++]=i;
            else {
                int k=0; for(int j=1;j<3;j++) if(mag(c.id[j])>mag(c.id[k])) k=j;
                if(mag(i)<mag(c.id[k])) c.id[k]=i;
            }
        }
        for(auto& kv:cells) {
            auto& c=kv.second;
            int x=int(std::floor(sky[c.id[0]].real()/cell)),y=int(std::floor(sky[c.id[0]].imag()/cell));
            std::array<int,75> local; int n=0;
            for(int j=y-2;j<=y+2;j++) for(int i=x-2;i<=x+2;i++) {
                auto it=cells.find(key(i,j));if(it==cells.end()) continue;
                for(int k=0;k<it->second.n;k++) local[n++]=it->second.id[k];
            }
            for(int k=0;k<c.n;k++) {
                int center=c.id[k];
                std::array<std::pair<double,int>,75> near;int m=0;
                for(int j=0;j<n;j++) if(local[j]!=center) near[m++]={std::norm(sky[local[j]]-sky[center]),local[j]};
                int count=std::min(11,m);
                if(count<m) std::nth_element(near.begin(),near.begin()+count,near.begin()+m);
                for(int i=0;i<count;i++) for(int j=0;j<i;j++)
                    triangle(near[i].second,near[j].second,center,lo,hi);
            }
        }
    }
};
}

extern "C" __declspec(dllexport) int solve_region(const double* xy,int n,const Star* cat,int m,int w,int h,
    double ra,double dec,double radius,double lo,double hi,double* center,double* mat,int* ids,double* rms) {
    if(n<5 || m<5 || !(lo>0 && hi>lo)) return 1;
    try {
        Stereo proj(ra,dec);std::vector<Point> sky(m),pixels(n);
        for(int i=0;i<m;i++) sky[i]=proj.project(cat[i]);
        for(int i=0;i<n;i++) pixels[i]={xy[2*i]-(w-1)*.5,xy[2*i+1]-(h-1)*.5};
        RegionMatcher search(pixels,sky,cat,proj,w,h,radius,lo,hi);
        double distortion=1+std::pow(std::tan(radius*rad/2),2);
        for(double edge=lo;edge<hi;edge*=2) search.layer(edge*.97,std::min(edge*2,hi)*distortion*1.03);
        const auto& f=search.best;
        if(f.votes<5) return 1;
        if(search.other.votes==f.votes) return 2;
        center[0]=f.center.ra;center[1]=f.center.dec;*rms=f.rms;
        for(int i=0;i<3;i++) {mat[2*i]=f.fit[i].real();mat[2*i+1]=f.fit[i].imag();}
        std::fill_n(ids,n,-1); for(auto m:f.matches) ids[m.row]=m.cat;
        // Identify additional measured stars once, after selecting the WCS.
        if(n>32) {
            std::vector<bool> used(m);
            for(auto p:f.matches) used[p.cat]=true;
            const double dec0=f.center.dec*rad;
            std::vector<Match> extra;
            for(int i=32;i<n;i++) {
                Point p=(pixels[i].real()*f.fit[0]+pixels[i].imag()*f.fit[1]+f.fit[2])/arc;
                double den=std::cos(dec0)-p.imag()*std::sin(dec0);
                Star pos{f.center.ra+std::atan2(p.real(),den)/rad,
                    std::atan2(std::sin(dec0)+p.imag()*std::cos(dec0),std::hypot(p.real(),den))/rad,0};
                double d;int j=search.grid.nearest(proj.project(pos),1.5*f.scale,d);
                if(j>=0 && !used[j]) extra.push_back({i,j,d});
            }
            std::sort(extra.begin(),extra.end(),[](Match a,Match b){return a.d<b.d;});
            for(auto p:extra) if(!used[p.cat]) {used[p.cat]=true;ids[p.row]=p.cat;}
        }
        return 0;
    } catch(...) {return -1;}
}
