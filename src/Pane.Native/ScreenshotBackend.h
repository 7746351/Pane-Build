#pragma once

// 旧版桌面跳过整个 WGC 会话。返回码与托管端的后端记录一致。
template<class Wgc, class Gdi>
constexpr int captureForBuild(unsigned long build, Wgc wgc, Gdi gdi) {
    if (build >= 22000 && wgc()) return 1;
    return gdi() ? 2 : 0;
}
