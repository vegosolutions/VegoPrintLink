"""Generate the approved Vego PrintLink icon and Windows assets."""
from pathlib import Path
from PIL import Image, ImageDraw

root = Path(__file__).resolve().parent.parent
assets = root / "src/Vego.Print.Desktop/Assets"
assets.mkdir(parents=True, exist_ok=True)
blue, navy = "#0575E6", "#102C64"
paths = [
    (navy, 9, [("M",58,72),("L",58,25),("Q",58,15,68,15),("L",115,15),
      ("L",145,45),("L",145,77),("C",145,94,137,102,122,102),("L",81,102),
      ("C",69,102,64,109,64,120),("L",64,150)]),
    (navy, 8, [("M",115,16),("L",115,45),("L",144,45)]),
    (blue, 10, [("M",123,79),("L",54,79),("C",40,79,32,89,32,103),
      ("L",32,128),("C",32,140,40,147,52,147),("L",60,147)]),
    (blue, 10, [("M",155,80),("C",167,82,173,91,173,104),("L",173,128),
      ("C",173,140,166,147,154,147),("L",149,147)]),
    (blue, 9, [("M",79,122),("L",139,122),("Q",143,122,145,129),("L",157,166),
      ("Q",160,175,149,175),("L",65,175),("Q",55,175,58,166),("L",70,129),
      ("Q",72,122,79,122),("Z",)]),
    (navy, 5, [("M",84,137),("L",132,137)]),
    (navy, 5, [("M",81,148),("L",135,148)]),
    (navy, 5, [("M",78,159),("L",138,159)]),
]

def path_data(commands):
    return " ".join(c[0] + (" " + " ".join(map(str,c[1:])) if len(c)>1 else "") for c in commands)

def points(commands):
    result = []
    for c in commands:
        op, v = c[0], c[1:]
        if op == "M": result.append((v[0],v[1])); start = result[-1]
        elif op == "L": result.append((v[0],v[1]))
        elif op in ("Q","C"):
            p0 = result[-1]
            for i in range(1,33):
                t=i/32; u=1-t
                if op == "Q":
                    result.append(tuple(u*u*p0[j]+2*u*t*v[j]+t*t*v[j+2] for j in range(2)))
                else:
                    result.append(tuple(u**3*p0[j]+3*u*u*t*v[j]+3*u*t*t*v[j+2]+t**3*v[j+4] for j in range(2)))
        elif op == "Z": result.append(start)
    return result

svg_paths = "\n".join(f'<path d="{path_data(p)}" fill="none" stroke="{color}" stroke-width="{width}" stroke-linecap="round" stroke-linejoin="round"/>' for color,width,p in paths)
icon_svg = f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 200 200">{svg_paths}</svg>'
(root / "design/Vego-PrintLink-icon.svg").write_text(icon_svg, encoding="utf-8")
logo_svg = f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 600 200">
{svg_paths}
<text x="210" y="122" font-family="Segoe UI, Arial, sans-serif" font-weight="600" font-size="64" fill="{navy}">Vego</text>
<text x="370" y="122" font-family="Segoe UI, Arial, sans-serif" font-weight="600" font-size="64" fill="{blue}">PrintLink</text>
</svg>'''
(root / "design/Vego-PrintLink-logo.svg").write_text(logo_svg, encoding="utf-8")
scale = 6
im = Image.new("RGBA",(200*scale,200*scale))
draw = ImageDraw.Draw(im)
for color,width,commands in paths:
    pts=[(x*scale,y*scale) for x,y in points(commands)]
    w=width*scale
    draw.line(pts,fill=color,width=w,joint="curve")
    for x,y in pts:
        r=w/2
        draw.ellipse((x-r,y-r,x+r,y+r),fill=color)
im.resize((256,256),Image.Resampling.LANCZOS).save(assets/"PrintLink.png")
im.resize((256,256),Image.Resampling.LANCZOS).save(assets/"PrintLink.ico",sizes=[(16,16),(24,24),(32,32),(48,48),(64,64),(128,128),(256,256)])
