"""Turns the thick black house outlines of the region drawings into soft footprints: darker ground, thin broken line.
soft2.py <originals> <output folder> <longest side> <region>..."""
import sys,numpy as np
from PIL import Image
from scipy import ndimage as N
src,dst,LONG=sys.argv[1],sys.argv[2],int(sys.argv[3])
REP=0
rng=np.random.default_rng(5)
def blur(x,s): return N.gaussian_filter(x,s,mode='nearest')
for name in sys.argv[4:]:
    im0=Image.open(f'{src}/{name}.jpg'); q=im0.quantization; sub=0 if im0.layer[0][1]==1 else 2
    im=im0.convert('RGB'); a=np.asarray(im); l=np.asarray(im.convert('L')); out=a.copy()
    near=N.minimum_filter(N.maximum_filter(l,11),11).astype(int); wide=N.minimum_filter(N.maximum_filter(l,17),17).astype(int)
    ink=(l<46)&(((near-l>26)&(l<near*0.6))|((wide-l>60)&(l<wide*0.45)))
    core=N.binary_opening(ink,N.generate_binary_structure(2,1))
    lab,n=N.label(N.binary_dilation(core,np.ones((5,5))),np.ones((3,3)))
    done=0; spots=[]
    for i,s in enumerate(N.find_objects(lab),1):
        h,w=s[0].stop-s[0].start,s[1].stop-s[1].start
        if max(h,w)>LONG or max(h,w)<11: continue
        P=34; y0,x0=max(0,s[0].start-P),max(0,s[1].start-P); y1,x1=min(l.shape[0],s[0].stop+P),min(l.shape[1],s[1].stop+P)
        L=l[y0:y1,x0:x1]; C=a[y0:y1,x0:x1].astype(np.float32); me=(lab[y0:y1,x0:x1]==i)
        if (me&core[y0:y1,x0:x1]).sum()<45: continue
        # all of the ink next to the found piece, then the inside
        grown=N.binary_propagation(me&(L<52),mask=(L<52)&N.binary_dilation(me,iterations=9))
        thick=N.binary_opening(grown,np.ones((3,3)))|(me&(L<48))
        full=np.pad(thick,8); tries=[N.binary_fill_holes(N.binary_closing(full,N.generate_binary_structure(2,1),iterations=k) if k else full) for k in (0,1,2)]
        tries.append(N.binary_fill_holes(N.binary_closing(full,np.ones((3,3)),iterations=2)))
        # as little joining as closes the outline, so neighbours stay apart
        H=next(t for t in tries if t.sum()>=0.8*tries[-1].sum())[8:-8,8:-8]
        gap=(L>np.median(L)*0.72)&~N.binary_erosion(H,iterations=1)
        H=H&~gap
        H=N.binary_opening(H,np.ones((3,3)))
        if H.sum()<60: continue
        ring=N.binary_dilation(H,iterations=12)&~N.binary_dilation(H,iterations=4)
        r=L[ring]; blue=C[...,2][ring].mean()-C[...,0][ring].mean()
        ground=np.median(r)
        line=np.percentile(L[thick],40) if thick.any() else 99
        if max(h,w)>40 and REP: print('  ',(s[1].start+s[1].stop)//2,(s[0].start+s[0].stop)//2,h,w,int(ground),int(line),round(float(np.percentile(r,20)/ground),2),int(H.sum()))
        if ground<72 or line>38 or np.percentile(r,20)<ground*0.55: continue
        # the ground as it would be without the house: nearby brightness, plus real grain from beside it
        hole=N.binary_dilation(H,iterations=3)|(core[y0:y1,x0:x1])|(L<ground*0.62); ok=(~hole).astype(np.float32)
        W=blur(ok,9)+1e-4; low=np.stack([blur(C[...,c]*ok,9)/W for c in range(3)],-1)
        hp=(C-np.stack([blur(C[...,c]*ok,3)/(blur(ok,3)+1e-4) for c in range(3)],-1))*ok[...,None]
        best,shift=-1,(0,0)
        for dy in range(-160,161,20):
            for dx in range(-160,161,20):
                yy,xx=y0+dy,x0+dx
                if yy<0 or xx<0 or yy+(y1-y0)>l.shape[0] or xx+(x1-x0)>l.shape[1]: continue
                T=l[yy:yy+y1-y0,xx:xx+x1-x0][::3,::3]; v=-T.std()-abs(np.median(T)-ground)*0.5
                if best==-1 or v>best: best,shift=v,(dy,dx)
        T=a[y0+shift[0]:y1+shift[0],x0+shift[1]:x1+shift[1]].astype(np.float32)
        grain=np.clip(T-np.stack([blur(T[...,c],4) for c in range(3)],-1),-14,14)
        bare=low+grain*1.2
        soft=np.clip(blur(H.astype(np.float32),0.7),0,1)[...,None]
        # what's left of the ink around the shape, and pale rims
        by=N.binary_dilation(H,iterations=9)
        rim=blur((by&((C.mean(-1)>low.mean(-1)*1.04)|((L<ground*0.7)&N.binary_dilation(H,iterations=3)))).astype(np.float32),1.0)[...,None]
        base=C*(1-np.clip(rim*1.6,0,1))+bare*np.clip(rim*1.6,0,1)
        res=base*(1-soft)+bare*0.8*soft
        big=np.asarray(Image.fromarray((H*255).astype(np.uint8)).resize((H.shape[1]*4,H.shape[0]*4),Image.BICUBIC)); big=blur(big.astype(np.float32),3.0)>127
        edge=N.binary_dilation(big,iterations=3)&~N.binary_erosion(big,iterations=3)
        e=np.asarray(Image.fromarray((edge*255).astype(np.uint8)).resize((H.shape[1],H.shape[0]),Image.BOX)).astype(np.float32)/255
        noise=blur(rng.standard_normal(H.shape).astype(np.float32),2.2); noise/=noise.std()
        e=(e*np.clip(0.95+noise*0.4,0.25,1.0))[...,None]
        res=res*(1-e)+low*0.45*e
        # only where something changes, so neighbours done before stay
        m=(N.binary_dilation(H,iterations=11))[...,None]
        cur=out[y0:y1,x0:x1]; new=np.where(m,np.clip(res,0,255),C)
        touched=np.abs(new-C).max(-1,keepdims=True)>1.5
        out[y0:y1,x0:x1]=np.where(touched,new,cur).astype(np.uint8); done+=1; spots.append(((s[1].start+s[1].stop)//2,(s[0].start+s[0].stop)//2,int(H.sum())))
    after=Image.fromarray(out); after.save(f'{dst}/{name}.jpg',qtables=q,subsampling=sub); print(name,done,flush=True)
    S=Image.new('RGB',(1920,640)); spots.sort(key=lambda t:-t[2])
    use=[]
    for t in spots:
        if all(abs(t[0]-u[0])+abs(t[1]-u[1])>130 for u in use): use.append(t)
    for j,(cx,cy,_) in enumerate(use[:24]):
        bx=(cx-80,cy-80,cx+80,cy+80); k,rw=j%12,j//12
        S.paste(im.crop(bx),(k*160,rw*320)); S.paste(after.crop(bx),(k*160,rw*320+160))
    S.save(f'/tmp/t_{name}.png')
