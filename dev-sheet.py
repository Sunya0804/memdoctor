# 개발용: shots의 그림을 한 장으로 모은다. python dev-sheet.py 결과.png 열수 배율 이름...
import sys
from PIL import Image
out,cols,scale=sys.argv[1],int(sys.argv[2]),float(sys.argv[3])
ims=[Image.open('shots/'+n+'.png').convert('RGB') for n in sys.argv[4:]]
ims=[m.resize((int(m.width*scale),int(m.height*scale)),Image.LANCZOS) for m in ims]
w=max(m.width for m in ims);rows=[ims[i:i+cols] for i in range(0,len(ims),cols)]
o=Image.new('RGB',(w*cols,sum(max(m.height for m in r) for r in rows)));y=0
for r in rows:
    for i,m in enumerate(r): o.paste(m,(i*w,y))
    y+=max(m.height for m in r)
o.save('shots/'+out)
