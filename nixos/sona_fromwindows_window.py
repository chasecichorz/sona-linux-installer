#!/usr/bin/env python3
# The window of the install from Windows (sona_fromwindows.py does the
# work, as root, and says everything aloud itself). This window shows the
# same sentences, and is where the keys go:
#   Escape  stop (before anything is changed), or stay in the live desktop
#   Enter   start now, or restart now at the end
# It opens by itself at login on a live disc started from Windows.

import os
import sys
import time

import gi
gi.require_version("Gtk", "3.0")
from gi.repository import GLib, Gtk, Gdk  # noqa: E402

RUN = "/run/sona-from-windows"
SAID = RUN + "/said.txt"
STATE = RUN + "/state"
CONTROL = RUN + "/control"
READY = CONTROL + "/window-ready"
ANSWER = CONTROL + "/answer"


def read(path):
    try:
        with open(path) as f:
            return f.read()
    except OSError:
        return ""


def tell(word):
    try:
        tmp = ANSWER + ".new"
        with open(tmp, "w") as f:
            f.write(word + "\n")
        os.replace(tmp, ANSWER)
    except OSError as e:
        print(f"could not answer {word}: {e}", file=sys.stderr)


class Window(Gtk.Window):
    def __init__(self):
        super().__init__(title="Sona is being installed from Windows")
        self.set_default_size(700, 450)
        self.set_position(Gtk.WindowPosition.CENTER)
        # It can't be closed by mistake, only once nothing more will happen.
        self.connect("delete-event", lambda *a: not (self.state or "").startswith(("stayed", "failed")))
        self.connect("key-press-event", self.on_key)

        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12)
        box.set_border_width(18)
        self.add(box)

        self.status = Gtk.Label(xalign=0)
        self.status.set_line_wrap(True)
        box.pack_start(self.status, False, False, 0)

        self.text = Gtk.TextView(editable=False, cursor_visible=True, wrap_mode=Gtk.WrapMode.WORD)
        self.text.get_accessible().set_name("What the installer has said")
        scroll = Gtk.ScrolledWindow()
        scroll.add(self.text)
        box.pack_start(scroll, True, True, 0)

        buttons = Gtk.Box(spacing=12)
        box.pack_start(buttons, False, False, 0)
        self.main = Gtk.Button(label="")
        self.main.connect("clicked", lambda b: self.choose("main"))
        self.other = Gtk.Button(label="")
        self.other.connect("clicked", lambda b: self.choose("other"))
        buttons.pack_start(self.main, False, False, 0)
        buttons.pack_start(self.other, False, False, 0)

        self.state = None
        self.shown = ""
        self.update()
        GLib.timeout_add(300, self.update)

    def choose(self, which):
        word = self.state.split()[0] if self.state else ""
        if word == "countdown":
            tell("go" if which == "main" else "stop")
        elif word in ("done", "unchanged"):
            tell("go" if which == "main" else "stay")

    def on_key(self, widget, event):
        word = self.state.split()[0] if self.state else ""
        if event.keyval == Gdk.KEY_Escape:
            if word == "countdown":
                tell("stop")
            elif word in ("done", "unchanged"):
                tell("stay")
            return True
        if event.keyval in (Gdk.KEY_Return, Gdk.KEY_KP_Enter) and word in ("countdown", "done", "unchanged"):
            tell("go")
            return True
        return False

    def update(self):
        said = read(SAID)
        if said != self.shown:
            self.shown = said
            buf = self.text.get_buffer()
            buf.set_text(said)
            buf.place_cursor(buf.get_end_iter())
            self.text.scroll_to_iter(buf.get_end_iter(), 0, False, 0, 1)
        state = read(STATE).strip()
        if state != self.state:
            self.state = state
            word = state.split()[0] if state else ""
            if word in ("countdown", "done", "unchanged"):
                # A key is wanted now: this window to the front.
                self.present()
            if word == "countdown":
                self.status.set_text("Nothing has been changed yet. Escape stops; Enter starts now.")
                self.main.set_label("Start now")
                self.other.set_label("Stop")
                self.main.show()
                self.other.show()
                self.other.grab_focus()
            elif word == "working":
                self.status.set_text("Sona is being installed. This can't be stopped now.")
                self.main.hide()
                self.other.hide()
                self.text.grab_focus()
            elif word == "done":
                self.status.set_text("Sona is installed. Enter restarts now; Escape stays here.")
                self.main.set_label("Restart now")
                self.other.set_label("Stay here")
                self.main.show()
                self.other.show()
                self.main.grab_focus()
            elif word == "unchanged":
                self.status.set_text("Nothing was changed. Enter restarts into Windows; Escape stays here.")
                self.main.set_label("Restart now")
                self.other.set_label("Stay here")
                self.main.show()
                self.other.show()
                self.main.grab_focus()
            elif word == "stayed":
                self.status.set_text("Nothing more will happen here. This window can be closed with Alt+F4.")
                self.main.hide()
                self.other.hide()
                self.text.grab_focus()
            elif word == "failed":
                self.status.set_text("The installation stopped. The text says why.")
                self.main.hide()
                self.other.hide()
                self.text.grab_focus()
            else:
                self.status.set_text("Getting ready.")
                self.main.hide()
                self.other.hide()
        return True


def main():
    # The service makes its folder as it starts, at about the same time
    # as the desktop.
    for _ in range(240):
        if os.path.isdir(CONTROL):
            break
        time.sleep(0.5)
    else:
        return 0
    w = Window()
    w.connect("destroy", Gtk.main_quit)
    w.show_all()
    w.state = None      # show_all showed every button: sort them out again
    w.update()
    w.present()
    try:
        with open(READY, "w") as f:
            f.write("1\n")
    except OSError:
        pass
    Gtk.main()
    return 0


if __name__ == "__main__":
    sys.exit(main())
