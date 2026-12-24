# Tools/vmx-rider-ik.py — офлайн-солвер позы GLB-райдера (rider63.glb)
# под риг мопеда (24.12). 2-bone IK: кисти на grips (±0.26,1.30,0.74),
# стопы на подножках (±0.26,0.64,−0.08), таз над сиденьем (0,1.10,0.05);
# пространство целей — bikeFrame. Параметры: дельты вокруг X на узлах
# Torso/UpperArm/Forearm/Thigh/Shin (compose delta·rest, как в Unity-
# коде VmxGame.PoseDelta) + положение корня P. Чистый python (numpy нет):
# кватернионы (закрытая форма q*v*q^-1) + coordinate descent.
# Запуск: python3 Tools/vmx-rider-ik.py (пути к GLB править при смене).
# Выход: cost + дельты в градусах + P — значения вшиваются в VmxGame.
#Цели в пространстве bikeFrame: grips (±0.26,1.30,0.74), подножки
#(±0.26,0.64,−0.08), таз над сиденьем (0,1.10,0.05).
#Параметры: дельты вокруг X (изгиб/замах) на узлах Torso, UpperArm_L/R,
#Forearm_L/R, Thigh_L/R, Shin_L/R + положение корня P (3).
#Чистый python (numpy нет): кватернионы + coordinate descent.
import math, json, struct

def qmul(a,b):
    ax,ay,az,aw=a; bx,by,bz,bw=b
    return (aw*bx+ax*bw+ay*bz-az*by, aw*by-ax*bz+ay*bw+az*bx,
            aw*bz+ax*by-ay*bx+az*bw, aw*bw-ax*bx-ay*by-az*bz)
def qrot(q,v):
    # закрытая форма q*v*q^-1 (RH); предыдущее раскрытие плыло на Ry180
    x,y,z,w=q; px,py,pz=v
    xx=x*x; yy=y*y; zz=z*z; xy=x*y; xz=x*z; yz=y*z; wx=w*x; wy=w*y; wz=w*z
    return ((1-2*yy-2*zz)*px + (2*xy-2*wz)*py + (2*xz+2*wy)*pz,
            (2*xy+2*wz)*px + (1-2*xx-2*zz)*py + (2*yz-2*wx)*pz,
            (2*xz-2*wy)*px + (2*yz+2*wx)*py + (1-2*xx-2*yy)*pz)
def qnorm(q):
    l=math.sqrt(sum(c*c for c in q)); return tuple(c/l for c in q)
def qaxis(ax,deg):
    a=math.radians(deg)/2; s=math.sin(a)
    return (ax[0]*s,ax[1]*s,ax[2]*s,math.cos(a))
X=(1,0,0)
RY180=(0,1,0,0); # q=(0,1,0,0) = 180 around Y? (x,y,z,w): (0,1,0,0) yes

d=open('Assets/StreamingAssets/Vmx/rider63.glb','rb').read()
off=12
while off+8<=len(d):
    cl=struct.unpack_from('<I',d,off)[0]; ct=struct.unpack_from('<I',d,off+4)[0]
    if ct==0x4E4F534A: j=json.loads(d[off+8:off+8+cl])
    off+=8+cl
N=j['nodes']
def rest(i):
    n=N[i]
    return (tuple(n.get('translation',[0,0,0])), qnorm(tuple(n.get('rotation',[0,0,0,1]))))
# узлы: 0 Hips, 1 Torso, 2 Head, 3/4/5 UpperArm_L/Forearm_L/Hand_L,
# 6/7/8 Thigh_L/Shin_L/Foot_L, 9/10/11 R, 12/13/14 R-leg
# иерархия: Hips->Torso->{Head,UpperArm_L,UpperArm_R}, Hips->Thigh_L/R
# FK: pos/rot в glTF-системе; затем Ry180 и сдвиг P в bikeFrame.
def fk(params):
    dTorso,dShL,dElL,dShR,dElR,dThL,dKnL,dThR,dKnR,px,py,pz = params
    def node(i, delta):
        t,r = rest(i)
        if delta is not None: r = qmul(qaxis(X,delta), r)
        return t,r
    # Hips (root node): rest как есть
    tH,rH = node(0,None)
    posH = (px + qrot(RY180,tH)[0], py + qrot(RY180,tH)[1], pz + qrot(RY180,tH)[2])
    # в bikeFrame: world = P + Ry180*(gltf pos). Считаем gltf pos, потом маппим.
    def gltf(i_parent_pos, i_parent_rot, idx, delta):
        t,r = node(idx, delta)
        rt = qrot(i_parent_rot, t)
        return (i_parent_pos[0]+rt[0], i_parent_pos[1]+rt[1], i_parent_pos[2]+rt[2]), \
               qmul(i_parent_rot, r)
    gH = (0.0,0.0,0.0)   # gltf-положение таза = rest T (корень gltf-системы)
    gH = rest(0)[0]
    rH2 = rest(0)[1]
    # дельта на таз не вводим (посадка задаётся P и торсом)
    gT, rT = gltf(gH, rH2, 1, dTorso)
    gShL, rShL = gltf(gT, rT, 3, dShL)
    gElL, rElL = gltf(gShL, rShL, 4, dElL)
    gHaL, _    = gltf(gElL, rElL, 5, None)
    gShR, rShR = gltf(gT, rT, 9, dShR)
    gElR, rElR = gltf(gShR, rShR, 10, dElR)
    gHaR, _    = gltf(gElR, rElR, 11, None)
    gThL, rThL = gltf(gH, rH2, 6, dThL)
    gKnL, rKnL = gltf(gThL, rThL, 7, dKnL)
    gFoL, _    = gltf(gKnL, rKnL, 8, None)
    gThR, rThR = gltf(gH, rH2, 12, dThR)
    gKnR, rKnR = gltf(gThR, rThR, 13, dKnR)
    gFoR, _    = gltf(gKnR, rKnR, 14, None)
    # в bikeFrame: Ry180(gltf) + P
    def toB(g):
        r = qrot(RY180, g)
        return (px+r[0], py+r[1], pz+r[2])
    return dict(hip=toB(gH), handL=toB(gHaL), handR=toB(gHaR),
                footL=toB(gFoL), footR=toB(gFoR))

GRIP_L=(-0.26,1.30,0.74); GRIP_R=(0.26,1.30,0.74)
PEG_L=(-0.26,0.64,-0.08); PEG_R=(0.26,0.64,-0.08)
# 24.12 итерация «атакующая»: таз выше/назад (стойка на подножках) +
# член тангажа корпуса. Без него coordinate descent клал корпус в
# горизонт (hipsRest −51° + дельта −39° = −90°, «супермен над баком» —
# кадр 24.12). HIPREST — тангаж таза запечённой позы (Rq −0.43 → −51°);
# все дельты вокруг X, поэтому складываются. TT — цель, ° от вертикали.
HIPT=(0.0,1.28,-0.05)
HIPREST=-51.0
TT=-55.0
def cost(p):
    k=fk(p)
    def d2(a,b): return (a[0]-b[0])**2+(a[1]-b[1])**2+(a[2]-b[2])**2
    # модельный L после Ry180 = мирский R (модель смотрит -Z, риг +Z)
    return (d2(k['handL'],GRIP_R)+d2(k['handR'],GRIP_L)+
            d2(k['footL'],PEG_R)+d2(k['footR'],PEG_L)+
            0.3*d2(k['hip'],HIPT)+
            0.02*(HIPREST+p[0]-TT)**2)

p=[0,0,0,0,0,0,0,0,0, 0.0,0.0,0.30]
best=cost(p)
step=[20,25,30,25,30,25,30,25,30, 0.15,0.15,0.15]
for it in range(60):
    improved=False
    for i in range(12):
        for sgn in (1,-1):
            q=list(p); q[i]+=sgn*step[i]
            c=cost(q)
            if c<best-1e-9:
                p=q; best=c; improved=True
    if not improved:
        step=[s*0.6 for s in step]
        if max(step)<0.4: break
k=fk(p)
print("cost",round(best,4))
print("params deg: torso %.1f shL %.1f elL %.1f shR %.1f elR %.1f thL %.1f knL %.1f thR %.1f knR %.1f"%(
    p[0],p[1],p[2],p[3],p[4],p[5],p[6],p[7],p[8]))
print("P bikeFrame: %.3f %.3f %.3f"%(p[9],p[10],p[11]))
for key in ('hip','handL','handR','footL','footR'):
    print(key, tuple(round(v,3) for v in k[key]))