#!/usr/bin/python3
"""Reads and presses RemEx's window by name through Linux accessibility (AT-SPI), the twin of UIA InvokePattern.

System Python, not uv: the `gi` bindings come from apt. Usage is in SKILL.md next to this file.
"""
import signal
import sys
import time

import gi

gi.require_version("Atspi", "2.0")
from gi.repository import Atspi  # noqa: E402

signal.signal(signal.SIGPIPE, signal.SIG_DFL)

LAYOUT_ONLY = {"panel", "unknown", "filler", "scroll bar", "separator"}


def children(node):
    for i in range(node.get_child_count()):
        child = node.get_child_at_index(i)
        if child is not None:
            yield child


def parked(node, width):
    """A closed drawer or side sheet: disabled and waiting beyond the left or right edge."""
    if node.get_state_set().contains(Atspi.StateType.ENABLED):
        return False
    box = node.get_extents(Atspi.CoordType.WINDOW)
    return box.width > 0 and (box.x + box.width <= 0 or box.x >= width)


def controls(node, width):
    """What is on screen, without layout panels, hidden pages or the inside of a button."""
    for child in children(node):
        if not child.get_state_set().contains(Atspi.StateType.SHOWING):
            continue
        if parked(child, width):
            continue
        role = child.get_role_name()
        pressable = child.get_action_iface() is not None and child.get_n_actions() > 0
        if pressable or role not in LAYOUT_ONLY:
            yield child, role, pressable
        if not (pressable and role.endswith("button")):
            yield from controls(child, width)


def on_screen():
    for app in children(Atspi.get_desktop(0)):
        for window in children(app):
            yield window, "window", False
            yield from controls(window, window.get_extents(Atspi.CoordType.WINDOW).width)


def describe(node, role, pressable):
    name = " ".join((node.get_name() or "").split())
    states = node.get_state_set()
    notes = [
        note
        for note, wanted in (
            ("press", pressable),
            ("on", states.contains(Atspi.StateType.CHECKED)),
            ("disabled", role != "window" and not states.contains(Atspi.StateType.ENABLED)),
        )
        if wanted
    ]
    return f"{role}: {name}{' [' + ', '.join(notes) + ']' if notes else ''}" if name else None


def tree():
    lines = [line for line in (describe(*item) for item in on_screen()) if line]
    if not lines:
        sys.exit("No RemEx window on the accessibility bus. Is the app running?")
    print("\n".join(lines))


def press(name):
    deadline = time.monotonic() + 5
    while time.monotonic() < deadline:
        for node, role, pressable in on_screen():
            if pressable and " ".join((node.get_name() or "").split()) == name:
                if not node.get_state_set().contains(Atspi.StateType.ENABLED):
                    sys.exit(f"REFUSED: '{name}' is disabled")
                node.do_action(0)
                print(f"pressed {role} '{name}'")
                return
        time.sleep(0.5)
    sys.exit(f"NOT FOUND: nothing pressable on screen is named '{name}'. `ui tree` lists the names.")


def ready(seconds):
    """Waits for the splash screen to give way to a window with something to press."""
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        if any(pressable for _, _, pressable in on_screen()):
            return
        time.sleep(0.5)
    sys.exit(f"The window showed nothing to press within {seconds} s.")


if __name__ == "__main__":
    match sys.argv[1:]:
        case ["tree"]:
            tree()
        case ["press", name]:
            press(name)
        case ["ready"]:
            ready(30)
        case _:
            sys.exit("usage: ui tree | press <exact name>")
