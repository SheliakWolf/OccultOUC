#include <charconv>
#include <cctype>
#include <cmath>
#include <cstring>
#include <cstdlib>
#include <locale.h>
#include <string>
#include <string_view>

// .NET Framework can round a decimal field one ULP differently when rebuilding
// MPCORB. Parse the on-disk orbital elements with correct binary64 rounding.
extern "C" __declspec(dllexport) int catalog_double(const char* field,double* out) {
    const char* end=field+std::strlen(field);
    if(field!=end && *field=='+') ++field;
    auto result=std::from_chars(field,end,*out);
    return result.ec==std::errc{} && result.ptr==end && std::isfinite(*out) ? 0 : -1;
}

namespace {
std::string_view trim(std::string_view s) {
    auto first=s.find_first_not_of(" \t\r\n\f\v");
    if(first==s.npos) return {};
    return s.substr(first,s.find_last_not_of(" \t\r\n\f\v")-first+1);
}
void quote(std::string& dst,std::string_view s) {
    constexpr char hex[]="0123456789abcdef";
    dst+='"';
    for(unsigned char c:s) {
        if(c=='"' || c=='\\') {dst+='\\';dst+=char(c);}
        else if(c<32) {dst+="\\u00";dst+=hex[c>>4];dst+=hex[c&15];}
        else if(c>127) dst+="\\ufffd";
        else dst+=char(c);
    }
    dst+='"';
}
void value(std::string& dst,std::string_view raw) {
    if(!raw.empty() && raw.front()=='\'') {
        std::string text;
        for(size_t i=1;i<raw.size();++i) {
            if(raw[i]=='\'') {
                if(i+1>=raw.size() || raw[i+1]!='\'') break;
                ++i;
            }
            text+=raw[i];
        }
        quote(dst,trim(text));return;
    }
    raw=trim(raw.substr(0,raw.find('/')));
    if(raw.empty()) {quote(dst,raw);return;}
    char token[81]{};std::memcpy(token,raw.data(),raw.size());
    for(size_t i=0;i<raw.size();++i) if(token[i]=='D') token[i]='E';
    const char* start=token+(!raw.empty() && token[0]=='+'),*end=token+raw.size();
    double num;
    auto parsed=std::from_chars(start,end,num);
    if(parsed.ec==std::errc::result_out_of_range && parsed.ptr==end) {
        static const auto locale=_create_locale(LC_NUMERIC,"C");
        num=_strtod_l(token,nullptr,locale);
    } else if(parsed.ec!=std::errc() || parsed.ptr!=end || (token[0]=='+' && *start=='-')) {
        quote(dst,raw);return;
    }
    if(!std::isfinite(num)) {dst+=std::isnan(num)?"NaN":(num<0?"-Infinity":"Infinity");return;}
    auto result=std::to_chars(token,token+sizeof(token),num);
    std::string_view repr(token,result.ptr-token);
    dst+=repr;
    if(repr.find_first_of(".eE")==repr.npos) dst+=".0";
}
}

// Each input record has 36 fixed-width FITS cards. JSON stays within a caller-
// owned, reusable buffer. The caller retains ownership of the buffered file.
extern "C" __declspec(dllexport) int fits_header_block(const char* block,char* buffer,int capacity,int* length) {
    try {
        std::string json="{";json.reserve(3000);
        bool end=false;
        for(int offset=0;offset<2880;offset+=80) {
            auto card=std::string_view(block+offset,80),key=trim(card.substr(0,8));
            if(key=="END") {end=true;break;}
            if(card.substr(8,2)!="= ") continue;
            if(json.size()>1) json+=',';
            quote(json,key);json+=':';value(json,trim(card.substr(10)));
        }
        json+='}';
        if(json.size()>size_t(capacity)) return -1;
        std::memcpy(buffer,json.data(),json.size());*length=int(json.size());return end?1:0;
    } catch(...) {return -1;}
}
