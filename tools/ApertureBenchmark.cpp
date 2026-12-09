// x64 Native Tools: cl /O2 /EHsc /std:c++17 tools\ApertureBenchmark.cpp
// Arguments: absolute DLL path, optional --normal-only for pre-recommendation DLLs.
#include <windows.h>
#include <algorithm>
#include <array>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cwchar>
#include <vector>

template<class Operation>
bool time_kernel(const char* name, Operation measure, double limit) {
    constexpr int runs = 10000;
    std::array<double,runs> us;
    for (int i = -1000; i < runs; ++i) {
        const auto begin = std::chrono::steady_clock::now();
        if (measure() != 0) return false;
        const auto end = std::chrono::steady_clock::now();
        if (i >= 0) us[i] = std::chrono::duration<double,std::micro>(end-begin).count();
    }
    std::sort(us.begin(),us.end());
    std::printf("%s n=%d P50=%.3f us P95=%.3f us P99=%.3f us\n",
                name,runs,us[4999],us[9499],us[9899]);
    return us[9499] <= limit;
}

int wmain(int argc, wchar_t** argv) {
    const bool normal_only = argc == 3 && std::wcscmp(argv[2],L"--normal-only") == 0;
    if (argc != 2 && !normal_only) return 2;
    HMODULE dll = LoadLibraryW(argv[1]);
    if (!dll) return 2;
    using Scan = int (*)(const float*, int, int, double, double, const double*, int,
                         double, double, int, double*, double*);
    using Measure = int (*)(const float*, int, int, const double*, const double*, int,
                            double, double, double, double, double, int, double*, double*);
    auto scan = reinterpret_cast<Scan>(GetProcAddress(dll, "recommend_aperture"));
    auto measure = reinterpret_cast<Measure>(GetProcAddress(dll, "measure_target_frame_ex"));
    if (!measure || (!normal_only && !scan)) return 2;
    constexpr int width = 640, height = 480;
    const double xy[] = {261.86,182.21, 209.45,227.17, 303.80,197.77};
    std::vector<float> image(width * height);
    for (int j = 0; j < height; ++j)
        for (int i = 0; i < width; ++i) {
            double value = 300 + ((37*i+53*j)%23);
            for (int k = 0; k < 6; k += 2) {
                double dx = i-xy[k], dy = j-xy[k+1];
                value += 900*std::exp(-(dx*dx+dy*dy)/5);
            }
            image[j*width+i] = static_cast<float>(value);
        }
    const double radii[] = {3.75,4.375,5,5.625,6.25}, baseline[] = {14000,14000,14000};
    double values[3], common[3], snr[5], net[5];
    bool ok = time_kernel("fixed r=5, target+2 refs", [&] {
        return measure(image.data(),width,height,xy,baseline,3,0,0,5,1,65535,0,values,common);
    }, HUGE_VAL);
    if (ok && !normal_only)
        ok = time_kernel("single target, 5 radii", [&] {
            return scan(image.data(),width,height,xy[0],xy[1],radii,5,1,65535,0,snr,net);
        }, 100);
    FreeLibrary(dll);
    return ok ? 0 : 1;
}
