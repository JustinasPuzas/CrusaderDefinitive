"""Windows desktop library for the local Crusader projects."""
import argparse
from pathlib import Path
import queue
import subprocess
import sys
import threading
import tkinter as tk
from tkinter import filedialog, messagebox, ttk

from manager import Installation, check_game, find_game, import_mod
from lobby_sync import restore, session_file
from packages import ROOT, library


class Loader:
    def __init__(self, window, game):
        self.window = window
        self.install = Installation(game)
        self.busy = False
        self.results = queue.Queue()
        self.mods = {}
        self.states = {}
        self.path_text = tk.StringVar()
        self.notice = tk.StringVar()
        window.title("Crusader Mod Loader")
        window.geometry("900x530")
        window.minsize(760, 480)
        window.configure(bg="#f5f1e8")
        window.protocol("WM_DELETE_WINDOW", self.close)
        style = ttk.Style()
        style.theme_use("clam")
        style.configure(".", font=("Segoe UI", 10))
        style.configure("TButton", padding=(12, 7))
        style.configure("Action.TButton", foreground="white", background="#285344", bordercolor="#285344")
        style.map("Action.TButton", background=[("disabled", "#8a928b"), ("active", "#346b54")])
        style.configure("Treeview", rowheight=38, background="#fffdf8", fieldbackground="#fffdf8",
                        foreground="#273c32", borderwidth=0)
        style.map("Treeview", background=[("selected", "#dae5da")], foreground=[("selected", "#163b2c")])
        style.configure("Treeview.Heading", font=("Segoe UI", 9, "bold"), padding=6)

        header = tk.Frame(window, bg="#203e33", padx=22, pady=14)
        header.pack(fill="x")
        tk.Label(header, text="Crusader Mod Loader", font=("Georgia", 21), bg="#203e33", fg="#fffaf0").pack(side="left")
        self.launch_button = ttk.Button(header, text="Launch Crusader", command=self.launch)
        self.launch_button.pack(side="right")
        location = tk.Frame(window, bg="#eee9de", padx=22, pady=7)
        location.pack(fill="x")
        self.browse_button = ttk.Button(location, text="Game folder…", command=self.browse)
        self.browse_button.pack(side="right")
        tk.Label(location, textvariable=self.path_text, fg="#394c41", bg="#eee9de",
                 anchor="w", font=("Segoe UI", 9), wraplength=590, justify="left").pack(side="left", fill="x", expand=True)

        tk.Label(window, textvariable=self.notice, bg="#e6e5d9", fg="#314237", anchor="w",
                 justify="left", wraplength=735, padx=22, pady=8).pack(side="bottom", fill="x")
        body = tk.Frame(window, bg="#f5f1e8", padx=22, pady=16)
        body.pack(fill="both", expand=True)
        body.columnconfigure(0, weight=1, uniform="panels")
        body.columnconfigure(1, weight=1, uniform="panels")
        body.rowconfigure(0, weight=1)
        left = tk.Frame(body, bg="#f5f1e8")
        left.grid(row=0, column=0, sticky="nsew", padx=(0, 10))
        list_frame = tk.Frame(left)
        self.tree = ttk.Treeview(list_frame, columns=("status",), selectmode="browse", height=5)
        self.tree.heading("#0", text="Mod library", anchor="w")
        self.tree.heading("status", text="Status", anchor="w")
        self.tree.column("#0", width=182, minwidth=135)
        self.tree.column("status", width=124, minwidth=100, stretch=False)
        scroll = ttk.Scrollbar(list_frame, orient="vertical", command=self.tree.yview)
        self.tree.configure(yscrollcommand=scroll.set)
        scroll.pack(side="right", fill="y")
        self.tree.pack(fill="both", expand=True)
        self.tree.bind("<<TreeviewSelect>>", lambda _: self.show_mod())
        actions = tk.Frame(left, bg="#f5f1e8")
        actions.pack(side="bottom", fill="x", pady=(10, 0))
        list_frame.pack(fill="both", expand=True)
        self.import_button = ttk.Button(actions, text="Import mod…", command=self.choose_import)
        self.import_button.pack(side="left")
        self.refresh_button = ttk.Button(actions, text="Refresh", command=self.refresh)
        self.refresh_button.pack(side="left", padx=6)
        self.restore_button = ttk.Button(actions, text="Restore my mods", command=self.restore_mods)

        detail = tk.Frame(body, bg="#fffdf8", padx=16, pady=14, highlightbackground="#d7d4c7", highlightthickness=1)
        detail.grid(row=0, column=1, sticky="nsew", padx=(10, 0))
        self.action = ttk.Button(detail, style="Action.TButton", command=self.apply)
        self.action.pack(side="bottom", anchor="w", pady=(8, 0))
        self.kind = tk.Label(detail, bg="#fffdf8", fg="#476251", font=("Segoe UI", 9, "bold"))
        self.title = tk.Label(detail, bg="#fffdf8", fg="#233a2f", font=("Georgia", 18))
        self.kind.pack(anchor="w")
        self.title.pack(anchor="w", pady=(4, 7))
        self.copy = tk.Text(detail, bg="#fffdf8", fg="#25372c", font=("Segoe UI", 10),
                            wrap="word", borderwidth=0, highlightthickness=0, height=3, width=10)
        self.copy.tag_configure("use", foreground="#455449", spacing1=8)
        copy_scroll = ttk.Scrollbar(detail, command=self.copy.yview)
        self.copy.configure(yscrollcommand=copy_scroll.set)
        copy_scroll.pack(side="right", fill="y")
        self.copy.pack(fill="both", expand=True)
        detail.bind("<Configure>", lambda event: self.title.configure(wraplength=max(160, event.width - 38)))
        self.controls = [self.browse_button, self.import_button, self.refresh_button, self.launch_button, self.restore_button]
        self.refresh()

    def close(self):
        if self.busy:
            self.notice.set("Finishing the current operation…")
        else:
            self.window.destroy()

    def selected(self):
        selection = self.tree.selection()
        return self.mods.get(selection[0]) if selection else None

    def refresh(self, key=None, message=None):
        selected = self.selected()
        key = key or (selected.key if selected else None)
        mods, issues = library()
        self.mods = {m.key: m for m in mods}
        self.tree.delete(*self.tree.get_children())
        self.states.clear()
        self.path_text.set(str(self.install.game))
        try:
            check_game(self.install.game)
            valid = True
        except ValueError:
            valid = False
        for mod in mods:
            try:
                status = self.install.status(mod) if valid else "Select game"
            except (ValueError, OSError) as exc:
                status = "Conflict"
                issues.append(str(exc))
            self.states[mod.key] = status
            self.tree.insert("", "end", iid=mod.key, text=mod.title, values=(status,))
        self.tree.selection_set(key if key in self.mods else mods[0].key)
        self.tree.see(self.tree.selection()[0])
        self.launch_button.configure(state="normal" if valid else "disabled")
        if valid and session_file(self.install).is_file():
            self.restore_button.pack(side="left")
        else:
            self.restore_button.pack_forget()
        self.notice.set(message or ("Close Crusader before changing enabled mods." if valid
                                    else "Choose your Crusader Definitive Edition game folder."))
        if issues:
            self.notice.set(self.notice.get() + "   •   " + " | ".join(issues))
        self.show_mod()

    def show_mod(self):
        mod = self.selected()
        if not mod:
            return
        status = self.states[mod.key]
        self.title.configure(text=mod.title)
        self.kind.configure(text=mod.kind)
        self.copy.configure(state="normal")
        self.copy.delete("1.0", "end")
        self.copy.insert("end", mod.description + "\n")
        self.copy.insert("end", mod.use, "use")
        self.copy.configure(state="disabled")
        self.copy.yview_moveto(0)
        label = {"Enabled": "Disable mod", "Disabled": "Enable mod", "Available": "Enable mod",
                 "Ready": "Run skirmish", "Mixed": "Enable all parts", "Incomplete": "Show file locations",
                 "Conflict": "Show file locations", "Select game": "Choose game folder…",
                 "Update available": "Update and enable Captain"}[status]
        self.action.configure(text=label, state="disabled" if self.busy else "normal")

    def background(self, message, task):
        self.busy = True
        for button in self.controls + [self.action]:
            button.configure(state="disabled")
        self.notice.set(message)

        def work():
            try:
                self.results.put((task(), None))
            except Exception as exc:
                self.results.put((None, str(exc)))

        threading.Thread(target=work, daemon=True).start()
        self.window.after(80, self.finish)

    def finish(self):
        try:
            result, error = self.results.get_nowait()
        except queue.Empty:
            self.window.after(80, self.finish)
            return
        self.busy = False
        for button in self.controls:
            button.configure(state="normal")
        if error:
            self.refresh(message="Operation stopped.")
            messagebox.showerror("Crusader Mod Loader", error, parent=self.window)
        else:
            self.refresh(*result)

    def browse(self):
        folder = filedialog.askdirectory(title="Choose the Crusader Definitive Edition installation")
        if folder:
            try:
                check_game(Path(folder))
            except ValueError as exc:
                messagebox.showerror("Game folder", str(exc))
                return
            self.install = Installation(folder, self.install.profile)
            self.refresh()

    def choose_import(self):
        source = filedialog.askopenfilename(title="Import a Crusader mod",
                                            filetypes=[("Mod packages", "*.dll *.zip"), ("All files", "*.*")])
        if source:
            self.background("Importing mod…", lambda: (import_mod(source), "Imported. Select Enable mod to use it."))

    def apply(self):
        mod = self.selected()
        status = self.states[mod.key]
        if status == "Select game":
            self.browse()
            return
        if status in {"Incomplete", "Conflict"}:
            try:
                paths = [str(p) for unit in mod.units for p in self.install.paths(mod, unit) if p.exists()]
            except (OSError, ValueError) as exc:
                messagebox.showerror("Mod location", str(exc))
                return
            messagebox.showinfo(status + " installation", "Check for missing files, an existing unmanaged copy, "
                                "or duplicate active and disabled copies.\n\n" +
                                "\n".join(paths))
            return
        if status == "Ready":
            def skirmish():
                interpreter = Path(sys.executable).with_name("python.exe")
                replay = ROOT / "Latest skirmish.html"
                subprocess.run([str(interpreter), str(ROOT / "Mods/PlayerSkirmish/play.py"), "--game", str(self.install.game),
                                "--replay", str(replay), "--open-replay"], check=True,
                               creationflags=subprocess.CREATE_NEW_CONSOLE)
                return mod.key, "Skirmish complete. The replay is saved in Latest skirmish.html."
            self.background("Running the Warden skirmish…", skirmish)
            return
        enable = status != "Enabled"

        def change():
            self.install.change(mod, enable)
            return mod.key, mod.title + (" enabled for the next launch." if enable else " disabled.")

        self.background(("Enabling " if enable else "Disabling ") + mod.title + "…", change)

    def launch(self):
        def start():
            self.install.launch()
            return None, "Steam lobby sync is ready. Open Multiplayer to host or join your friend."
        self.background("Preparing Steam lobby sync and launching Crusader…", start)

    def restore_mods(self):
        def reset():
            restore(self.install)
            return None, "Your original mods are restored."
        self.background("Restoring your mods…", reset)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, help="Crusader Definitive Edition installation folder")
    args = parser.parse_args()
    root = tk.Tk()
    Loader(root, args.game or find_game())
    root.mainloop()
