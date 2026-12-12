"""Windows virtual-key table, shortcut parser, and OS-escape chord denylist."""
from __future__ import annotations

from dataclasses import dataclass
from typing import Sequence

from .errors import BlockedShortcutError, ShortcutError


@dataclass(frozen=True)
class KeySpec:
    canonical_name: str
    vk: int
    is_modifier: bool = False
    is_extended: bool = False


# Modifier virtual key codes
VK_SHIFT = 0x10
VK_CONTROL = 0x11
VK_MENU = 0x12
VK_LSHIFT = 0xA0
VK_RSHIFT = 0xA1
VK_LCONTROL = 0xA2
VK_RCONTROL = 0xA3
VK_LMENU = 0xA4
VK_RMENU = 0xA5
VK_LWIN = 0x5B
VK_RWIN = 0x5C

VK_BACK = 0x08
VK_TAB = 0x09
VK_RETURN = 0x0D
VK_PAUSE = 0x13
VK_CAPITAL = 0x14
VK_ESCAPE = 0x1B
VK_SPACE = 0x20
VK_PRIOR = 0x21
VK_NEXT = 0x22
VK_END = 0x23
VK_HOME = 0x24
VK_LEFT = 0x25
VK_UP = 0x26
VK_RIGHT = 0x27
VK_DOWN = 0x28
VK_SNAPSHOT = 0x2C
VK_INSERT = 0x2D
VK_DELETE = 0x2E

MODIFIER_VKS: frozenset[int] = frozenset({
    VK_SHIFT, VK_CONTROL, VK_MENU,
    VK_LSHIFT, VK_RSHIFT,
    VK_LCONTROL, VK_RCONTROL,
    VK_LMENU, VK_RMENU,
    VK_LWIN, VK_RWIN,
})

EXTENDED_VKS: frozenset[int] = frozenset({
    VK_RCONTROL, VK_RMENU, VK_LWIN, VK_RWIN,
    VK_INSERT, VK_DELETE, VK_HOME, VK_END, VK_PRIOR, VK_NEXT,
    VK_LEFT, VK_UP, VK_RIGHT, VK_DOWN,
    VK_SNAPSHOT,
    0x6F,  # VK_DIVIDE
    0x90,  # VK_NUMLOCK
})

_CANONICAL_KEYS: dict[str, int] = {
    # Modifiers
    "ctrl": VK_LCONTROL,
    "lctrl": VK_LCONTROL,
    "rctrl": VK_RCONTROL,
    "alt": VK_LMENU,
    "lalt": VK_LMENU,
    "ralt": VK_RMENU,
    "shift": VK_LSHIFT,
    "lshift": VK_LSHIFT,
    "rshift": VK_RSHIFT,
    "win": VK_LWIN,
    "lwin": VK_LWIN,
    "rwin": VK_RWIN,
    # Control / navigation
    "backspace": VK_BACK,
    "tab": VK_TAB,
    "enter": VK_RETURN,
    "pause": VK_PAUSE,
    "capslock": VK_CAPITAL,
    "escape": VK_ESCAPE,
    "space": VK_SPACE,
    "pageup": VK_PRIOR,
    "pagedown": VK_NEXT,
    "end": VK_END,
    "home": VK_HOME,
    "left": VK_LEFT,
    "up": VK_UP,
    "right": VK_RIGHT,
    "down": VK_DOWN,
    "printscreen": VK_SNAPSHOT,
    "insert": VK_INSERT,
    "delete": VK_DELETE,
    "numlock": 0x90,
    "scrolllock": 0x91,
    # Punctuation / OEM
    "semicolon": 0xBA,
    "equals": 0xBB,
    "comma": 0xBC,
    "minus": 0xBD,
    "period": 0xBE,
    "slash": 0xBF,
    "backquote": 0xC0,
    "lbracket": 0xDB,
    "backslash": 0xDC,
    "rbracket": 0xDD,
    "quote": 0xDE,
    # Numpad
    "numpad0": 0x60,
    "numpad1": 0x61,
    "numpad2": 0x62,
    "numpad3": 0x63,
    "numpad4": 0x64,
    "numpad5": 0x65,
    "numpad6": 0x66,
    "numpad7": 0x67,
    "numpad8": 0x68,
    "numpad9": 0x69,
    "numpadmultiply": 0x6A,
    "numpadadd": 0x6B,
    "numpadsubtract": 0x6D,
    "numpaddecimal": 0x6E,
    "numpaddivide": 0x6F,
}

# Letters A-Z (0x41-0x5A) and Digits 0-9 (0x30-0x39)
for _code in range(ord("a"), ord("z") + 1):
    _CANONICAL_KEYS[chr(_code)] = ord(chr(_code).upper())
for _code in range(ord("0"), ord("9") + 1):
    _CANONICAL_KEYS[chr(_code)] = _code
# Function keys F1-F24 (0x70-0x87)
for _f in range(1, 25):
    _CANONICAL_KEYS[f"f{_f}"] = 0x6F + _f

_ALIASES: dict[str, str] = {
    "control": "ctrl",
    "lcontrol": "lctrl",
    "rcontrol": "rctrl",
    "menu": "alt",
    "lmenu": "lalt",
    "rmenu": "ralt",
    "option": "alt",
    "meta": "win",
    "super": "win",
    "windows": "win",
    "cmd": "win",
    "esc": "escape",
    "return": "enter",
    "ret": "enter",
    "cr": "enter",
    "spc": "space",
    "spacebar": "space",
    "bs": "backspace",
    "bksp": "backspace",
    "del": "delete",
    "ins": "insert",
    "pgup": "pageup",
    "pgdn": "pagedown",
    "page_up": "pageup",
    "page_down": "pagedown",
    "arrowleft": "left",
    "arrowup": "up",
    "arrowright": "right",
    "arrowdown": "down",
    "left_arrow": "left",
    "up_arrow": "up",
    "right_arrow": "right",
    "down_arrow": "down",
    "prtsc": "printscreen",
    "prtscr": "printscreen",
    "caps": "capslock",
    "plus": "equals",
    "+": "equals",
    "=": "equals",
    "-": "minus",
    "dash": "minus",
    "hyphen": "minus",
    ",": "comma",
    ".": "period",
    "dot": "period",
    "/": "slash",
    ";": "semicolon",
    "'": "quote",
    "`": "backquote",
    "tilde": "backquote",
    "[": "lbracket",
    "]": "rbracket",
    "\\": "backslash",
    "num0": "numpad0",
    "num1": "numpad1",
    "num2": "numpad2",
    "num3": "numpad3",
    "num4": "numpad4",
    "num5": "numpad5",
    "num6": "numpad6",
    "num7": "numpad7",
    "num8": "numpad8",
    "num9": "numpad9",
    "numadd": "numpadadd",
    "numsub": "numpadsubtract",
    "nummul": "numpadmultiply",
    "numdiv": "numpaddivide",
}

_MODIFIER_FAMILY: dict[int, str] = {
    VK_CONTROL: "ctrl",
    VK_LCONTROL: "ctrl",
    VK_RCONTROL: "ctrl",
    VK_MENU: "alt",
    VK_LMENU: "alt",
    VK_RMENU: "alt",
    VK_SHIFT: "shift",
    VK_LSHIFT: "shift",
    VK_RSHIFT: "shift",
    VK_LWIN: "win",
    VK_RWIN: "win",
}

_MODIFIER_STATE_VK_PAIRS: dict[int, tuple[int, ...]] = {
    VK_CONTROL: (VK_CONTROL, VK_LCONTROL),
    VK_LCONTROL: (VK_CONTROL, VK_LCONTROL),
    VK_RCONTROL: (VK_CONTROL, VK_RCONTROL),
    VK_MENU: (VK_MENU, VK_LMENU),
    VK_LMENU: (VK_MENU, VK_LMENU),
    VK_RMENU: (VK_MENU, VK_RMENU),
    VK_SHIFT: (VK_SHIFT, VK_LSHIFT),
    VK_LSHIFT: (VK_SHIFT, VK_LSHIFT),
    VK_RSHIFT: (VK_SHIFT, VK_RSHIFT),
}

# Single source of truth for zero-clipboard Win32 Edit control chords:
# canonical_chord_sig -> (win32_message_name, msg_id, wparam, lparam)
WIN32_EDIT_CHORDS: dict[str, tuple[str, int, int, int]] = {
    "ctrl+a": ("EM_SETSEL", 0x00B1, 0, -1),
    "ctrl+z": ("EM_UNDO", 0x00C7, 0, 0),
}


def modifier_family(vk: int) -> str | None:
    return _MODIFIER_FAMILY.get(vk)


def modifier_state_vks(spec: KeySpec) -> tuple[int, ...]:
    """Return the Win32 GetKeyboardState/SetKeyboardState VK slots for a modifier key."""
    return _MODIFIER_STATE_VK_PAIRS.get(spec.vk, (spec.vk,))


_MODIFIER_ORDER: dict[str, int] = {"ctrl": 0, "alt": 1, "shift": 2, "win": 3}


def _check_blocked_chord(specs: Sequence[KeySpec]) -> None:
    """Block OS-shell escape keys/chords that would leave the allowlisted window."""
    families = {_MODIFIER_FAMILY[s.vk] for s in specs if s.vk in _MODIFIER_FAMILY}
    non_mods = {s.canonical_name for s in specs if not s.is_modifier}

    if "win" in families:
        raise BlockedShortcutError(
            "Windows/Super key shortcuts are blocked to prevent escaping the allowlisted window.",
            details={"keys": [s.canonical_name for s in specs]},
        )

    if "alt" in families and "tab" in non_mods:
        raise BlockedShortcutError(
            "Alt+Tab is blocked to prevent switching focus outside the allowlisted window.",
            details={"keys": [s.canonical_name for s in specs]},
        )

    if "alt" in families and "escape" in non_mods:
        raise BlockedShortcutError(
            "Alt+Escape is blocked to prevent switching focus outside the allowlisted window.",
            details={"keys": [s.canonical_name for s in specs]},
        )

    if "ctrl" in families and "escape" in non_mods:
        raise BlockedShortcutError(
            "Ctrl+Escape is blocked to prevent opening the OS Start menu.",
            details={"keys": [s.canonical_name for s in specs]},
        )

    if "ctrl" in families and "alt" in families and "delete" in non_mods:
        raise BlockedShortcutError(
            "Ctrl+Alt+Delete is blocked as a system-level security shortcut.",
            details={"keys": [s.canonical_name for s in specs]},
        )

    if "ctrl" in families and "shift" in families and "escape" in non_mods:
        raise BlockedShortcutError(
            "Ctrl+Shift+Escape is blocked to prevent opening Task Manager.",
            details={"keys": [s.canonical_name for s in specs]},
        )


def check_effective_chord(
    specs: Sequence[KeySpec],
    *,
    held_modifier_vks: frozenset[int] = frozenset(),
) -> None:
    """Verify the combination of physically held OS modifiers and requested keys is not blocked."""
    combined = list(specs)
    for vk in held_modifier_vks:
        fam = _MODIFIER_FAMILY.get(vk)
        if fam is not None:
            combined.append(KeySpec(canonical_name=fam, vk=vk, is_modifier=True, is_extended=vk in EXTENDED_VKS))
    _check_blocked_chord(combined)


def check_physical_modifiers_for_text(held_modifier_vks: frozenset[int]) -> None:
    """Fail closed if Ctrl, Alt, or Win is physically held while injecting foreground text."""
    families = {_MODIFIER_FAMILY[vk] for vk in held_modifier_vks if vk in _MODIFIER_FAMILY}
    blocking = sorted(families & {"ctrl", "alt", "win"})
    if blocking:
        raise BlockedShortcutError(
            f"Refusing foreground text injection while physical modifier(s) {', '.join(blocking)} are held.",
            details={"held_modifiers": blocking},
        )


def parse_key(key_name: object) -> KeySpec:
    """Parse a single key name or alias into a KeySpec, enforcing OS-escape blocks."""
    if not isinstance(key_name, str) or not key_name.strip():
        raise ShortcutError("'key' must be a non-empty key name string")
    raw = key_name.strip().lower()
    canonical = _ALIASES.get(raw, raw)
    if canonical not in _CANONICAL_KEYS:
        raise ShortcutError(
            f"Unknown key name '{key_name}'. Use standard names such as 'F8', 'Escape', 'Enter', 'Up', 'a', '1', 'Ctrl'."
        )
    vk = _CANONICAL_KEYS[canonical]
    spec = KeySpec(
        canonical_name=canonical,
        vk=vk,
        is_modifier=vk in MODIFIER_VKS,
        is_extended=vk in EXTENDED_VKS,
    )
    _check_blocked_chord((spec,))
    return spec


def _split_chord_string(chord: str) -> list[str]:
    raw = chord.strip()
    if not raw:
        raise ShortcutError("Shortcut chord must not be empty")
    if raw == "+":
        return ["+"]
    tokens: list[str] = []
    idx = 0
    current: list[str] = []
    while idx < len(raw):
        ch = raw[idx]
        if ch == "+":
            token = "".join(current).strip()
            if token:
                tokens.append(token)
                current = []
                # Handle trailing '+' such as 'Ctrl++' -> ['Ctrl', '+']
                if idx + 1 < len(raw) and raw[idx + 1] == "+":
                    tokens.append("+")
                    idx += 2
                    if idx < len(raw) and raw[idx] == "+":
                        raise ShortcutError(f"Malformed shortcut chord '{chord}'")
                    continue
            else:
                raise ShortcutError(f"Malformed shortcut chord '{chord}' (empty key segment)")
        else:
            current.append(ch)
        idx += 1
    tail = "".join(current).strip()
    if tail:
        tokens.append(tail)
    elif raw.endswith("+") and not raw.endswith("++"):
        raise ShortcutError(f"Malformed shortcut chord '{chord}' (trailing '+')")
    return tokens


def parse_hotkey(keys: object) -> tuple[KeySpec, ...]:
    """Parse a chord string ('Ctrl+Shift+S') or key list (['ctrl', 's']) into ordered KeySpecs."""
    if isinstance(keys, str):
        raw_tokens = _split_chord_string(keys)
    elif isinstance(keys, (list, tuple)):
        if not keys:
            raise ShortcutError("'keys' list must contain at least one key")
        raw_tokens = []
        for item in keys:
            if not isinstance(item, str) or not item.strip():
                raise ShortcutError("Every entry in 'keys' must be a non-empty string")
            raw_tokens.append(item.strip())
    else:
        raise ShortcutError("'keys' must be a chord string like 'Ctrl+S' or a list of key names")

    if len(raw_tokens) > 5:
        raise ShortcutError(f"Shortcut chord has too many keys ({len(raw_tokens)} > 5)")

    parsed: list[KeySpec] = []
    seen_vks: set[int] = set()
    for token in raw_tokens:
        spec = parse_key(token)
        if spec.vk in seen_vks:
            raise ShortcutError(f"Duplicate key '{spec.canonical_name}' in shortcut chord")
        seen_vks.add(spec.vk)
        parsed.append(spec)

    _check_blocked_chord(parsed)

    modifiers = [s for s in parsed if s.is_modifier]
    primaries = [s for s in parsed if not s.is_modifier]
    modifiers.sort(key=lambda s: _MODIFIER_ORDER.get(_MODIFIER_FAMILY.get(s.vk, ""), 99))
    return tuple(modifiers + primaries)
