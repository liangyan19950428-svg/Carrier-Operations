"""Render current mod slot layouts, using local vanilla frame art, for design review.

These are offline reconstructions, not game screenshots. The images are local
review material; original game UI assets are never added to the mod package.
"""
from __future__ import annotations

import base64
import html
import json
import math
import io
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "work/design-round4/timing/pydeps"))
from PIL import Image, ImageDraw, ImageFont

WORK = ROOT / "work/designer-preview-20261028"
OUT = ROOT / "outputs/船体设计界面预览-20261028"
SPRITES = WORK / "slot-sprites"
FONT = Path("C:/Windows/Fonts/msyh.ttc")
BOLD = Path("C:/Windows/Fonts/msyhbd.ttc")
BG, EDGE, FG, BAND = "#0e181d", "#3c5361", "#b7d6e0", "#293f4b"
SCALE = 2
MODELS = {
    "CO_LightCarrier": "战列舰 · 标准型",
    "CO_LightAviationWarship": "战列舰 · 替代外观",
    "CO_FleetCarrier": "无畏舰 · 标准型",
    "CO_AviationBattleship": "无畏舰 · 替代外观",
    "CO_Supercarrier": "泰坦 · 标准型",
    "CO_AviationCapitalShip": "泰坦 · 替代外观",
}
LABELS = {"Drive": "推进", "PowerPlant": "动力", "Radiator": "散热",
          "Propellant": "燃料", "TailArmor": "尾甲", "LateralArmor": "侧甲", "NoseArmor": "首甲",
          "Utility": "设", "HullHardPoint": "体", "NoseHardPoint": "首"}


class Drawing:
    def __init__(self, width=840, height=450):
        self.width, self.height = width, height
        self.image = Image.new("RGBA", (width*SCALE, height*SCALE), BG)
        self.draw = ImageDraw.Draw(self.image)
        self.svg = []

    def rect(self, x, y, width, height, fill=None, stroke=None, line=1):
        self.draw.rectangle((x*SCALE, y*SCALE, (x+width)*SCALE, (y+height)*SCALE),
                            fill=fill, outline=stroke, width=max(1, round(line*SCALE)))
        self.svg.append(f'<rect x="{x}" y="{y}" width="{width}" height="{height}" fill="{fill or "none"}" stroke="{stroke or "none"}" stroke-width="{line}"/>')

    def text(self, text, x, y, size=16, fill=FG, anchor="start", bold=False, cls=""):
        font = ImageFont.truetype(str(BOLD if bold else FONT), size*SCALE)
        self.draw.text((x*SCALE, y*SCALE), text, font=font, fill=fill,
                       anchor={"start":"lm", "middle":"mm", "end":"rm"}[anchor])
        self.svg.append(f'<text class="{cls}" x="{x}" y="{y}" fill="{fill}" font-size="{size}" font-family="Microsoft YaHei, sans-serif" font-weight="{500 if bold else 400}" text-anchor="{anchor}" dominant-baseline="central">{html.escape(str(text))}</text>')

    def sprite(self, kind, x, y, angle=0):
        path = SPRITES / (kind + ".png")
        im = Image.open(path).convert("RGBA").resize((72*SCALE,72*SCALE), Image.Resampling.LANCZOS)
        if angle:
            im = im.rotate(angle, resample=Image.Resampling.BICUBIC)
        self.image.alpha_composite(im, (round(x*SCALE),round(y*SCALE)))
        encoded = base64.b64encode(path.read_bytes()).decode("ascii")
        self.svg.append(f'<image href="data:image/png;base64,{encoded}" x="{x}" y="{y}" width="72" height="72" transform="rotate({-angle} {x+36} {y+36})"/>')

    def spinner(self,x,y):
        self.rect(x,y,72,20,BAND,EDGE)
        self.rect(x+19,y,33,20,BG,EDGE)
        self.text("−",x+9,y+9,16,anchor="middle",cls="co-decoration")
        self.text("0",x+35,y+9,14,anchor="middle",cls="co-decoration")
        self.text("+",x+61,y+9,16,anchor="middle",cls="co-decoration")

    def finish(self,name):
        return f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {self.width} {self.height}" role="img" aria-label="{html.escape(name)}现行槽位布局"><rect width="100%" height="100%" fill="{BG}"/>' + ''.join(self.svg) + '</svg>'


def board(hull, name, annotations=False):
    d = Drawing()
    d.rect(0,0,840,24,BAND,EDGE)
    d.text(name + " · 设计工具",420,12,18,anchor="middle",bold=True,cls="co-decoration")
    for x,w,label in [(0,238,"未命名设计"),(240,190,name),(432,210,"无角色"),(674,166,"装配基础方案" if hull['dataName'].startswith('CO_Fighter') else "自动设计")]:
        d.rect(x,27,w,24,BAND if x==674 else BG,EDGE)
        d.text(label,x+8,39,15,cls="co-decoration")
    d.rect(4,63,11,11,BG,FG)
    d.text("显示淘汰",20,69,14,cls="co-decoration")
    slots=[]
    counts={"Utility":0,"HullHardPoint":0,"NoseHardPoint":0}
    source=hull['shipModuleSlots']
    for index,s in enumerate(source):
        kind=s['moduleSlotType']
        geometry=GEOMETRY[hull['dataName']][index]
        assert geometry['coordinate']==[s['x'],s['y']] and geometry['type']==kind
        x,y,w,h=geometry['iconRect']
        short=LABELS[kind]
        if kind in counts:
            counts[kind]+=1;short+=str(counts[kind])
        slots.append(dict(index=index,kind=kind,label=short,x=s['x'],y=s['y']))
        d.svg.append(f'<g class="co-slot" data-slot="{index}">')
        if kind=='Propellant':
            lx,ly,lw,lh=geometry['propellantLabelRect']
            d.text("推进剂箱",lx+lw/2,ly+11,14,anchor='middle',cls="co-decoration")
        else:
            d.sprite('Armor' if kind.endswith('Armor') else kind,x,y)
            if kind.endswith('Armor'):
                lx,ly,lw,lh=geometry['armorMaximumLabelRect']
                d.text("最大：0",lx+lw/2,ly+lh/2,14,anchor='middle',cls="co-decoration")
            d.svg.append(f'<rect class="co-hit" x="{x}" y="{y}" width="72" height="72" fill="transparent" stroke="none"/>')
            if annotations:
                d.text(short,x+36,y+36,16,anchor='middle',cls="co-annotation")
        if geometry['spinnerVisible']:
            sx,sy,sw,sh=geometry['spinnerRect']
            d.spinner(sx,sy)
        d.svg.append('</g>')
    d.rect(0,0,839,449,None,EDGE)
    return d,slots


def overview(items, title, filename):
    width=1750; header=94; cell_height=555
    im=Image.new('RGB',(width,header+math.ceil(len(items)/2)*cell_height+26),BG)
    draw=ImageDraw.Draw(im)
    draw.text((24,18),title,font=ImageFont.truetype(str(BOLD),28),fill=FG)
    draw.text((24,59),'现行槽位复绘 · 按游戏网格与原版边框绘制 · 编号仅供批注，不改变游戏布局',font=ImageFont.truetype(str(FONT),18),fill=FG)
    for index,item in enumerate(items):
        x=25+(index%2)*875;y=header+(index//2)*cell_height
        draw.text((x,y),item['name'],font=ImageFont.truetype(str(BOLD),23),fill='#daf4f6')
        subtitle=f"设备 {item['utility']} · 船体武器 {item['hull']} · 舰首武器 {item['nose']}    船体 {item['mass']:,} 吨 / {item['length']}×{item['width']} 米"
        draw.text((x,y+36),subtitle,font=ImageFont.truetype(str(FONT),16),fill=FG)
        im.paste(Image.open(OUT/'PNG'/f"{item['id']}.png").convert('RGB').resize((840,450),Image.Resampling.LANCZOS),(x,y+69))
        draw.text((x,y+522),f"模型：{item['model']}",font=ImageFont.truetype(str(FONT),16),fill=FG)
    im.save(OUT/filename)


GEOMETRY={}


def main():
    global GEOMETRY
    OUT.mkdir(parents=True,exist_ok=True)
    for sub in ['PNG','SVG']: (OUT/sub).mkdir(exist_ok=True)
    hulls=json.loads((ROOT/'content/dev/Templates/TIShipHullTemplate.json').read_text(encoding='utf-8-sig'))
    native=json.loads((WORK/'geometry.json').read_text(encoding='utf-8'))
    GEOMETRY={h['id']:{s['index']:s for s in h['slots']} for h in native['hulls']}
    names={line.split('=',1)[0].split('.')[-1]:line.split('=',1)[1] for line in (ROOT/'content/dev/Localization/chs/TIShipHullTemplate.chs').read_text(encoding='utf-8-sig').splitlines() if '.displayName.' in line and '=' in line}
    hulls=sorted(hulls,key=lambda h:(h['dataName'].startswith('CO_Fighter'),next(i for i,x in enumerate(hulls) if x is h)))
    items=[]
    for hull in hulls:
        name=names[hull['dataName']]
        d,slots=board(hull,name,True)
        d.image.convert('RGB').save(OUT/'PNG'/f"{hull['dataName']}.png")
        svg=d.finish(name)
        (OUT/'SVG'/f"{hull['dataName']}.svg").write_text(svg,encoding='utf-8')
        model_path=WORK/'native-schematics'/(hull['combatUIpath'][0].split('/')[-1]+'.png')
        model_image=Image.open(model_path).convert('RGBA')
        model_image.thumbnail((360,72),Image.Resampling.LANCZOS)
        buf=io.BytesIO();model_image.save(buf,format='PNG')
        model_data='data:image/png;base64,'+base64.b64encode(buf.getvalue()).decode('ascii')
        items.append(dict(id=hull['dataName'],name=name,utility=hull['internalModules'],hull=hull['hullHardpoints'],nose=hull['noseHardpoints'],mass=hull['mass_tons'],length=hull['length_m'],width=hull['width_m'],model=MODELS.get(hull['dataName'],'原版空天战机'),modelImage=model_data,slots=slots,svg=svg))
    overview(items[:6],'航母与航空战舰 · 六种现行设计布局','航母六舰总览.png')
    overview(items[6:],'舰载突击机 · T1–T4 现行设计布局','舰载机四级总览.png')
    fragment=(ROOT/'tools/designer_preview_fragment.html').read_text(encoding='utf-8').replace('__CO_PREVIEW_DATA__',json.dumps(items,ensure_ascii=False,separators=(',',':')))
    assert len(fragment.encode('utf-8'))<1000000,'Inline preview exceeds 1 MB'
    (OUT/'carrier-designer-review.html').write_text(fragment,encoding='utf-8')
    standalone='<!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>母舰与舰载机设计界面预览</title></head><body style="margin:0;padding:20px;background:#101b22;max-width:1200px;margin:auto">'+fragment+'</body></html>'
    (OUT/'离线预览.html').write_text(standalone,encoding='utf-8')
    (OUT/'布局数据.json').write_text(json.dumps([{k:v for k,v in d.items() if k not in ('svg','modelImage')} for d in items],ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps({'folder':str(OUT),'hulls':len(items),'individualImages':len(items),'overviewImages':2,'inlineBytes':len(fragment.encode('utf-8'))},ensure_ascii=False))


if __name__=='__main__': main()
