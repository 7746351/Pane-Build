#pragma once
#include <array>
#include <algorithm>
#include <vector>

#pragma optimize("gt",on)
namespace pane_record {
// 先按 RGB 高五位统计颜色，再沿跨度最大的通道按像素数中位数切分。
// 桶内用原始八位值的加权平均，平坦背景、纯色图标仍保留准确颜色。
class GifPalette {
    struct Bin { unsigned n=0,b=0,g=0,r=0; };
    struct Box { int first,last,axis,range; unsigned weight; };
    std::vector<Bin> bins=std::vector<Bin>(32768);
    std::vector<WORD> used;
    std::array<BYTE,32768> index{};
    std::vector<Box> boxes;
    static WORD id(const BYTE* p) {return WORD((p[0]>>3)|((p[1]>>3)<<5)|((p[2]>>3)<<10));}
    static int channel(WORD id,int axis) {return (id>>(axis*5))&31;}
    Box measure(int first,int last) {
        int low[]={31,31,31},high[]={0,0,0};
        unsigned weight=0;
        for(int i=first;i<last;i++) {
            auto color=used[i];
            weight+=bins[color].n;
            for(int c=0;c<3;c++) {
                int v=channel(color,c);low[c]=std::min(low[c],v);high[c]=std::max(high[c],v);
            }
        }
        Box box{first,last,0,0,weight};
        for(int c=0;c<3;c++) {
            int range=high[c]-low[c];
            if(range>box.range) {box.axis=c;box.range=range;}
        }
        return box;
    }
    void split() {
        while(boxes.size()<255) {
            auto score=[](const Box& b){return uint64_t(b.range)*b.weight;};
            auto it=std::max_element(boxes.begin(),boxes.end(),[&](auto& a,auto& b){return score(a)<score(b);});
            if(!it->range) break;
            Box box=*it;
            std::array<unsigned,32> counts{};
            for(int i=box.first;i<box.last;i++) counts[channel(used[i],box.axis)]+=bins[used[i]].n;
            unsigned sum=0,best=UINT_MAX;
            int cut=0;
            for(int v=0;v<31;v++) {
                sum+=counts[v];
                if(!sum || sum==box.weight) continue;
                unsigned imbalance=unsigned(std::abs(int64_t(sum)*2-box.weight));
                if(imbalance<best) {best=imbalance;cut=v;}
            }
            auto boundary=std::partition(used.begin()+box.first,used.begin()+box.last,
                [&](WORD color){return channel(color,box.axis)<=cut;});
            int middle=static_cast<int>(boundary-used.begin());
            *it=measure(box.first,middle);
            boxes.push_back(measure(middle,box.last));
        }
    }
public:
    UINT quantize(const BYTE* pixels,size_t count,const BYTE* previous,BYTE* indices,WICColor* colors) {
        for(auto color:used) bins[color]={};
        used.clear(); boxes.clear();
        for(size_t i=0;i<count;i++) {
            auto p=pixels+i*4;
            auto color=id(p);
            auto& bin=bins[color];
            if(bin.n++==0) used.push_back(color);
            bin.b+=p[0];bin.g+=p[1];bin.r+=p[2];
        }
        boxes.push_back(measure(0,static_cast<int>(used.size())));
        split();
        for(size_t i=0;i<boxes.size();i++) {
            auto& box=boxes[i];
            unsigned r=0,g=0,b=0;
            for(int j=box.first;j<box.last;j++) {
                auto color=used[j];auto& bin=bins[color];
                r+=bin.r;g+=bin.g;b+=bin.b;
                index[color]=static_cast<BYTE>(i);
            }
            colors[i]=0xff000000|((r/box.weight)<<16)|((g/box.weight)<<8)|(b/box.weight);
        }
        BYTE transparent=static_cast<BYTE>(boxes.size());
        colors[transparent]=0;
        for(size_t i=0;i<count;i++) {
            auto p=pixels+4*i;
            indices[i]=previous && memcmp(p,previous+4*i,3)==0?transparent:index[id(p)];
        }
        return transparent+1;
    }
};
}
#pragma optimize("",on)
