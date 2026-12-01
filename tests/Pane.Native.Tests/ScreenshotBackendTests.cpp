#include "../../src/Pane.Native/ScreenshotBackend.h"

// 用调用顺序区分直接 GDI 和先尝试 WGC 再回退，两者的返回码相同。
constexpr bool route(unsigned long build, bool wgcWorks, bool gdiWorks, int expected, int order) {
    int calls=0;
    int backend=captureForBuild(build,[&]{ calls=calls*10+1; return wgcWorks; },
        [&]{ calls=calls*10+2; return gdiWorks; });
    return backend==expected && calls==order;
}

static_assert(route(0,true,true,2,2));
static_assert(route(19041,true,true,2,2));
static_assert(route(19045,true,false,0,2));
static_assert(route(21999,true,true,2,2));
static_assert(route(22000,true,false,1,1));
static_assert(route(22000,false,true,2,12));
static_assert(route(26300,false,false,0,12));
