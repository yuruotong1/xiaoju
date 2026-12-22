"""Visible, launch-to-record local recorder. No model, telemetry or background service."""
import fcntl
import json
import os
import shutil
import subprocess
import tempfile
import time
from datetime import datetime
from pathlib import Path
from urllib.parse import urlsplit, unquote

from PIL import Image, ImageChops
import AppKit as UI
import ApplicationServices as AX
import Quartz as Q
import objc
from categories import APPS, OTHER

ROOT=Path.home()/'Library'/'Application Support'/'XiaojuLocal'/'records'
INTERVAL=5.0
BLOCKED=('1password','bitwarden','keychainaccess','keepass','passwords','loginwindow','securityagent','systempreferences','lockscreen','authenticator')
PERMISSIONS='x-apple.systempreferences:com.apple.preference.security?Privacy_'

def local_name(raw):
    if not raw: return None
    try:
        doc=urlsplit(str(raw))
        if doc.scheme not in ('','file') or doc.netloc not in ('','localhost'): return None
        path=unquote(doc.path)
        if not path.startswith('/') or path.endswith('/'): return None
        return Path(path).name or None
    except (ValueError,TypeError): return None

def document(pid):
    if not AX.AXIsProcessTrusted(): return None
    app=AX.AXUIElementCreateApplication(pid)
    AX.AXUIElementSetMessagingTimeout(app,0.25)
    err,window=AX.AXUIElementCopyAttributeValue(app,AX.kAXFocusedWindowAttribute,None)
    if err or not window: return None
    AX.AXUIElementSetMessagingTimeout(window,0.25)
    err,doc=AX.AXUIElementCopyAttributeValue(window,AX.kAXDocumentAttribute,None)
    return None if err else local_name(doc)

def screen_ready():
    session=Q.CGSessionCopyCurrentDictionary()
    if not session or session.get('CGSSessionScreenIsLocked', False) or not session.get(Q.kCGSessionOnConsoleKey,False): return False
    return not Q.CGDisplayIsAsleep(Q.CGMainDisplayID())

def foreground():
    if not screen_ready(): return None
    app=UI.NSWorkspace.sharedWorkspace().frontmostApplication()
    if app is None or app.processIdentifier()==os.getpid(): return None
    bundle=(app.bundleIdentifier() or '').lower()
    if not bundle or any(part in bundle for part in BLOCKED): return None
    return app.processIdentifier(), APPS.get(bundle,OTHER)

def grab(temp):
    subprocess.run(['/usr/sbin/screencapture','-x','-m','-t','jpg',str(temp)],check=True,
                   stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=4)
    with Image.open(temp) as im:
        im.draft('RGB',(256,160))
        return im.convert('RGB').resize((256,160),Image.Resampling.BILINEAR)

def difference(before,after):
    if before is None: return 1.0
    # Ignore menu bar clock and minor JPEG noise.
    diff=ImageChops.difference(before,after).crop((0,5,256,160))
    r,g,b=diff.split()
    hist=ImageChops.lighter(r,ImageChops.lighter(g,b)).histogram()
    return sum(hist[20:])/sum(hist)

class Session:
    def __init__(self,folder):
        self.folder=folder
        self.id='session-'+str(time.time_ns())
        self.log=folder/(self.id+'.jsonl')
        self.last=None
        self.image=None
        self.count=0
    def sample(self):
        active=foreground()
        if not active: return
        if not Q.CGPreflightScreenCaptureAccess(): raise PermissionError('屏幕录制权限不可用')
        if shutil.disk_usage(self.folder).free<2*1024**3: raise OSError('可用磁盘空间不足 2 GiB')
        pid,tag=active
        try: name=document(pid)
        except (objc.error,ValueError,TypeError): name=None
        if foreground()!=active: return
        stamp=datetime.now().astimezone().isoformat(timespec='milliseconds')
        with tempfile.TemporaryDirectory(dir=self.folder,prefix='.capture-') as tmp:
            temp=Path(tmp)/'frame.jpg'
            preview=grab(temp)
            if foreground()!=active: return
            delta=difference(self.last,preview)
            changed=delta>=0.005
            previous=self.image
            if changed:
                relative=f'{self.id}/{self.count:06}.jpg'
                dest=self.folder/relative
                dest.parent.mkdir(exist_ok=True,mode=0o700)
                temp.chmod(0o600)
                temp.replace(dest)
                self.image=relative
            row=dict(time=stamp,category=tag,filename=name,screenshot=self.image,
                     new_frame=changed,change_ratio=round(delta,5))
            try:
                with self.log.open('a',encoding='utf8') as f:
                    f.write(json.dumps(row,ensure_ascii=False)+'\n')
            except OSError:
                if changed:
                    dest.unlink(missing_ok=True)
                    self.image=previous
                raise
            if changed: self.last=preview
            self.count+=1

def alert(title,details,*buttons):
    UI.NSApplication.sharedApplication().activateIgnoringOtherApps_(True)
    box=UI.NSAlert.alloc().init()
    box.setMessageText_(title)
    box.setInformativeText_(details)
    for b in buttons: box.addButtonWithTitle_(b)
    return int(box.runModal())-int(UI.NSAlertFirstButtonReturn)

def settings(panel):
    UI.NSWorkspace.sharedWorkspace().openURL_(UI.NSURL.URLWithString_(PERMISSIONS+panel))

SIZE=64
POSITION='XiaojuPositionV1'

def visible_origin(point):
    # Only constrain after a drag, so the orange can cross between displays.
    bounds=[s.visibleFrame() for s in UI.NSScreen.screens()]
    if point is None:
        frame=UI.NSScreen.mainScreen().visibleFrame()
        return (UI.NSMaxX(frame)-SIZE-24,UI.NSMinY(frame)+52)
    x,y=point
    choices=[(max(UI.NSMinX(b),min(x,UI.NSMaxX(b)-SIZE)),
              max(UI.NSMinY(b),min(y,UI.NSMaxY(b)-SIZE))) for b in bounds]
    return min(choices,key=lambda p:(x-p[0])**2+(y-p[1])**2)

class OrangeView(UI.NSView):
    def acceptsFirstMouse_(self,event): return True
    def isOpaque(self): return False
    def drawRect_(self,dirty):
        self.picture.drawInRect_fromRect_operation_fraction_(
            self.bounds(),UI.NSZeroRect,UI.NSCompositingOperationSourceOver,1.0)
        if self.recording:
            badge=UI.NSBezierPath.bezierPathWithRoundedRect_xRadius_yRadius_(((15,1),(34,15)),7.5,7.5)
            UI.NSColor.colorWithSRGBRed_green_blue_alpha_(0.81,0.08,0.10,1.0).setFill()
            badge.fill()
            UI.NSColor.whiteColor().setStroke()
            badge.setLineWidth_(1.2)
            badge.stroke()
            title=UI.NSAttributedString.alloc().initWithString_attributes_('REC',{
                UI.NSFontAttributeName:UI.NSFont.boldSystemFontOfSize_(10),
                UI.NSForegroundColorAttributeName:UI.NSColor.whiteColor()})
            title.drawAtPoint_(((SIZE-title.size().width)*0.5,8.5-title.size().height*0.5))
    def mouseDown_(self,event):
        self.anchor=UI.NSEvent.mouseLocation()
        self.origin=self.window().frame().origin
        self.moved=False
    def mouseDragged_(self,event):
        p=UI.NSEvent.mouseLocation()
        dx,dy=p.x-self.anchor.x,p.y-self.anchor.y
        if not self.moved and dx*dx+dy*dy<16: return
        self.moved=True
        self.window().setFrameOrigin_((self.origin.x+dx,self.origin.y+dy))
    def mouseUp_(self,event):
        if self.moved:
            pt=visible_origin(self.window().frame().origin)
            self.window().setFrameOrigin_(pt)
            UI.NSUserDefaults.standardUserDefaults().setObject_forKey_(list(pt),POSITION)
        else: self.popup_(event)
    def rightMouseDown_(self,event): self.popup_(event)
    def popup_(self,event):
        self.owner.menu.popUpMenuPositioningItem_atLocation_inView_(None,(SIZE-6,SIZE-6),self)
    def accessibilityPerformPress(self):
        self.popup_(None)
        return True

class Recorder(UI.NSObject):
    def applicationDidFinishLaunching_(self,note):
        self.timer=None
        self.session=None
        app=UI.NSApplication.sharedApplication()
        menubar=UI.NSMenu.alloc().init()
        item=menubar.addItemWithTitle_action_keyEquivalent_('小橘',None,'')
        appmenu=UI.NSMenu.alloc().initWithTitle_('小橘')
        appmenu.addItemWithTitle_action_keyEquivalent_('显示小橘','bringForward:','0').setTarget_(self)
        appmenu.addItemWithTitle_action_keyEquivalent_('退出小橘','terminate:','q')
        item.setSubmenu_(appmenu)
        app.setMainMenu_(menubar)
        saved=UI.NSUserDefaults.standardUserDefaults().arrayForKey_(POSITION)
        point=visible_origin(saved if saved and len(saved)==2 else None)
        w=UI.NSPanel.alloc().initWithContentRect_styleMask_backing_defer_(
            (point,(SIZE,SIZE)),UI.NSWindowStyleMaskBorderless|UI.NSWindowStyleMaskNonactivatingPanel,
            UI.NSBackingStoreBuffered,False)
        self.window=w
        w.setTitle_('小橘')
        w.setReleasedWhenClosed_(False)
        w.setOpaque_(False)
        w.setBackgroundColor_(UI.NSColor.clearColor())
        w.setHasShadow_(False)
        w.setHidesOnDeactivate_(False)
        w.setFloatingPanel_(True)
        w.setLevel_(UI.NSFloatingWindowLevel)
        w.setCollectionBehavior_(UI.NSWindowCollectionBehaviorCanJoinAllSpaces|
                                 UI.NSWindowCollectionBehaviorFullScreenAuxiliary|
                                 UI.NSWindowCollectionBehaviorIgnoresCycle)
        self.pet=OrangeView.alloc().initWithFrame_(((0,0),(SIZE,SIZE)))
        self.pet.owner=self
        self.pet.recording=False
        self.pet.picture=UI.NSImage.alloc().initWithContentsOfFile_(str(Path(__file__).with_name('orange.png')))
        if not self.pet.picture: self.pet.picture=app.applicationIconImage()
        self.pet.setAccessibilityElement_(True)
        self.pet.setAccessibilityRole_(UI.NSAccessibilityButtonRole)
        w.setContentView_(self.pet)
        self.menu=UI.NSMenu.alloc().initWithTitle_('小橘')
        self.stateItem=self.menu.addItemWithTitle_action_keyEquivalent_('检查录制状态…',None,'')
        self.accessItem=self.menu.addItemWithTitle_action_keyEquivalent_('允许屏幕录制…','allowRecording:','')
        self.accessItem.setTarget_(self)
        self.menu.addItem_(UI.NSMenuItem.separatorItem())
        self.menu.addItemWithTitle_action_keyEquivalent_('打开记录文件夹','showFiles:','').setTarget_(self)
        self.files=self.menu.addItemWithTitle_action_keyEquivalent_('允许读取文件名…','allowNames:','')
        self.files.setTarget_(self)
        self.files.setHidden_(bool(AX.AXIsProcessTrusted()))
        self.menu.addItem_(UI.NSMenuItem.separatorItem())
        self.menu.addItemWithTitle_action_keyEquivalent_('退出小橘','terminate:','q')
        self.item=UI.NSStatusBar.systemStatusBar().statusItemWithLength_(UI.NSVariableStatusItemLength)
        self.item.setMenu_(self.menu)
        self.state=None
        self.locked=False
        self.displayState_('waiting')
        center=UI.NSWorkspace.sharedWorkspace().notificationCenter()
        for event in (UI.NSWorkspaceWillSleepNotification,UI.NSWorkspaceSessionDidResignActiveNotification,UI.NSWorkspaceScreensDidSleepNotification):
            center.addObserver_selector_name_object_(self,'suspend:',event,None)
        notices=UI.NSDistributedNotificationCenter.defaultCenter()
        notices.addObserver_selector_name_object_(self,'lockScreen:','com.apple.screenIsLocked',None)
        notices.addObserver_selector_name_object_(self,'unlockScreen:','com.apple.screenIsUnlocked',None)
        UI.NSNotificationCenter.defaultCenter().addObserver_selector_name_object_(
            self,'reposition:',UI.NSApplicationDidChangeScreenParametersNotification,None)
        self.bringForward_(None)
        if not Q.CGPreflightScreenCaptureAccess():
            Q.CGRequestScreenCaptureAccess()
        self.timer=UI.NSTimer.scheduledTimerWithTimeInterval_target_selector_userInfo_repeats_(
            INTERVAL,self,'tick:',None,True)
        self.refresh_(False)
    def allowNames_(self,sender):
        if not AX.AXIsProcessTrusted():
            AX.AXIsProcessTrustedWithOptions({AX.kAXTrustedCheckOptionPrompt:True})
            settings('Accessibility')
        self.files.setHidden_(bool(AX.AXIsProcessTrusted()))
    def reposition_(self,note):
        self.window.setFrameOrigin_(visible_origin(self.window.frame().origin))
    def bringForward_(self,sender):
        self.reposition_(None)
        self.window.orderFrontRegardless()
    def applicationShouldHandleReopen_hasVisibleWindows_(self,app,visible):
        self.bringForward_(None)
        return True
    def showFiles_(self,sender):
        UI.NSWorkspace.sharedWorkspace().openURL_(UI.NSURL.fileURLWithPath_(str(ROOT)))
    def allowRecording_(self,sender):
        if not Q.CGPreflightScreenCaptureAccess():
            settings('ScreenCapture')
        self.refresh_(False)
    def displayState_(self,state):
        if self.state==state: return
        self.state=state
        on=state=='active'
        label={'active':'正在记录 · 每 5 秒检查主屏','waiting':'屏幕不可用 · 恢复后继续',
               'permission':'未记录 · 需要屏幕录制权限','storage':'磁盘空间不足 · 自动重试',
               'error':'暂时无法记录 · 自动重试'}[state]
        self.pet.recording=on
        self.item.button().setTitle_('🔴 REC' if on else '🍊 !')
        self.stateItem.setTitle_(label)
        self.accessItem.setHidden_(state!='permission')
        self.pet.setToolTip_(label+'，点击打开菜单，退出小橘即可停止')
        self.pet.setAccessibilityLabel_('小橘，'+label)
        self.item.button().setToolTip_('小橘 · '+label)
        self.pet.setNeedsDisplay_(True)
    def suspend_(self,note):
        self.session=None
        self.displayState_('waiting')
    def lockScreen_(self,note):
        self.locked=True
        self.suspend_(note)
    def unlockScreen_(self,note):
        self.locked=False
    def refresh_(self,sample):
        try:
            if self.locked or not screen_ready():
                self.suspend_(None)
                return
            if not Q.CGPreflightScreenCaptureAccess():
                self.session=None
                self.displayState_('permission')
                return
            if shutil.disk_usage(ROOT).free<2*1024**3:
                self.session=None
                self.displayState_('storage')
                return
            trusted=bool(AX.AXIsProcessTrusted())
            if self.files.isHidden()!=trusted: self.files.setHidden_(trusted)
            if self.session is None: self.session=Session(ROOT)
            if self.state in ('error','storage') and not sample: return
            if sample: self.session.sample()
            self.displayState_('active')
        except Exception:
            # No private information in the status; a fresh frame starts each retry.
            self.session=None
            self.displayState_('error')
    def tick_(self,timer):
        if timer is not None and timer==self.timer:
            self.refresh_(True)
    def applicationWillTerminate_(self,note):
        if self.timer is not None: self.timer.invalidate()
        self.timer=None
        self.session=None

if __name__=='__main__':
    os.umask(0o077)
    ROOT.mkdir(parents=True,exist_ok=True,mode=0o700)
    lock=(ROOT/'.lock').open('a')
    app=UI.NSApplication.sharedApplication()
    app.setActivationPolicy_(UI.NSApplicationActivationPolicyRegular)
    try: fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
    except BlockingIOError:
        alert('已有小橘在运行','请点程序坞中的小橘图标，或退出旧版后重试。','知道了')
        raise SystemExit
    controller=Recorder.alloc().init()
    app.setDelegate_(controller)
    app.run()
