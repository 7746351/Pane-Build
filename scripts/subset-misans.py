"""生成官方构建使用的常用字字体。依赖 Python 3.10+、fonttools==4.64.0。

可用 uv run --with fonttools==4.64.0 scripts/subset-misans.py 隔离依赖。
--unihan 可指定 Unicode 17.0.0 的官方 Unihan.zip，供离线构建使用。
"""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import tempfile
import urllib.request
import xml.etree.ElementTree as ET
import zipfile

from fontTools import subset
from fontTools.ttLib import TTFont
from fontTools.ttLib.tables.DefaultTable import DefaultTable


ROOT = Path(__file__).resolve().parents[1]
UNIHAN_URL = "https://www.unicode.org/Public/17.0.0/ucd/Unihan.zip"
UNIHAN_SHA256 = "f7a48b2b545acfaa77b2d607ae28747404ce02baefee16396c5d2d7a8ef34b5e"


def common_han(archive):
    if archive:
        data = archive.read_bytes()
    else:
        with urllib.request.urlopen(UNIHAN_URL, timeout=60) as response:
            data = response.read()
    if hashlib.sha256(data).hexdigest() != UNIHAN_SHA256:
        raise ValueError("Unihan.zip 校验失败，请使用 Unicode 17.0.0 官方文件")
    with zipfile.ZipFile(io.BytesIO(data)) as source:
        lines = source.read("Unihan_OtherMappings.txt").decode().splitlines()
    tgh = set()
    for line in lines:
        if "\tkTGH\t2013:" in line:
            code, _, index = line.split("\t")
            if int(index.removeprefix("2013:")) <= 6500:
                tgh.add(int(code[2:], 16))
    gb = set()
    for row in range(0xB0, 0xF8):
        for column in range(0xA1, 0xFF):
            char = bytes((row, column)).decode("gb2312", errors="ignore")
            if char:
                gb.add(ord(char))
    if len(tgh) != 6500 or len(gb) != 6763:
        raise ValueError("汉字表数量不符")
    return tgh | gb


def application_characters():
    app = ROOT / "src/Pane.App"
    chars = set()
    for folder in (app / "Localization", app / "ReleaseNotes"):
        for path in folder.rglob("*"):
            if path.is_file():
                content = path.read_text(encoding="utf-8-sig")
                chars.update(content)
                if path.suffix == ".resx":
                    chars.update("".join(ET.fromstring(content).itertext()))
                elif path.suffix == ".json":
                    chars.update(json.dumps(json.loads(content), ensure_ascii=False))
    return {ord(char) for char in chars if char.isprintable()}


def source_path(explicit):
    if explicit or os.environ.get("PANE_MISANS_SOURCE"):
        return Path(explicit or os.environ["PANE_MISANS_SOURCE"])
    for variable, folder in (("LOCALAPPDATA", "Microsoft/Windows/Fonts"), ("WINDIR", "Fonts")):
        if os.environ.get(variable):
            path = Path(os.environ[variable]) / folder / "MiSans VF.ttf"
            if path.is_file():
                return path
    raise FileNotFoundError("请通过 --input 或 PANE_MISANS_SOURCE 指定官方 MiSans VF.ttf")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--input", type=Path)
    parser.add_argument("--output", type=Path, default=ROOT / "brand/fonts/MiSans-Subset.ttf")
    parser.add_argument("--unihan", type=Path)
    args = parser.parse_args()
    source = source_path(args.input)
    if source.resolve() == args.output.resolve():
        parser.error("输出路径与源字体相同")
    han = common_han(args.unihan)
    ui = application_characters()
    wanted = han | ui
    for start, end in ((0x20, 0x7E), (0xA0, 0xFF), (0x2000, 0x206F), (0x20A0, 0x20CF),
                       (0x2190, 0x21FF), (0x2200, 0x22FF), (0x3000, 0x303F), (0xFF00, 0xFFEF)):
        wanted.update(range(start, end + 1))
    wanted.update(map(ord, "№™"))
    with TTFont(source, recalcTimestamp=False) as font:
        if font["name"].getDebugName(1) != "MiSans VF" or "wght" not in {a.axisTag for a in font["fvar"].axes}:
            parser.error("需要带 wght 轴的 MiSans VF 字体")
        # 部分 name 记录由 OpenType 表引用，保留包括非英语条目在内的完整表。
        names = font.reader["name"]
        options = subset.Options()
        options.notdef_outline = True
        options.name_IDs = ["*"]
        options.name_languages = ["*"]
        options.name_legacy = True
        subsetter = subset.Subsetter(options=options)
        subsetter.populate(unicodes=wanted)
        subsetter.subset(font)
        # 省略可从邻点精确插值得到的变形量，保留每个字重的轮廓。
        glyf = font["glyf"]
        for glyph, variations in font["gvar"].variations.items():
            coordinates, controls = glyf._getCoordinatesAndControls(glyph, font["hmtx"].metrics)
            for variation in variations:
                variation.optimize(coordinates, controls.endPts, tolerance=0)
        font["name"] = DefaultTable("name")
        font["name"].data = names
        mapped = set(font.getBestCmap())
        args.output.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.NamedTemporaryFile(dir=args.output.parent, delete=False) as temp:
            temporary = Path(temp.name)
        try:
            font.save(temporary)
            temporary.replace(args.output)
        finally:
            temporary.unlink(missing_ok=True)
    print(f"Han union={len(han)}, UI={len(ui)}, cmap={len(mapped)}, bytes={args.output.stat().st_size}")
    print("UI outside source:", " ".join(f"U+{c:04X}" for c in sorted(ui - mapped)) or "0")


if __name__ == "__main__":
    main()
