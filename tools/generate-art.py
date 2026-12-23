"""Generate the project's original fictional artwork. Requires Pillow (only for regeneration)."""
from pathlib import Path
import math, random
from PIL import Image, ImageDraw, ImageFont, ImageFilter

ROOT = Path(__file__).resolve().parents[1] / 'src/Luma.App/Assets'
ROOT.mkdir(parents=True, exist_ok=True)
TITLES = ['THE QUIET\nORBIT', 'NORTHERN\nLIGHTS', 'AFTER\nTHE RAIN', 'BLUE HOUR', 'WILD\nCOAST', 'SOLAR\nDRIFT', 'THE LAST\nTRAM', 'PAPER\nCITIES', 'OCEAN\nOF STARS', 'STILL\nMOUNTAIN', 'AMBER\nROAD', 'DAYBREAK']
PALETTES = [((13,25,46),(150,94,75)), ((8,41,46),(61,126,116)), ((35,32,51),(176,118,114)), ((8,28,67),(87,121,162)), ((15,62,64),(129,167,145)), ((38,23,61),(195,110,87)), ((42,33,40),(176,126,93)), ((54,47,70),(212,176,132)), ((13,38,70),(70,130,172)), ((27,57,62),(135,159,154)), ((55,35,29),(211,141,79)), ((37,49,73),(225,170,127))]
FONT = 'C:/Windows/Fonts/seguisb.ttf'
SMALL = 'C:/Windows/Fonts/segoeui.ttf'

def create(index, wide=False):
    rng = random.Random(index)
    w,h = (1280,720) if wide else (600,900)
    top,bottom = PALETTES[index-1]
    im = Image.new('RGB',(w,h)); d = ImageDraw.Draw(im)
    for y in range(h):
        f = y/h; c = tuple(int(a*(1-f)+b*f) for a,b in zip(top,bottom)); d.line((0,y,w,y),fill=c)
    # Atmospheric sun, moons and distant stars.
    cx,cy = int(w*.68),int(h*.29); rad=int(w*(.095 if wide else .19))
    glow=Image.new('RGBA',(w,h)); gd=ImageDraw.Draw(glow)
    gd.ellipse((cx-rad*1.4,cy-rad*1.4,cx+rad*1.4,cy+rad*1.4),fill=(*bottom,90)); glow=glow.filter(ImageFilter.GaussianBlur(40)); im=Image.alpha_composite(im.convert('RGBA'),glow); d=ImageDraw.Draw(im)
    d.ellipse((cx-rad,cy-rad,cx+rad,cy+rad),fill=(*tuple(min(255,c+55) for c in bottom),255))
    if index in (1,6,9):
        for _ in range(120):
            x,y=rng.randrange(w),rng.randrange(int(h*.62)); r=rng.choice([1,1,2]); d.ellipse((x,y,x+r,y+r),fill=(216,219,224,180))
        d.arc((cx-rad*1.6,cy-rad*.5,cx+rad*1.6,cy+rad*.5),10,170,fill=(230,207,177,220),width=3)
    if index in (2,5,10):
        ribbon=Image.new('RGBA',(w,h)); rd=ImageDraw.Draw(ribbon)
        for n in range(70):
            pts=[(x, int(h*.19+h*.13*math.sin(x/w*4+n*.01)+n*1.9)) for x in range(0,w,6)]
            rd.line(pts,fill=(82,207,164,20),width=4)
        im=Image.alpha_composite(im,ribbon.filter(ImageFilter.GaussianBlur(6))); d=ImageDraw.Draw(im)
    # Paper-cut landscapes, unique silhouette per fictional work.
    for layer in range(4):
        ybase=h*(.49+layer*.105); points=[(0,h)]
        for x in range(-50,w+70,60):
            y=int(ybase+math.sin(x/w*8+index+layer)*h*.045+rng.uniform(-h*.08,h*.02))
            points.append((x,y))
        points.append((w,h)); color=tuple(int(c*(.52-layer*.12)) for c in bottom); d.polygon(points,fill=(*color,255))
    if index in (3,4,7,8):
        for x in range(0,w,35):
            height=rng.randint(20,130); y=int(h*.65); d.rectangle((x,y-height,x+25,y+30),fill=(20,29,39,255))
            for yy in range(y-height+8,y,15):
                if rng.random()>.35: d.rectangle((x+8,yy,x+11,yy+3),fill=(207,156,95,220))
    shade=Image.new('RGBA',(w,h)); sd=ImageDraw.Draw(shade)
    for y in range(int(h*.65),h): sd.line((0,y,w,y),fill=(4,9,15,int((y/h-.65)/.35*160)))
    im=Image.alpha_composite(im,shade); d=ImageDraw.Draw(im)
    if not wide:
        font=ImageFont.truetype(FONT,59); small=ImageFont.truetype(SMALL,15)
        d.text((40,45),'L U M A   O R I G I N A L S',font=small,fill=(231,231,223,255))
        d.multiline_text((38,h-235),TITLES[index-1],font=font,spacing=0,fill=(243,237,223,255))
        d.text((40,h-48),'A FICTIONAL FILM  /  PREVIEW COLLECTION',font=small,fill=(198,193,184,255))
    im.convert('RGB').save(ROOT/f'{index:02}{"-wide" if wide else ""}.jpg',quality=92)
for i in range(1,13):
    create(i); create(i,True)
for wide in (False, True):
    w,h=(1280,720) if wide else (600,900)
    im=Image.new('RGB',(w,h)); d=ImageDraw.Draw(im)
    for y in range(h):
        t=y/h; d.line((0,y,w,y),fill=(int(24+12*t),int(38+16*t),int(53+20*t)))
    cx,cy=w//2,h//2; radius=min(w,h)//6
    d.rounded_rectangle((cx-radius,cy-radius,cx+radius,cy+radius),radius=24,outline=(112,140,156),width=4)
    d.polygon([(cx-radius//3,cy-radius//2),(cx-radius//3,cy+radius//2),(cx+radius//2,cy)],fill=(170,192,203))
    font=ImageFont.truetype(SMALL,22); text='LOCAL MEDIA'; bbox=d.textbbox((0,0),text,font=font)
    d.text(((w-(bbox[2]-bbox[0]))//2,cy+radius+40),text,font=font,fill=(155,176,188))
    im.save(ROOT/f'local{"-wide" if wide else ""}.jpg',quality=92)
print('Generated 24 original demo assets and 2 local-media placeholders.')
