#pragma once
#include <dxgi1_2.h>
#include <algorithm>
#include <cstring>

namespace pane::longshot {
// acquire 成功即拥有一帧。仅在有桌面更新时才允许调用 copy，所有成功获取的帧都必须归还。
template<class Clock, class Acquire, class Release, class Copy>
HRESULT readPresentedFrame(bool first, DWORD budget, Clock now, Acquire acquire, Release release, Copy copy) {
    const auto deadline=now()+budget;
    DWORD remaining=first?budget:0;
    for (;;) {
        DXGI_OUTDUPL_FRAME_INFO info{};
        auto hr=acquire(remaining,info);
        if (hr==DXGI_ERROR_WAIT_TIMEOUT) return first?hr:S_FALSE;
        if (FAILED(hr)) return hr;
        {
            struct Guard { Release& done; ~Guard(){ done(); } } guard{release};
            if (info.LastPresentTime.QuadPart) return copy(info);
        }
        if (!first) return S_FALSE;
        const auto current=now();
        if (current>=deadline) return DXGI_ERROR_WAIT_TIMEOUT;
        remaining=static_cast<DWORD>(deadline-current);
    }
}

// PrintWindow 可能返回 TRUE 却只留下原来的 DIB，检测范围必须与将要写入长图的选区一致。
template<class Print>
bool readPrintedArea(BYTE* source,size_t pitch,BYTE* dest,size_t rowBytes,int height,Print print) {
    for (int y=0;y<height;++y) memset(source+y*pitch,0,rowBytes);
    if (!print()) return false;
    for (int y=0;y<height;++y) memcpy(dest+y*rowBytes,source+y*pitch,rowBytes);
    return std::any_of(dest,dest+rowBytes*height,[](BYTE v){return v!=0;});
}
}
