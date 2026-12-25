"""用 FreeCAD 自带 Python 运行。生成外壳、透明板、试件、整机和装配检查。"""
import os, math, sys
from pathlib import Path
ROOT = Path(__file__).resolve().parent
os.chdir(ROOT)
sys.path.insert(0,str(ROOT))
import FreeCAD as App, Part, MeshPart, Mesh
from params import *
V=App.Vector
Z=V(0,0,1)
for d in ['parts','work/view']:
    Path(d).mkdir(exist_ok=True,parents=True)
rim=PCB_T+PLAY
seat=LID_D/2+LID_GAP
well=PCB_R+PCB_GAP
band=TAB_ROOT_Z
# 用户要求盖底与电机名义顶面贴合，允许 0.002 mm 建模/原 STEP 厚度差。
assert LID_Z>=PCB_T+MOTOR_H-.002 and SHAFT_D<SHAFT_HOLE<MOTOR_D and 1.5<=LID_T<=3.2
assert LID_Z+LID_T < PCB_T+MOTOR_H+SHAFT_L

def cyl(r,z,h,x=0,y=0):
    return Part.makeCylinder(r,h,V(x,y,z))
def block(x,y,z,w,d,h):
    return Part.makeBox(w,d,h,V(x-w/2,y-d/2,z))
def rot(s,a):
    t=s.copy()
    t.rotate(V(),Z,a)
    return t
def polar(r,a):
    return r*math.cos(math.radians(a)),r*math.sin(math.radians(a))
def rounded(x,y,z,w,d,h,r,axis='z'):
    s=block(x,y,z,w,d,h)
    return s.makeFillet(r,[e for e in s.Edges if getattr(e.BoundBox,axis.upper()+'Length')>0.001])
def section(points,angle=360,center=0):
    # 用径向截面回转，避免多边形逼近造成直径变化。
    v=[V(r,0,z) for r,z in points]
    return rot(Part.Face(Part.makePolygon(v+[v[0]])).revolve(V(),Z,angle),center-angle/2)
def fuse(s,others):
    return s.multiFuse(others).removeSplitter()
def cut(s,others):
    return s.cut(others).removeSplitter()
def sector(r,R,z,H,a,w):
    return section([(r,z),(R,z),(R,H),(r,H)],w,a)
def check(s):
    assert len(s.Solids)==1 and s.isValid() and s.Volume>0, (len(s.Solids),s.isValid())
    return s.Solids[0]
def mesh(s,path,fine=True):
    m=MeshPart.meshFromShape(Shape=s,LinearDeflection=0.035 if fine else 0.08,
                            AngularDeflection=0.105 if fine else 0.24,Relative=False)
    if fine:
        assert m.isSolid() and m.Volume>0 and not m.hasNonManifolds(),path
    m.write(str(path))
def export(s,name,printable=True):
    s=check(s)
    path='parts/'+name
    s.exportStep(path+'.step')
    verify=check(Part.read(path+'.step'))
    assert abs(verify.Volume-s.Volume)<s.Volume*0.0001
    if printable:
        p=s.copy()
        p.translate(V(0,0,-s.BoundBox.ZMin))
        mesh(p,path+'.stl')
        m=Mesh.Mesh(path+'.stl')
        assert m.isSolid() and abs(m.Volume-s.Volume)<s.Volume*.003
    print(name,s.BoundBox,round(s.Volume,2),flush=True)
    return s

# 直接使用本次嘉立创导出文件。PCB 厚度及圆心从板框实体读取。
pcb=Part.read('work/current.step')
board=pcb.childShapes()[0]
bb=board.BoundBox
assert abs(bb.XLength-80)<.1 and abs(bb.ZLength-PCB_T)<.01
pcb.translate(V(-bb.Center.x,-bb.Center.y,-bb.ZMin))
parts=pcb.childShapes()
assert len(parts)==52
# 平底直接贴床，支承环高度随底板移动，PCB 安装面仍在 Z=0。
base=section([(0,BOTTOM),(OUTER-.20,BOTTOM),(OUTER,BOTTOM+.20),(OUTER,rim-.35),
              (OUTER-.35,rim),(well,rim),(well,0),(38,0),(38,FLOOR),(0,FLOOR)])
# 端口跨越上下分件，开窗下缘给 USB 焊脚留出空间。
port=rounded(0,-42,PORT_BOTTOM,PORT_W,14,PORT_TOP-PORT_BOTTOM,1.2,'y')
holes=[cyl(PASS_D/2,BOTTOM-1,rim-BOTTOM+2,*polar(BOLT_R,a)) for a in BOLTS]
# 限制沉孔外径，外壳整周与上框齐平。通孔同时避开 PCB 边缘。
recess=cyl(HEAD_R,BOTTOM-1,HEAD_RECESS+1,BOLT_R)
assert OUTER-BOLT_R-HEAD_R>=.799 and BOLT_R-PASS_D/2>well
holes.extend(rot(recess,a) for a in BOLTS)
# 底托加深后，扩大拨杆窗口以提供从底部拨动的空间。
def switch_wire(z,delta):
    blank=rounded(SWX,SWY,z,11.5+delta*2,15+delta*2,1,3+delta)
    return min(blank.Faces,key=lambda f:f.CenterOfMass.z).OuterWire
window=Part.makeLoft([switch_wire(BOTTOM-.2,1.8),switch_wire(BOTTOM+2.4,0),
                      switch_wire(FLOOR+.6,0)],True,True)
holes.extend([port,window])
# 以中心安装孔为界，扇形排列的窄长出音孔不覆盖安装螺钉。
for i in range(19):
    l=7+5*(.5+.5*math.cos(i*math.pi/3))
    holes.append(rot(rounded(13+l/2,0,BOTTOM-1,l,2.1,5,1.04),i*10))
base=export(cut(base,holes),'01_tray')

# 连续圆筒包住 PCB 与亚克力边缘；压板环和托台均在筒内，USB-C 窗口上方封闭。
lip=FRAME_LIP_Z
frame=section([(38.55,rim),(OUTER-.35,rim),(OUTER,rim+.35),(OUTER,lip-.7),
               (OUTER-.7,lip),(LID_WALL_R+.4,lip),(LID_WALL_R,lip-.4),(LID_WALL_R,LID_Z),
               (38.45,LID_Z),(38.45,LID_Z-1),(well,LID_Z-2.9),(well,band),(38.55,band)])
# 背槽只能从顶面看到。插板时卡舌背面可外移 1.55 mm；左右各留约 1.4 mm。
frame=cut(frame,[port,sector(37,well,0,6,-42,30)]+
          [sector(37,POCKET_R,band,lip+1,a,16) for a in TABS])
assert POCKET_R-seat-FLEX_T>SNAP+2*LID_GAP and OUTER-POCKET_R>=2
# 弹片单独立起。卡尖下沿 45°，外缘接触高度为盖顶加余量，顶面斜坡引导装入。
tip=LID_D/2-SNAP
z0=TAB_ROOT_Z+TAB_EDGE_H
z1=z0+seat-tip
tab=section([(seat,band-.35),(seat+FLEX_T+.85,band-.35),(seat+FLEX_T,band+1.25),
             (seat+FLEX_T,z1+1.55),(seat+FLEX_T-.3,z1+1.85),(seat+.12,z1+1.85),
             (tip,z1+.25),(tip,z1),(seat,z0)],12,0)
# 上框底孔随沉孔内移，内侧用局部圆柱补强，避开板边和相邻按钮。
bosses=[cyl(2.4,rim+.4,7.6,*polar(BOLT_R,a)) for a in BOLTS]
fixed_frame=fuse(frame,bosses)
tabs=[rot(tab,a) for a in TABS]
frame=fuse(fixed_frame,tabs)
frame=cut(frame,[cyl(PILOT_D/2,rim-.5,7.4,*polar(BOLT_R,a)) for a in BOLTS])
frame=export(frame,'02_snap_frame')
lid=export(cyl(LID_D/2,LID_Z,LID_T).cut(cyl(SHAFT_HOLE/2,LID_Z-1,LID_T+2)),'03_clear_lid',False)
# 同半径试件包含一根完整卡舌、一处承台和一个真实底孔。
test=frame.common(sector(36,48,0,24,43,51)).removeSplitter()
test=export(test,'04_fit_test')
# DXF 仅保留两条原生圆，毫米制，切割时由加工方补偿切缝。
lines=['0','SECTION','2','HEADER','9','$ACADVER','1','AC1015','9','$INSUNITS','70','4','0','ENDSEC','0','SECTION','2','ENTITIES']
for i,d in enumerate([SHAFT_HOLE,LID_D]):
    lines.extend(['0','CIRCLE','5',str(20+i),'100','AcDbEntity','8','0','100','AcDbCircle','10','0','20','0','30','0','40',str(d/2)])
Path('parts/03_clear_lid.dxf').write_text('\n'.join(lines+['0','ENDSEC','0','EOF','']),encoding='ascii')

# 以下仅为装配参考件，不纳入打印。
usb=rounded(0,-37.395,PCB_T,8.94,7.35,3.2,1.48,'y').cut(rounded(0,-38.75,PCB_T+.32,8.34,6.8,2.56,1.24,'y'))
tongue=block(0,-38.05,PCB_T+1.32,6.65,5.1,.56)
sw=block(SWX,SWY,-3.5,3.5,8.5,3.5)
lever=block(SWX,SWY-1,-6.5,1.5,1.5,3)
sweep=block(SWX,SWY,-6.5,1.5,3.5,3)
plug=rounded(0,-48.1,-.8,15,14,8,1.6,'y')
heads=[]
head_z=BOTTOM+HEAD_RECESS
for a in BOLTS:
    x,y=polar(BOLT_R,a)
    head=cyl(SCREW_HEAD_D/2,head_z-SCREW_HEAD_H,SCREW_HEAD_H,x,y)
    head=head.makeFillet(.4,[e for e in head.Edges if e.BoundBox.ZMax<head_z-SCREW_HEAD_H+.1])
    heads.append(cut(head,[block(x,y,head_z-SCREW_HEAD_H-.1,2.6,.45,.8),
                           block(x,y,head_z-SCREW_HEAD_H-.1,.45,2.6,.8)]))
heads=Part.makeCompound(heads)

# 1503 为装配参考件。外径、轴和机身高度取自用户照片，其余细节只作示意。
motor_z=bb.ZLength
top=motor_z+MOTOR_H
R=MOTOR_D/2
mount_r=MOUNT_PITCH/math.sqrt(3)
flange=section([(0,motor_z),(6.9,motor_z),(7.3,motor_z+.4),
                (7.3,motor_z+1.65),(0,motor_z+1.65)])
flange=cut(flange,[cyl(.8,motor_z-.1,1.35,*polar(mount_r,a)) for a in (90,210,330)])
core=section([(0,motor_z+1.65),(8.05,motor_z+1.65),(8.05,top-2.35),
              (3.6,top-2.35),(3.6,top-1.1),(0,top-1.1)])
# 外转子端盖的四个圆角窗口、两组浅孔按照片布置，避开轴和绕组。
bell=section([(R-.55,motor_z+1.85),(R-.15,motor_z+1.85),(R,motor_z+2),
              (R,top-.38),(R-.38,top),(1.03,top),(1.03,top-.85),
              (R-.55,top-.85)])
slot=sector(3.75,7.65,top-1.3,top+.3,0,52)
slot=slot.makeFillet(1.1,[e for e in slot.Edges if e.BoundBox.ZLength>1.5])
bell=cut(bell,[rot(slot,a) for a in (45,135,225,315)]+
         [cyl(r,top-1.1,1.4,0,sgn*y) for sgn in [-1,1] for y,r in [(5.4,.68),(7.25,.43)]])
shaft=section([(0,top-1.1),(SHAFT_D/2,top-1.1),(SHAFT_D/2,top+SHAFT_L-.12),
               (SHAFT_D/2-.12,top+SHAFT_L),(0,top+SHAFT_L)])
# 独立同心铜线圈用于通过端盖窗口展示材质，不作为电磁绕组图。
coils=Part.makeCompound([Part.makeTorus(3.98+i*.42,.195,V(0,0,top-1.52)) for i in range(10)])
motor_parts=dict(flange=flange,core=core,bell=bell,shaft=shaft,coils=coils)
motor=Part.makeCompound(list(motor_parts.values()))
assert motor.isValid()
motor.exportStep('parts/05_motor_1503.step')
assert Part.read('parts/05_motor_1503.step').isValid()
print('motor',motor.BoundBox,'body gap',LID_Z-top,'shaft exposed',top+SHAFT_L-LID_Z-LID_T,
      'radial gap',(SHAFT_HOLE-SHAFT_D)/2,'lever clearance',sweep.BoundBox.ZMin-BOTTOM,
      'head clearance',heads.BoundBox.ZMin-BOTTOM,flush=True)
assert min(sweep.BoundBox.ZMin,heads.BoundBox.ZMin)>BOTTOM
assert 4.5 < SCREW_L-(rim-head_z) < 6.4
print('lever protrusion (+ outward)',BOTTOM-sweep.BoundBox.ZMin,'floor',FLOOR,
      'header gap',parts[31].BoundBox.ZMin-FLOOR,'bolt grip',rim-head_z,flush=True)
def no_overlap(a,b,label):
    # 分实体检查，避免原装配件相互接触导致复合布尔运算误报。
    volume=0
    for x in a.Solids:
        for y in b.Solids:
            if x.BoundBox.intersect(y.BoundBox):
                volume+=abs(x.common(y).Volume)
    print(label,round(volume,6),flush=True)
    assert volume<1e-4,(label,volume)
housing=Part.makeCompound([base,frame,lid])
# 两件外径须相同，底座任何位置都不能超过上框。整圈检查也覆盖沉孔外侧。
assert abs(base.BoundBox.XLength-frame.BoundBox.XLength)<1e-4
assert abs(base.cut(cyl(OUTER,BOTTOM-1,rim-BOTTOM+2)).Volume)<1e-5
wall_band=sector(43.9,44.4,rim,lip,0,360).cut(port)
base_band=sector(44.65,44.99,BOTTOM,rim,0,360).cut(port)
for strip,solid in [(wall_band,frame),(base_band,base)]:
    assert abs(strip.cut(solid).Volume)<1e-5
print('continuous walls except USB-C: OK',flush=True)
no_overlap(base,frame,'tray / frame')
# 用户指定 Ø79.9 的定位壁与 Ø80 盖板有 0.05 mm 单边过盈，
# 卡扣按图保留预紧。检查交集只出现在指定的定位面及卡尖。
wall_contact=fixed_frame.common(lid)
tab_contact=Part.makeCompound([t.common(lid) for t in tabs])
allowed_contact=sector(LID_WALL_R,LID_D/2+.01,LID_Z,LID_Z+LID_T,0,360)
assert wall_contact.Volume>0 and wall_contact.cut(allowed_contact).Volume<1e-4
assert tab_contact.Volume>0 and all(t.common(lid).Volume>0 for t in tabs)
assert abs(frame.common(lid).Volume-wall_contact.Volume-tab_contact.Volume)<1e-4
preload=LID_Z+LID_T-(z0+seat-LID_D/2)
assert 0<preload<POCKET_R-seat-FLEX_T
print('PMMA radial interference',LID_D/2-LID_WALL_R,
      'tab ramp axial preload',preload,'contact volumes',wall_contact.Volume,tab_contact.Volume,flush=True)
# 从真实 STEP 实体的圆边核对四处尺寸，避免仅检查参数值。
def has_circle_at(s,r,z):
    return any(hasattr(e.Curve,'Radius') and abs(e.Curve.Radius-r)<1e-5 and
               abs(e.Curve.Center.z-z)<1e-5 for e in s.Edges)
for shape,r,z in [(base,38,FLOOR),(base,38,0),(frame,38.55,band),
                  (frame,38.45,LID_Z-1),(frame,seat,z0),(frame,LID_WALL_R,LID_Z)]:
    assert has_circle_at(shape,r,z),(r,z)
assert abs(-FLOOR-10)<1e-6 and abs((LID_Z-1-band)-(8.8-1.001))<1e-6
assert abs(z0-band-10.2)<1e-6 and abs(2*LID_WALL_R-79.9)<1e-6
print('requested dimensions: 10.0 /',LID_Z-1-band,'/',z0-band,'/',2*LID_WALL_R,flush=True)
no_overlap(housing,pcb,'case / PCB')
no_overlap(housing,Part.makeCompound([usb,sw,sweep,plug,heads]),'case / reference parts')
no_overlap(pcb,plug,'plug / PCB')
# 按机身最大圆柱包络检查任意转角，轴孔另按最大相对游隙检查。
envelope=Part.makeCompound([cyl(R,motor_z,MOTOR_H),cyl(SHAFT_D/2,top,SHAFT_L)])
no_overlap(envelope,Part.makeCompound([base,frame]),'motor envelope / printed housing')
# 盖板对电机顶面是用户指定的接触。仅容许顶面处小于 0.002 mm 的名义重叠，
# 电机轴与盖板孔、其余电机与外壳仍分别检查，不将接触装配视为动态净空通过。
motor_lid_contact=envelope.common(lid)
assert -.002<=LID_Z-top<=.002
assert motor_lid_contact.Volume<=math.pi*R*R*.002
no_overlap(cyl(SHAFT_D/2,top,SHAFT_L),lid,'shaft / PMMA')
print('motor / PMMA nominal contact',LID_Z-top,motor_lid_contact.Volume,flush=True)
no_overlap(envelope,pcb,'motor envelope / PCB')
max_shift=well-bb.XLength/2+LID_GAP
print('radial gap after both nominal fits', (SHAFT_HOLE-SHAFT_D)/2-max_shift)
assert SHAFT_HOLE/2>SHAFT_D/2+max_shift
for n,p in enumerate(motor_parts.values()):
    for q in list(motor_parts.values())[n+1:]:
        assert abs(p.common(q).Volume)<1e-5

doc=App.newDocument('Player')
def obj(name,label,s):
    o=doc.addObject('Part::Feature',name)
    o.Label=label
    o.Shape=s
    return o
obj('Tray','01  底托',base)
obj('Frame','02  卡扣上框',frame)
obj('Clear','03  透明亚克力',lid)
obj('Board','PCB  嘉立创板框',parts[0])
obj('Parts','PCB  STEP 自带器件',Part.makeCompound(parts[7:]))
obj('TypeC','USB1  参考外形',Part.makeCompound([usb,tongue]))
obj('Switch','U9  背面安装参考',Part.makeCompound([sw,lever]))
group=doc.addObject('App::DocumentObjectGroup','Motor1503')
group.Label='1503  无刷电机（参考）'
for key,label in zip(motor_parts,['安装座','定子','外转子','输出轴','绕组示意']):
    group.addObject(obj(key.title(),label,motor_parts[key]))
obj('Heads','参考  螺钉头',heads)
doc.recompute()
doc.saveAs(str(ROOT/'Player.FCStd'))
Part.makeCompound([base,frame,lid]).exportStep('Housing.step')
Part.makeCompound([o.Shape for o in doc.Objects if hasattr(o,'Shape')]).exportStep('Player.step')
# 渲染用网格独立分组，方便预览中区分透明板和两种示意元件。
for name,s in dict(tray=base,frame=frame,glass=lid,pcb=parts[0],usb=usb,tongue=tongue,
    switch=sw,lever=lever,heads=heads,**motor_parts,
    caps=Part.makeCompound(parts[7:9]),buttons=Part.makeCompound(parts[25:27]),
    pins=parts[31],ic=Part.makeCompound([parts[i] for i in [24,27,50,51]]),
    smd=Part.makeCompound([parts[i] for i in list(range(9,24))+[28,29,30]+list(range(32,50))])).items():
    mesh(s,'work/view/'+name+'.stl',False)
print('OK',flush=True)



