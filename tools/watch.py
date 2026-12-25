#!/usr/bin/env python3
"""A window that shows what the invisible test game (run-headless.sh) is doing.

It only looks: no input reaches the game. It stays open while the game is stopped and started again, and finds
the new one by itself. A line below the picture says what is being tested (the file watch.txt in the dev folder).
"""
import ctypes, os, struct, subprocess, sys, threading, time

FPS = 12


def grab():
    """Runs inside the test session: writes the picture of its largest window to stdout, again and again."""
    x = ctypes.CDLL("libX11.so.6")
    P, UL, I, U = ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_uint

    class Attributes(ctypes.Structure):
        _fields_ = [("x", I), ("y", I), ("width", I), ("height", I), ("border", I), ("depth", I), ("visual", P), ("root", UL), ("cls", I),
                    ("bg", I), ("wg", I), ("backing", I), ("planes", UL), ("pixel", UL), ("save", I), ("colormap", UL), ("installed", I),
                    ("map_state", I), ("rest", ctypes.c_long * 8)]

    class Image(ctypes.Structure):
        _fields_ = [("width", I), ("height", I), ("xoffset", I), ("format", I), ("data", P), ("byte_order", I), ("unit", I), ("bit_order", I),
                    ("pad", I), ("depth", I), ("stride", I), ("bits", I), ("rest", ctypes.c_long * 16)]

    Handler = ctypes.CFUNCTYPE(I, P, P)
    ignore = Handler(lambda d, e: 0)  # a window can go away while it is looked at
    x.XSetErrorHandler(ignore)
    x.XOpenDisplay.restype = P
    x.XDefaultRootWindow.argtypes, x.XDefaultRootWindow.restype = [P], UL
    x.XQueryTree.argtypes = [P, UL, ctypes.POINTER(UL), ctypes.POINTER(UL), ctypes.POINTER(ctypes.POINTER(UL)), ctypes.POINTER(U)]
    x.XGetWindowAttributes.argtypes = [P, UL, ctypes.POINTER(Attributes)]
    x.XGetImage.argtypes, x.XGetImage.restype = [P, UL, I, I, U, U, UL, I], ctypes.POINTER(Image)
    x.XDestroyImage.argtypes = [ctypes.POINTER(Image)]
    x.XFree.argtypes = [P]
    display = x.XOpenDisplay(b":0")
    if not display:
        sys.exit("no display")

    def children(w):
        a, b, kids, n = UL(), UL(), ctypes.POINTER(UL)(), U()
        if not x.XQueryTree(display, w, a, b, kids, n):
            return []
        found = [kids[i] for i in range(n.value)]
        if kids:
            x.XFree(kids)
        return found

    def largest():
        best = (0, None, None)
        todo = children(x.XDefaultRootWindow(display))
        for w in todo:
            a = Attributes()
            if not x.XGetWindowAttributes(display, w, a) or a.map_state != 2 or a.cls != 1:
                continue
            if a.width * a.height > best[0] and a.width >= 300 and a.height >= 200:
                best = (a.width * a.height, w, (a.width, a.height))
        return best[1:]

    out, looked, window = sys.stdout.buffer, 0, None
    while True:
        start = time.monotonic()
        if window is None or start - looked > 1:
            (window, size), looked = largest(), start
        if window:
            image = x.XGetImage(display, window, 0, 0, size[0], size[1], 0xFFFFFFFF, 2)
            if image:
                i = image.contents
                if i.bits == 32:
                    out.write(struct.pack("<III", i.width, i.height, i.stride) + ctypes.string_at(i.data, i.stride * i.height))
                    out.flush()
                x.XDestroyImage(image)
            else:
                window = None
        time.sleep(max(0.01, 1 / FPS - (time.monotonic() - start)))


def session():
    """The process id of the test game's own KWin, or None. Nothing else on this computer has a socket of this name."""
    for p in os.listdir("/proc"):
        if p.isdigit():
            try:
                args = open(f"/proc/{p}/cmdline", "rb").read().split(b"\0")
            except OSError:
                continue
            if args[0].endswith(b"kwin_wayland") and b"vrss-test" in args:
                return int(p)
    return None


def show():
    import gi
    gi.require_version("Gtk", "3.0")
    from gi.repository import GLib, Gtk
    import cairo

    note = os.path.join(os.environ.get("XDG_DATA_HOME", os.path.expanduser("~/.local/share")), "vrss_dev", "watch.txt")
    now = {"frame": None, "state": "Waiting for the test game", "at": 0.0}
    window = Gtk.Window(title="V Rising split screen: test game (view only)")
    window.set_default_size(1280, 752)
    window.set_focus_on_map(False)
    box, area, line = Gtk.Box(orientation=Gtk.Orientation.VERTICAL), Gtk.DrawingArea(), Gtk.Label(xalign=0, margin=6)
    line.set_ellipsize(3)
    box.pack_start(area, True, True, 0)
    box.pack_start(line, False, False, 0)
    window.add(box)

    def draw(widget, c):
        c.set_source_rgb(0, 0, 0)
        c.paint()
        if now["frame"]:
            w, h, stride, data = now["frame"]
            picture = cairo.ImageSurface.create_for_data(data, cairo.FORMAT_RGB24, w, h, stride)
            aw, ah = widget.get_allocated_width(), widget.get_allocated_height()
            s = min(aw / w, ah / h)
            c.translate((aw - w * s) / 2, (ah - h * s) / 2)
            c.scale(s, s)
            c.set_source_surface(picture, 0, 0)
            c.paint_with_alpha(1 if time.monotonic() - now["at"] < 3 else 0.35)

    area.connect("draw", draw)

    def tell():
        try:
            what = open(note).read().strip().replace("\n", " ")
        except OSError:
            what = ""
        state = now["state"] if time.monotonic() - now["at"] > 3 else "Running"
        line.set_text(state + (":  " + what if what else ""))
        area.queue_draw()
        return True

    def follow():
        while True:
            pid = session()
            if pid is None:
                now["state"] = "The test game is stopped; waiting for the next start"
                time.sleep(1)
                continue
            now["state"] = "The test game is starting"
            helper = subprocess.Popen(["nsenter", "-t", str(pid), "-U", "-m", "-n", "--preserve-credentials", sys.executable, os.path.abspath(__file__), "--grab"],
                                      stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, stdin=subprocess.DEVNULL)
            try:
                while True:
                    head = helper.stdout.read(12)
                    if len(head) < 12:
                        break
                    w, h, stride = struct.unpack("<III", head)
                    data = bytearray(helper.stdout.read(stride * h))
                    if len(data) < stride * h:
                        break
                    now["frame"], now["at"] = (w, h, stride, data), time.monotonic()
                    GLib.idle_add(area.queue_draw)
            finally:
                helper.kill()
                helper.wait()
            time.sleep(1)

    GLib.timeout_add(500, tell)
    window.connect("destroy", Gtk.main_quit)
    window.show_all()
    threading.Thread(target=follow, daemon=True).start()
    Gtk.main()


if __name__ == "__main__":
    grab() if "--grab" in sys.argv else show()
