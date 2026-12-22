from unittest.mock import patch,MagicMock
import AppKit as ui, record as r, tempfile
from pathlib import Path
app=ui.NSApplication.sharedApplication()
app.setActivationPolicy_(ui.NSApplicationActivationPolicyAccessory)
c=r.Recorder.alloc().init()
with tempfile.TemporaryDirectory() as test,patch.object(r,'ROOT',Path(test)),patch.object(r,'screen_ready',return_value=True) as screen,patch.object(r.Q,'CGPreflightScreenCaptureAccess',return_value=False) as granted,patch.object(r.Q,'CGRequestScreenCaptureAccess',return_value=False) as ask,patch.object(r.AX,'AXIsProcessTrusted',return_value=False),patch.object(r.Session,'sample') as sample:
    c.applicationDidFinishLaunching_(None)
    timer=c.timer
    assert c.state=='permission' and ask.call_count==1 and timer.isValid()
    c.tick_(timer)
    assert not sample.called and not c.pet.recording
    granted.return_value=True
    c.tick_(timer)
    assert c.pet.recording and sample.call_count==1
    with patch.object(c,'menu',MagicMock()) as menu:
        c.pet.mouseDown_(None)
        c.pet.mouseUp_(None)
        c.pet.accessibilityPerformPress()
        c.pet.rightMouseDown_(None)
        assert menu.popUpMenuPositioningItem_atLocation_inView_.call_count==3 and c.pet.recording
    with patch.object(r,'UI',wraps=ui) as fake:
        fake.NSWorkspace.sharedWorkspace.return_value=MagicMock()
        fake.NSURL.fileURLWithPath_.return_value=None
        c.showFiles_(None)
        assert c.pet.recording
    c.lockScreen_(None)
    c.tick_(timer)
    assert c.state=='waiting' and sample.call_count==1
    c.unlockScreen_(None)
    c.tick_(timer)
    assert c.state=='active' and sample.call_count==2
    screen.return_value=False
    c.suspend_(None)
    c.tick_(timer)
    assert sample.call_count==2 and c.timer.isValid()
    screen.return_value=True
    c.tick_(timer)
    assert sample.call_count==3 and c.pet.recording
    sample.side_effect=OSError('simulated failure')
    c.tick_(timer)
    assert c.state=='error'
    sample.side_effect=None
    c.tick_(timer)
    assert c.pet.recording
    with patch.object(r.shutil,'disk_usage',return_value=MagicMock(free=0)):
        c.tick_(timer)
        assert c.state=='storage' and not c.pet.recording
    c.tick_(timer)
    assert c.pet.recording
    granted.return_value=False
    c.tick_(timer)
    assert c.state=='permission' and ask.call_count==1
    granted.return_value=True
    ui.NSRunLoop.currentRunLoop().runUntilDate_(ui.NSDate.dateWithTimeIntervalSinceNow_(5.3))
    assert c.pet.recording
    c.applicationWillTerminate_(None)
    assert not timer.isValid()
    print('permission, menu, files, lock, sleep, failure, disk space, 5s retry, termination passed')
