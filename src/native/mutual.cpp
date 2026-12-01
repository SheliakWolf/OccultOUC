#include <algorithm>
#include <cmath>
#include <vector>
#include <array>
#include <limits>

namespace {
double median(std::vector<double> v) {
    if(v.empty()) return 0;
    auto m=v.begin()+v.size()/2; std::nth_element(v.begin(),m,v.end());
    double r=*m; if(v.size()%2==0) r=(r+*std::max_element(v.begin(),m))/2; return r;
}
bool inverse(double a[3][3],double inv[3][3]) {
    double b[3][6]={}; for(int i=0;i<3;i++) {for(int j=0;j<3;j++) b[i][j]=a[i][j];b[i][i+3]=1;}
    for(int k=0;k<3;k++) {int p=k;for(int i=k+1;i<3;i++)if(std::abs(b[i][k])>std::abs(b[p][k]))p=i;
        if(std::abs(b[p][k])<1e-10)return false;
        for(int j=0;j<6;j++)std::swap(b[k][j],b[p][j]); double d=b[k][k];for(double& v:b[k])v/=d;
        for(int i=0;i<3;i++)if(i!=k){d=b[i][k];for(int j=0;j<6;j++)b[i][j]-=d*b[k][j];}}
    for(int i=0;i<3;i++)for(int j=0;j<3;j++)inv[i][j]=b[i][j+3];return true;
}
}

// Search is local to the user's mark. A saturated disk is allowed as a guide only.
extern "C" __declspec(dllexport) int mutual_centroid(const float* p,int w,int h,double px,double py,
    double r,int mask,double* xy) {
    if(!p || r<2 || r>100 || !std::isfinite(px) || !std::isfinite(py))return 0;
    double cx=px,cy=py;
    for(int it=0;it<3;it++) {
        std::vector<double> sky;
        int x0=std::max(0,(int)std::floor(cx-r)),x1=std::min(w-1,(int)std::ceil(cx+r));
        int y0=std::max(mask,(int)std::floor(cy-r)),y1=std::min(h-1,(int)std::ceil(cy+r));
        for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++) {
            double d=std::hypot(x-cx,y-cy);if(d>=.8*r && d<=r && std::isfinite(p[y*w+x]))sky.push_back(p[y*w+x]);}
        if(sky.size()<12)return 0;
        double bg=median(sky);for(double& v:sky)v=std::abs(v-bg);double sigma=std::max(.5,1.4826*median(sky));
        double sum=0,sx=0,sy=0;int n=0;
        for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)if(std::hypot(x-cx,y-cy)<.8*r) {
            double v=p[y*w+x]-bg-3*sigma;if(v>0 && std::isfinite(v)){sum+=v;sx+=v*x;sy+=v*y;n++;}}
        if(n<3 || sum<8*sigma*std::sqrt((double)n))return 0;
        cx=sx/sum;cy=sy/sum;
        if(std::hypot(cx-px,cy-py)>.6*r)return 0;
    }
    xy[0]=cx;xy[1]=cy;return 1;
}

// Initial acquisition when the user marked a later frame: match the guide's
// actual image patch, rather than assuming that its brightness identifies it.
extern "C" __declspec(dllexport) int mutual_acquire(const float* p,int w,int h,const float* patch,int side,
    double px,double py,int mask,double* xy) {
    if(side<5 || side>129 || !p || !patch)return 0;
    int radius=side/2,bx=0,by=0;double best=-1;
    auto score=[&](int x,int y) {
        if(x-radius<0 || y-radius<mask || x+radius>=w || y+radius>=h)return -1.0;
        double a=0,b=0,aa=0,bb=0,ab=0,n=0;
        for(int j=0;j<side;j+=2)for(int i=0;i<side;i+=2){double u=patch[j*side+i],v=p[(y-radius+j)*w+x-radius+i];a+=u;b+=v;aa+=u*u;bb+=v*v;ab+=u*v;n++;}
        double var=(aa-a*a/n)*(bb-b*b/n);return var>1? (ab-a*b/n)/std::sqrt(var):-1.0;
    };
    int cx=(int)std::round(px),cy=(int)std::round(py);
    for(int y=cy-64;y<=cy+64;y+=2)for(int x=cx-64;x<=cx+64;x+=2){double s=score(x,y);if(s>best){best=s;bx=x;by=y;}}
    int tx=bx,ty=by;for(int y=ty-2;y<=ty+2;y++)for(int x=tx-2;x<=tx+2;x++){double s=score(x,y);if(s>best){best=s;bx=x;by=y;}}
    double second=-1;for(int y=cy-64;y<=cy+64;y+=4)for(int x=cx-64;x<=cx+64;x+=4)if(std::hypot(x-bx,y-by)>std::max(5.0,radius*.8))second=std::max(second,score(x,y));
    if(best<.7 || best-second<.08)return 0;
    xy[0]=bx;xy[1]=by;return 1;
}

// One robust local background plane per aperture. Other marked objects are masked.
// out: flux, sigma, background at centre, residual sky sigma, accepted sky pixels.
extern "C" __declspec(dllexport) int mutual_aperture(const float* p,int w,int h,const double* marks,int n,
    int which,double gain,double saturation,int mask,double* out) {
    for(int i=0;i<5;i++)out[i]=std::numeric_limits<double>::quiet_NaN();
    if(!p || n<1 || which<0 || which>=n)return 4;
    double cx=marks[3*which],cy=marks[3*which+1],r=marks[3*which+2];
    if(r<2 || r>100 || !std::isfinite(cx) || !std::isfinite(cy))return 4;
    if(cx-r-.5<0 || cy-r-.5<mask || cx+r+.5>w-1 || cy+r+.5>h-1)return 4;
    std::vector<std::array<double,3>> sky;
    int x0=std::max(0,(int)std::floor(cx-3*r)),x1=std::min(w-1,(int)std::ceil(cx+3*r));
    int y0=std::max(mask,(int)std::floor(cy-3*r)),y1=std::min(h-1,(int)std::ceil(cy+3*r));
    for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++) {
        double dx=x-cx,dy=y-cy,d=std::hypot(dx,dy),v=p[y*w+x];
        if(d<1.8*r || d>3*r || !std::isfinite(v) || v>=saturation)continue;
        bool blocked=false;for(int j=0;j<n;j++)if(j!=which && std::hypot(x-marks[3*j],y-marks[3*j+1])<1.5*marks[3*j+2]){blocked=true;break;}
        if(!blocked)sky.push_back({dx,dy,v});
    }
    if(sky.size()<30)return 1;
    std::vector<char> keep(sky.size(),1);double coef[3]={},inv[3][3]={},sigma=0;int count=0;
    for(int it=0;it<4;it++) {
        double a[3][3]={},b[3]={};count=0;
        for(size_t k=0;k<sky.size();k++)if(keep[k]){double z[3]={1,sky[k][0],sky[k][1]};count++;
            for(int i=0;i<3;i++){b[i]+=z[i]*sky[k][2];for(int j=0;j<3;j++)a[i][j]+=z[i]*z[j];}}
        if(count<30 || !inverse(a,inv))return 1;
        for(int i=0;i<3;i++){coef[i]=0;for(int j=0;j<3;j++)coef[i]+=inv[i][j]*b[j];}
        std::vector<double> residual;for(size_t k=0;k<sky.size();k++)if(keep[k])residual.push_back(sky[k][2]-coef[0]-coef[1]*sky[k][0]-coef[2]*sky[k][1]);
        double m=median(residual);for(double& v:residual)v=std::abs(v-m);sigma=std::max(.5,1.4826*median(residual));
        if(it<3)for(size_t k=0;k<sky.size();k++)keep[k]=std::abs(sky[k][2]-coef[0]-coef[1]*sky[k][0]-coef[2]*sky[k][1]-m)<=3.5*sigma;
    }
    double flux=0,w2=0,z[3]={},source=0;int flag=0;
    for(int y=(int)std::floor(cy-r-.5);y<=std::ceil(cy+r+.5);y++)for(int x=(int)std::floor(cx-r-.5);x<=std::ceil(cx+r+.5);x++) {
        double d=std::hypot(x-cx,y-cy),wt=0;
        if(d>r+.71)continue;if(d<r-.71)wt=1;
        else {for(int sy=0;sy<4;sy++)for(int sx=0;sx<4;sx++)if(std::hypot(x+(sx+.5)/4-.5-cx,y+(sy+.5)/4-.5-cy)<r)wt+=1.0/16;}
        if(!wt)continue;double v=p[y*w+x];if(!std::isfinite(v))return 3;if(v>=saturation)flag=2;
        double dx=x-cx,dy=y-cy,net=v-coef[0]-coef[1]*dx-coef[2]*dy;
        flux+=wt*net;w2+=wt*wt;z[0]+=wt;z[1]+=wt*dx;z[2]+=wt*dy;source+=wt*wt*std::max(0.0,net);
    }
    double skyvar=0;for(int i=0;i<3;i++)for(int j=0;j<3;j++)skyvar+=z[i]*inv[i][j]*z[j];
    // 1.2 inflation accommodates clipping; curvature/systematic scattered light is not included.
    out[0]=flux;out[1]=std::sqrt(sigma*sigma*(w2+1.2*skyvar)+(gain>0?source/gain:0));
    out[2]=coef[0];out[3]=sigma;out[4]=count;return flag;
}
