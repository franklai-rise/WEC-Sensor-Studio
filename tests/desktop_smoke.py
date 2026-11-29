"""Drive the actual WinForms executable. No COM port is opened. Requires pywin32 and Pillow."""
import argparse
import ctypes
from pathlib import Path
import subprocess
import tempfile
import time
import win32api
import win32con as C
import win32gui as G
import win32process
import win32ui
from PIL import Image


def wait(get, title, limit=12):
    end = time.monotonic() + limit
    while time.monotonic() < end:
        v = get()
        if v:
            return v
        time.sleep(.07)
    raise RuntimeError('Timed out: ' + title)


def owned(pid):
    rows = []
    G.EnumWindows(lambda w, _: rows.append(w) if G.IsWindowVisible(w) and win32process.GetWindowThreadProcessId(w)[1] == pid else None, None)
    return rows


def children(w):
    rows = []
    G.EnumChildWindows(w, lambda h, _: rows.append(h) if G.IsWindowVisible(h) else None, None)
    return rows


def text(h):
    n = G.SendMessage(h, C.WM_GETTEXTLENGTH) + 1
    buf = ctypes.create_unicode_buffer(n)
    ctypes.windll.user32.SendMessageW(h, C.WM_GETTEXT, n, ctypes.byref(buf))
    return buf.value


def control(w, name):
    return next((h for h in children(w) if text(h) == name), None)


def click(w, name):
    h = wait(lambda: control(w, name), name)
    if not G.IsWindowEnabled(h):
        raise RuntimeError('Disabled: ' + name)
    G.PostMessage(h, C.BM_CLICK, 0, 0)


def texts(w):
    return [text(h) for h in children(w)]


def capture(w, path):
    left, top, r, b = G.GetWindowRect(w)
    width, height = r-left, b-top
    hdc = G.GetWindowDC(w); src = win32ui.CreateDCFromHandle(hdc); dst = src.CreateCompatibleDC()
    bmp = win32ui.CreateBitmap(); bmp.CreateCompatibleBitmap(src, width, height)
    prev = dst.SelectObject(bmp)
    try:
        if not ctypes.windll.user32.PrintWindow(w, dst.GetSafeHdc(), 2):
            raise RuntimeError('PrintWindow failed')
        im = Image.frombuffer('RGB', (width,height), bmp.GetBitmapBits(True), 'raw', 'BGRX', 0, 1)
        if not im.getbbox(): raise RuntimeError('Window did not render')
        if path is not None: im.save(path)
        return im.copy()
    finally:
        dst.SelectObject(prev); G.DeleteObject(bmp.GetHandle()); dst.DeleteDC(); src.DeleteDC(); G.ReleaseDC(w, hdc)


def segmented_click(w, label, index, count=2):
    # The 单列/双列 selector is one custom-painted control with no window text; it sits right of its label.
    lab = wait(lambda: control(w, label), label)
    l, t, r, b = G.GetWindowRect(lab); y = (t + b) // 2; x = r + 26
    target = next((h for h in children(w) if (lambda R: R[0] <= x < R[2] and R[1] <= y < R[3])(G.GetWindowRect(h)) and h != lab), None)
    if target is None: raise RuntimeError('segmented selector missing next to ' + label)
    tl, tt, tr, tb = G.GetWindowRect(target); sx = tl + int((tr - tl) * (index + 0.5) // count); sy = (tt + tb) // 2
    G.SendMessage(target, C.WM_LBUTTONDOWN, C.MK_LBUTTON, win32api.MAKELONG(sx - tl, sy - tt))
    G.SendMessage(target, C.WM_LBUTTONUP, 0, win32api.MAKELONG(sx - tl, sy - tt)); time.sleep(.12)


def listbox_first(w):
    h = wait(lambda: next((c for c in children(w) if 'LISTBOX' in G.GetClassName(c).upper()), None), 'note list')
    n = G.SendMessage(h, C.LB_GETCOUNT, 0, 0)
    if n <= 0: return ''
    buf = ctypes.create_unicode_buffer(256)
    ctypes.windll.user32.SendMessageW(h, C.LB_GETTEXT, 0, ctypes.byref(buf))
    return buf.value


def type_text(w, text):
    h = wait(lambda: next((c for c in children(w) if 'EDIT' in G.GetClassName(c).upper()), None), 'note editor')
    G.SendMessage(h, C.WM_SETTEXT, 0, text)


def select_combo(w, current, index):
    # Send the ordinary selection notification to the parent after selecting its actual native control.
    for h in children(w):
        if 'COMBOBOX' not in G.GetClassName(h).upper(): continue
        k = G.SendMessage(h, C.CB_GETCURSEL,0,0)
        if k < 0: continue
        buf = ctypes.create_unicode_buffer(128)
        ctypes.windll.user32.SendMessageW(h, C.CB_GETLBTEXT, k, ctypes.byref(buf))
        if buf.value != current: continue
        G.SendMessage(h,C.CB_SETCURSEL,index,0)
        G.SendMessage(G.GetParent(h),C.WM_COMMAND,win32api.MAKELONG(G.GetDlgCtrlID(h),C.CBN_SELCHANGE),h)
        return
    raise RuntimeError('Layout selector missing: '+current)


def verify_drag(w):
    leaves=[h for h in children(w) if not G.GetWindow(h, C.GW_CHILD)]
    def area(h):
        _,_,width,height=G.GetClientRect(h);return width*height
    canvas=max(leaves,key=area);_,_,width,height=G.GetClientRect(canvas)
    left,top=G.ClientToScreen(canvas,(0,0)); wx,wy,_,_=G.GetWindowRect(w)
    def pixel(im,x,y): return im.getpixel((left-wx+x,top-wy+y))[:3]
    def drag(x,y,x2,y2):
        G.SendMessage(canvas,C.WM_LBUTTONDOWN,C.MK_LBUTTON,win32api.MAKELONG(x,y));G.SendMessage(canvas,C.WM_MOUSEMOVE,C.MK_LBUTTON,win32api.MAKELONG(x2,y2));
        G.SendMessage(canvas,C.WM_LBUTTONUP,0,win32api.MAKELONG(x2,y2));time.sleep(.10)
    wash=(32,32,35);x=width//2;y=height//4;x2=int(width*.62)
    if pixel(capture(w,None),x,y)!=wash: raise RuntimeError('expected a column divider')
    drag(x,y,x2,y);image=capture(w,None)
    if pixel(image,x,y)==wash or not any(pixel(image,i,y)==wash for i in range(x2-8,x2+9)): raise RuntimeError('column drag did not resize the two plots')
    # Header exchange moves the orange calculated trace into the first (formerly blue) panel.
    drag(42,14,42,height//2+35);after=capture(w,None)
    def orange(im): return any(pixel(im,ix,iy)==(217,160,91) for ix in range(11,30) for iy in range(12,22))
    if not orange(after): raise RuntimeError('title drag did not exchange channels')
    drag(42,14,42,height//2+35);drag(x2+2,y,x,y)


def main():
    ap = argparse.ArgumentParser(); ap.add_argument('exe', type=Path); ap.add_argument('--screenshot', type=Path); args = ap.parse_args()
    try: ctypes.windll.user32.SetProcessDPIAware()
    except OSError: pass
    shot=args.screenshot or Path(tempfile.gettempdir())/'wec_smoke.png'
    p=subprocess.Popen([str(args.exe.resolve())]); w=None
    try:
        w=wait(lambda: next((h for h in owned(p.pid) if 'WEC Sensor Studio 1.2' in G.GetWindowText(h)),None),'desktop workbench')
        if control(w,'深色模式'): click(w,'深色模式')  # force dark so color checks below are deterministic
        click(w,'开始测试')
        wait(lambda: any('模拟测试' in s and '正在记录' in s for s in texts(w)), 'simulated recording')
        wait(lambda: any('rad/m' in s for s in texts(w)), 'valid measured RAO after four cycles',18)
        click(w,'暂停显示');wait(lambda: control(w,'恢复显示'),'frozen chart')
        rows=lambda: next((s for s in texts(w) if ' 行 ' in s),'')
        a=rows();wait(lambda: rows() and a!=rows(),'CSV recording continues behind frozen view')
        segmented_click(w,'排版',1);click(w,'波面高程');segmented_click(w,'排版',0);click(w,'波面高程');time.sleep(.15);segmented_click(w,'排版',1);verify_drag(w)
        # Hand-written notes: mark the moment first, type later, and keep the reference after more samples arrive.
        click(w,'实验记录');wait(lambda: control(w,'记下此刻 (F8)'),'notes panel open')
        click(w,'记下此刻 (F8)');type_text(w,'编码器接头有松动');click(w,'保存 (Ctrl+Enter)')
        wait(lambda: '接头有松动' in listbox_first(w), 'note appears in the log')
        click(w,'恢复显示');wait(lambda: control(w,'暂停显示'),'resume chart')
        # Show enough periods to fill the screen and make the aliased shared-time traces inspectable.
        select_combo(w,'20 s',0);time.sleep(.35);click(w,'暂停显示');wait(lambda: control(w,'恢复显示'),'snapshot hold');time.sleep(.18);capture(w,shot)
        # Theme toggle: header paper must turn white, then return to dark.
        cx,cy=G.ClientToScreen(w,(0,0)); wx,wy,_,_=G.GetWindowRect(w)
        def header_pixel(im): return im.getpixel((cx-wx+70,cy-wy+30))[:3]
        if header_pixel(capture(w,None))==(255,255,255): raise RuntimeError('expected dark start')
        click(w,'浅色模式');wait(lambda: control(w,'深色模式'),'light theme applied');time.sleep(.25)
        light=capture(w,None)
        if header_pixel(light)!=(255,255,255): raise RuntimeError('light theme did not repaint header')
        if shot: capture(w,Path(str(shot).replace('.png','-light.png')))
        click(w,'深色模式');wait(lambda: control(w,'浅色模式'),'dark theme restored');time.sleep(.25)
        if header_pixel(capture(w,None))==(255,255,255): raise RuntimeError('dark theme did not repaint header')
        print('UI true metrics:', ' | '.join(s for s in texts(w) if s.endswith((' rad/m',' %',' W',' J'))))
        click(w,'结束试次'); wait(lambda: control(w,'回看完整试次'),'durable stop')
        click(w,'回看完整试次');wait(lambda: any('回看' in s and '模拟测试' in s for s in texts(w)),'re-open trial and recognize its provenance')
        select_combo(w,'6 s',5);wait(lambda:any('rad/m' in s for s in texts(w)), 'whole-record wave analysis')
        click(w,'连接设备…');d=wait(lambda: next((h for h in owned(p.pid) if h!=w and 'Modbus' in G.GetWindowText(h)),None),'real configuration without opening a device')
        if not any('C' in s and ('端口' in s or '波高' in s) for s in texts(d)): raise RuntimeError('optional wave-gauge port not exposed')
        G.PostMessage(d,C.WM_CLOSE,0,0);wait(lambda: G.IsWindowEnabled(w),'configuration cancelled')
        click(w,'新试次设置…');d=wait(lambda: next((h for h in owned(p.pid) if h!=w and '新试次' in G.GetWindowText(h)),None),'two-channel test settings')
        click(d,'同时生成已知的入射规则波');click(d,'应用设置');wait(lambda: G.IsWindowEnabled(w),'test source applied')
        click(w,'开始测试');wait(lambda: any(s.endswith(' J') for s in texts(w)),'mechanical energy without a gauge')
        if any(s.endswith((' rad/m',' %')) for s in texts(w)): raise RuntimeError('wave metric shown without a gauge')
        click(w,'结束试次');wait(lambda: control(w,'回看完整试次'),'second run closed')
        G.PostMessage(w,C.WM_CLOSE,0,0);p.wait(8)
        if p.returncode: raise RuntimeError('Desktop process exited with %s'%p.returncode)
        print('PASS desktop: test, record while frozen, layout, channel toggle, review, hardware setup. Screenshot:',shot)
    except Exception:
        if w and G.IsWindow(w):
            print('Workbench:',texts(w)); print('Windows:',[G.GetWindowText(h) for h in owned(p.pid)])
        raise
    finally:
        if p.poll() is None: p.terminate();p.wait(5)

if __name__=='__main__': main()
